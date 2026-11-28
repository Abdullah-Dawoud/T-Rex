"""Windows-only review artifact audit and conservative, manifest-bound retention.

No profiles, projects, databases, caches of unknown origin, or reparse points are
cleanup candidates. Allocation counts refer to file data, excluding NTFS metadata.
"""
import argparse
import collections
import concurrent.futures
import ctypes as c
from ctypes import wintypes as w
import datetime as dt
import hashlib
import json
import os
from pathlib import Path
import re
import sys

K = c.WinDLL('kernel32', use_last_error=True) if os.name == 'nt' else None

class Info(c.Structure):
    _fields_ = [('attrs', w.DWORD), ('created', w.FILETIME), ('accessed', w.FILETIME),
                ('written', w.FILETIME), ('volume', w.DWORD), ('size_hi', w.DWORD),
                ('size_lo', w.DWORD), ('links', w.DWORD), ('index_hi', w.DWORD), ('index_lo', w.DWORD)]

class Standard(c.Structure):
    _fields_ = [('allocation', c.c_longlong), ('length', c.c_longlong),
                ('links', w.DWORD), ('pending', c.c_ubyte), ('directory', c.c_ubyte)]

class Compression(c.Structure):
    _fields_ = [('size', c.c_longlong), ('format', w.WORD), ('unit', c.c_ubyte),
                ('chunk', c.c_ubyte), ('cluster', c.c_ubyte), ('reserved', c.c_ubyte * 3)]

if K:
    K.CreateFileW.argtypes = [w.LPCWSTR, w.DWORD, w.DWORD, c.c_void_p, w.DWORD, w.DWORD, w.HANDLE]
    K.CreateFileW.restype = w.HANDLE
    K.GetFileInformationByHandle.argtypes = [w.HANDLE, c.POINTER(Info)]
    K.GetFileInformationByHandleEx.argtypes = [w.HANDLE, c.c_int, c.c_void_p, w.DWORD]
    K.SetFileInformationByHandle.argtypes = [w.HANDLE, c.c_int, c.c_void_p, w.DWORD]
    K.CloseHandle.argtypes = [w.HANDLE]
    K.GetFinalPathNameByHandleW.argtypes = [w.HANDLE, w.LPWSTR, w.DWORD, w.DWORD]
    K.GetDiskFreeSpaceExW.argtypes = [w.LPCWSTR, c.POINTER(c.c_ulonglong), c.POINTER(c.c_ulonglong), c.POINTER(c.c_ulonglong)]
    K.GetVolumePathNameW.argtypes = [w.LPCWSTR, w.LPWSTR, w.DWORD]
    K.GetVolumeInformationW.argtypes = [w.LPCWSTR, w.LPWSTR, w.DWORD, c.POINTER(w.DWORD), c.POINTER(w.DWORD), c.POINTER(w.DWORD), w.LPWSTR, w.DWORD]

def utc():
    return dt.datetime.now(dt.timezone.utc).isoformat()

def full(path):
    return os.path.normcase(os.path.abspath(path))

def boundary(path, root, allow_root=False):
    """Lexical boundary followed by every ancestor's reparse-point check."""
    path, root = full(path), full(root)
    if path == root and not allow_root or os.path.commonpath([path, root]) != root:
        raise ValueError('Path is outside the approved root: ' + path)
    cursor = path
    while True:
        try:
            s = os.lstat(cursor)
            if getattr(s, 'st_file_attributes', 0) & 0x400 or os.path.islink(cursor):
                raise ValueError('Reparse point or symlink is never followed: ' + cursor)
        except FileNotFoundError:
            pass
        parent = os.path.dirname(cursor)
        if parent == cursor:
            break
        cursor = parent
    return path

def disk(path):
    available, total, free = c.c_ulonglong(), c.c_ulonglong(), c.c_ulonglong()
    if not K.GetDiskFreeSpaceExW(str(path), c.byref(available), c.byref(total), c.byref(free)):
        raise c.WinError(c.get_last_error())
    return {'available_bytes': available.value, 'volume_free_bytes': free.value, 'total_bytes': total.value}

def filesystem(path):
    volume, name = c.create_unicode_buffer(32768), c.create_unicode_buffer(64)
    if not K.GetVolumePathNameW(str(path), volume, len(volume)) or not K.GetVolumeInformationW(volume.value, None, 0, None, None, None, name, len(name)):
        raise c.WinError(c.get_last_error())
    return name.value

def open_handle(path, deleting=False):
    # DELETE + READ_ATTRIBUTES, exclusive sharing for deletion; never dereference a reparse point.
    h = K.CreateFileW(str(path), 0x10080 if deleting else 0x80, 0 if deleting else 7,
                      None, 3, 0x200000, None)
    if h == c.c_void_p(-1).value:
        raise c.WinError(c.get_last_error())
    return h

def metadata(path, handle=None):
    h = handle if handle is not None else open_handle(path)
    try:
        info, standard = Info(), Standard()
        if not K.GetFileInformationByHandle(h, c.byref(info)) or not K.GetFileInformationByHandleEx(h, 1, c.byref(standard), c.sizeof(standard)):
            raise c.WinError(c.get_last_error())
        if info.attrs & 0x400 or standard.directory:
            raise ValueError('Not a regular non-reparse file')
        allocation = standard.allocation
        if info.attrs & (0x800 | 0x200):  # NTFS compressed or sparse data needs actual physical allocation.
            compressed = Compression()
            if not K.GetFileInformationByHandleEx(h, 8, c.byref(compressed), c.sizeof(compressed)):
                raise c.WinError(c.get_last_error())
            allocation = compressed.size
        return {'identity': f'{info.volume:x}:{info.index_hi:x}:{info.index_lo:x}',
                'logical_bytes': standard.length, 'allocated_bytes': allocation,
                'links': info.links, 'written': (info.written.dwHighDateTime << 32) | info.written.dwLowDateTime,
                'attributes': info.attrs}
    finally:
        if handle is None:
            K.CloseHandle(h)

def write_json(path, data):
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    temp = path.with_name(path.name + '.writing')
    try:
        with temp.open('w', encoding='utf-8') as stream:
            json.dump(data, stream, indent=2)
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(temp, path)
    finally:
        temp.unlink(missing_ok=True)

def scan(root):
    root = boundary(root, root, True)
    files, skipped, directories = [], [], []
    stack = [root]
    while stack:
        directory = stack.pop()
        directories.append(os.path.relpath(directory, root))
        try:
            with os.scandir(directory) as entries:
                for entry in entries:
                    relative = os.path.relpath(entry.path, root)
                    try:
                        stat = entry.stat(follow_symlinks=False)
                        if getattr(stat, 'st_file_attributes', 0) & 0x400 or entry.is_symlink():
                            skipped.append({'path': relative, 'reason': 'reparse point; not traversed'})
                        elif entry.is_dir(follow_symlinks=False):
                            stack.append(entry.path)
                        elif entry.is_file(follow_symlinks=False):
                            files.append({'path': relative, **metadata(entry.path)})
                    except (OSError, ValueError) as ex:
                        skipped.append({'path': relative, 'reason': type(ex).__name__})
        except OSError as ex:
            skipped.append({'path': os.path.relpath(directory, root), 'reason': type(ex).__name__})
    return files, directories, skipped

def summarize(files, selected=None):
    selected = files if selected is None else selected
    identities = collections.defaultdict(list)
    for item in selected:
        identities[item['identity']].append(item)
    return {'file_paths': len(selected), 'logical_bytes': sum(f['logical_bytes'] for f in selected),
            'unique_files': len(identities),
            'referenced_allocation_bytes': sum(group[0]['allocated_bytes'] for group in identities.values()),
            'reclaimable_allocation_bytes': sum(group[0]['allocated_bytes'] for group in identities.values() if len(group) == group[0]['links']),
            'hardlinked_identities': sum(group[0]['links'] > 1 for group in identities.values())}

def directory_totals(files, directories):
    groups = collections.defaultdict(list)
    for item in files:
        parent = os.path.dirname(item['path'])
        while parent:
            groups[parent].append(item)
            parent = os.path.dirname(parent)
    return [{'path': directory, **summarize(files, groups.get(directory, []))} for directory in sorted(directories) if directory != '.']

def duplicates(root, files):
    # Hash each NTFS identity once, only where another identity has the same large-file length.
    by_id = {f['identity']: f for f in files if f['logical_bytes'] >= 1024 * 1024}
    sizes = collections.Counter(f['logical_bytes'] for f in by_id.values())
    candidates = [f for f in by_id.values() if sizes[f['logical_bytes']] > 1 and not re.search(r'(?i)(\.db|\.sqlite|\.onnx|\.safetensors|\.gguf)(?:-|$|\.)', f['path'])]
    def digest(item):
        try:
            with open(os.path.join(root, item['path']), 'rb') as stream:
                return hashlib.file_digest(stream, 'sha256').hexdigest(), item
        except OSError:
            return None, item
    groups = collections.defaultdict(list)
    with concurrent.futures.ThreadPoolExecutor(max_workers=4) as pool:
        for sha, item in pool.map(digest, candidates):
            if sha:
                groups[(sha, item['logical_bytes'])].append(item)
    return [{'sha256': sha, 'logical_bytes_each': size, 'separate_file_identities': len(items),
             'allocated_bytes': sum(f['allocated_bytes'] for f in items), 'example_paths': [f['path'] for f in items[:6]]}
            for (sha, size), items in groups.items() if len(items) > 1]

PROJECTS = {'Trex.Core', 'Trex.Cli', 'Trex.Desktop', 'Trex.Tests', 'Trex.Desktop.Tests', 'Trex.FakeAgent', 'Trex.MemoryBench'}
PROTECTED = {'trex-panels-build', 'trex-panels-review', 'trex-reliability-build', 'trex-ownership-build', 'trex-reliability-review', 'trex-collaboration-review'}

def build_candidate(name, items):
    if not re.fullmatch(r'(?:trex|tirex)-[a-z0-9-]+', name):
        return False, 'Not a recognized rebuildable review-output root'
    children = {Path(item['path']).parts[1] for item in items if len(Path(item['path']).parts) > 1}
    if not children or not children <= PROJECTS | {'obj'}:
        return False, 'Contains unclassified top-level content'
    if not any(item['path'].lower().endswith(('trex.core.dll', 'trexdesktop.dll', 'trex.tests.dll')) for item in items):
        return False, 'No compiled T-Rex output marker'
    for item in items:
        parts = Path(item['path']).parts
        filename = parts[-1].lower()
        extension = Path(filename).suffix
        # All runtime image assets inside managed build outputs are generated copies, not evidence.
        if len(parts) < 3 or parts[1] not in PROJECTS | {'obj'}:
            return False, 'Unclassified content'
        if any(part.lower() in {'home', 'profile', 'profiles', 'project', 'projects', 'sessions', 'memory', 'credentials', 'logs', 'skills', 'evidence', 'screenshots'} for part in parts[2:]):
            return False, 'Profile, project, log or evidence directory requires review'
        if re.search(r'(?i)\.(?:db|sqlite|sqlite3|db3|log|onnx|gguf|safetensors)(?:-(?:wal|shm))?$', item['path']):
            return False, 'Database, user log or model asset requires review'
        if parts[1] != 'obj' and not any(part in {'Debug', 'Release', 'bin', 'obj'} for part in parts[2:]):
            return False, 'Not under a compiled configuration directory'
        if 'obj' not in parts and Path(item['path']).suffix.lower() in {'.cs', '.csproj', '.sln', '.ps1', '.py', '.ts', '.tsx', '.html'}:
            return False, 'Source-like content requires review: ' + item['path']
        if 'obj' not in parts and filename.endswith('.json') and not filename.endswith(('.deps.json', '.runtimeconfig.json', 'xunit.runner.json')):
            return False, 'Non-build JSON requires review: ' + item['path']
        binary = extension in {'.dll', '.exe', '.pdb', '.so', '.dylib', '.lib', '.a', '.aar', '.zip'}
        generated = 'obj' in parts and extension in {'.cache', '.json', '.txt', '.editorconfig', '.up2date'}
        generated_source = 'obj' in parts and filename.endswith(('.g.cs', '.assemblyinfo.cs', '.assemblyattributes.cs'))
        build_metadata = filename in {'references', 'resources'} or filename.startswith('.mscoveragesourcerootsmapping_trex.')
        if not (binary or generated or generated_source or build_metadata or filename.endswith(('.deps.json', '.runtimeconfig.json', 'xunit.runner.json'))):
            return False, 'Unclassified or potentially unique file requires review: ' + item['path']
    return True, 'Obsolete rebuildable compiled output; source, logs, profiles and evidence are outside this root'

def plan(root, files, skipped, processes, keep=2):
    by_top = collections.defaultdict(list)
    for item in files:
        if len(Path(item['path']).parts) > 1:
            by_top[Path(item['path']).parts[0]].append(item)
    active = set(PROTECTED)
    by_path = {full(os.path.join(root, item['path'])): item['identity'] for item in files}
    active_identities = set()
    for process in processes.get('processes', []):
        active.update(process.get('temporary_roots', []))
        executable = process.get('executable') or ''
        if full(executable).startswith(full(root) + os.sep):
            active.add(os.path.relpath(executable, root).split(os.sep)[0])
        for module in process.get('modules', []):
            identity = by_path.get(full(module))
            if identity:
                active_identities.add(identity)
    valid = []
    classifications = []
    skipped_roots = {Path(row['path']).parts[0] for row in skipped if row['path'] != '.'}
    for name, items in by_top.items():
        safe, reason = build_candidate(name, items)
        if name in active:
            safe, reason = False, 'Protected current/test build, profile, or running-process reference'
        elif any(item['identity'] in active_identities for item in items):
            safe, reason = False, 'Shares an in-use physical file identity with a running process; retain aliases'
        if name in skipped_roots:
            safe, reason = False, 'Incomplete scan or reparse point; requires review'
        classifications.append({'path': name, 'disposable': safe, 'reason': reason, **summarize(files, items),
                                'recoverability': 'Rebuild current preserved source using existing packages; historical binary bytes are not backed up' if safe else 'Retained; not authorized for automatic deletion'})
        if safe:
            valid.append((max(f['written'] for f in items), name))
    # The two fixed protected build slots count toward the bound; preserve extra newest slots only if requested.
    extra = max(0, keep - len([name for name in PROTECTED if name in by_top and name.endswith('build')]))
    retain = {name for _, name in sorted(valid, reverse=True)[:extra]}
    for row in classifications:
        if row['path'] in retain:
            row.update(disposable=False, reason='Newest retained build slot')
    selected_roots = {row['path'] for row in classifications if row['disposable']}
    selected = [f for f in files if Path(f['path']).parts[0] in selected_roots]
    return {'created_utc': utc(), 'root': full(root), 'policy_version': 1, 'keep_builds': keep,
            'process_snapshot_utc': processes.get('observed_utc'), 'process_snapshot_complete': processes.get('complete', False),
            'entries': sorted(classifications, key=lambda r: r['logical_bytes'], reverse=True),
            'deletion_files': selected, 'selected_totals': summarize(files, selected)}

def validate_plan(manifest, root, processes):
    if manifest.get('policy_version') != 1 or full(manifest['root']) != full(root):
        raise ValueError('Manifest root or policy does not match')
    age = dt.datetime.now(dt.timezone.utc) - dt.datetime.fromisoformat(processes['observed_utc'])
    if not processes.get('complete') or age.total_seconds() > 120 or age.total_seconds() < -5:
        raise ValueError('A complete fresh process snapshot (under 120 seconds) is required')
    # Recompute eligibility from actual metadata. A hand-edited manifest cannot authorize a profile or arbitrary directory.
    files, dirs, skipped = scan(root)
    fresh = plan(root, files, skipped, processes, manifest['keep_builds'])
    allowed = {row['path'] for row in fresh['entries'] if row['disposable']}
    selected_roots = {row['path'] for row in manifest['entries'] if row['disposable']}
    if not selected_roots <= allowed:
        raise ValueError('A selected directory is protected or no longer disposable')
    selected_paths = {item['path'] for item in manifest['deletion_files']}
    actual_paths = {item['path'] for item in files if Path(item['path']).parts[0] in selected_roots}
    if len(selected_paths) != len(manifest['deletion_files']) or selected_paths != actual_paths:
        raise ValueError('The exact file set changed since inventory; prepare a new manifest')
    current = {row['path']: row for row in files}
    for item in manifest['deletion_files']:
        boundary(os.path.join(root, item['path']), root)
        if Path(item['path']).parts[0] not in allowed or current.get(item['path']) != item:
            raise ValueError('Manifest changed or path is no longer disposable: ' + item['path'])
    return dirs

def delete_file(root, expected, opened=None):
    path = boundary(os.path.join(root, expected['path']), root)
    handle = opened if opened is not None else open_handle(path, deleting=True)
    try:
        current = metadata(path, handle)
        # Link count can legitimately fall as other selected hard links are deleted.
        for key in ('identity', 'logical_bytes', 'allocated_bytes', 'written', 'attributes'):
            if current[key] != expected[key]:
                raise ValueError('File changed since approved inventory: ' + expected['path'])
        final = c.create_unicode_buffer(32768)
        if not K.GetFinalPathNameByHandleW(handle, final, len(final), 0):
            raise c.WinError(c.get_last_error())
        actual = final.value.removeprefix('\\\\?\\')
        if full(actual) != full(path):
            raise ValueError('Opened file resolved to another target')
        pending = c.c_ubyte(1)
        if not K.SetFileInformationByHandle(handle, 4, c.byref(pending), 1):
            raise c.WinError(c.get_last_error())
        return current['allocated_bytes'] if current['links'] == 1 else 0
    finally:
        K.CloseHandle(handle)

def apply(root, manifest, processes, result_path):
    if filesystem(root) != 'NTFS':
        raise ValueError('Automatic cleanup requires NTFS identities and allocation semantics')
    directories = validate_plan(manifest, root, processes)
    before = disk(root)
    result = {'started_utc': utc(), 'before': before, 'deleted_files': 0, 'released_file_allocation_bytes': 0, 'failures': []}
    by_root = collections.defaultdict(list)
    for item in manifest['deletion_files']:
        by_root[Path(item['path']).parts[0]].append(item)
    for name, items in by_root.items():
        handles = {}
        try:
            # Lock every distinct file identity before deleting anything in this output root.
            # A mapped/locked binary or changed file retains the entire root, not a broken partial build.
            for item in items:
                path = boundary(os.path.join(root, item['path']), root)
                if item['identity'] not in handles:
                    handle = open_handle(path, deleting=True)
                    handles[item['identity']] = handle
                    current = metadata(path, handle)
                    if any(current[key] != item[key] for key in ('identity', 'logical_bytes', 'allocated_bytes', 'written', 'attributes')):
                        raise ValueError('File changed since inventory: ' + item['path'])
            # Hold executable/entry assembly locks until other data has been removed.
            identities = collections.defaultdict(list)
            for item in items:
                identities[item['identity']].append(item)
            groups = sorted(identities.values(), key=lambda group: any(item['path'].lower().endswith(('.exe', 'trexdesktop.dll', 'trex.tests.dll', 'trex.desktop.tests.dll', 'trex.dll')) for item in group))
            for group in groups:
                for item in group:
                    handle = handles.pop(item['identity'], None)
                    result['released_file_allocation_bytes'] += delete_file(root, item, handle)
                    result['deleted_files'] += 1
        except (OSError, ValueError) as ex:
            result['failures'].append({'path': name, 'reason': str(ex)})
        finally:
            for handle in handles.values():
                K.CloseHandle(handle)
    selected = {row['path'] for row in manifest['entries'] if row['disposable']}
    for directory in sorted(directories, key=lambda p: len(Path(p).parts), reverse=True):
        if directory == '.' or Path(directory).parts[0] not in selected:
            continue
        try:
            os.rmdir(boundary(os.path.join(root, directory), root))
        except OSError:
            pass  # Never recurse through changed or non-empty content.
    result.update(finished_utc=utc(), after=disk(root))
    result['observed_volume_free_delta_bytes'] = result['after']['volume_free_bytes'] - before['volume_free_bytes']
    write_json(result_path, result)
    return result

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('mode', choices=['audit', 'apply'])
    parser.add_argument('--root', required=True)
    parser.add_argument('--output', required=True)
    parser.add_argument('--processes', required=True)
    parser.add_argument('--manifest')
    parser.add_argument('--approved-manifest-sha256')
    parser.add_argument('--hash-duplicates', action='store_true')
    parser.add_argument('--keep-builds', type=int, default=2)
    args = parser.parse_args()
    if not 2 <= args.keep_builds <= 10:
        raise ValueError('Retention must keep between two and ten build slots')
    if not K:
        raise SystemExit('Windows NTFS accounting is required; no approximate cleanup fallback is allowed.')
    repo = Path(__file__).parent.parent
    root = boundary(args.root, repo)
    boundary(args.output, repo)
    boundary(args.processes, repo)
    if full(root) != full(repo / '.tmp'):
        raise ValueError('Production cleanup is restricted to this repository .tmp')
    if filesystem(root) != 'NTFS':
        raise ValueError('This tool requires NTFS; no approximate cleanup fallback is allowed')
    processes = json.loads(Path(args.processes).read_text(encoding='utf-8-sig'))
    if args.mode == 'audit':
        before = disk(root)
        files, directories, skipped = scan(root)
        print(f'Inventoried {len(files)} file paths in {len(directories)} directories.', flush=True)
        manifest = plan(root, files, skipped, processes, args.keep_builds)
        write_json(args.output, {'created_utc': utc(), 'root': root, 'filesystem': filesystem(root), 'disk': before, 'totals': summarize(files),
                                'directories': directory_totals(files, directories), 'skipped': skipped,
                                'duplicate_hash_scope': 'Separate NTFS identities of equal length, at least 1 MiB; databases and model data excluded',
                                'duplicates': duplicates(root, files) if args.hash_duplicates else []})
        manifest_path = str(Path(args.output).with_suffix('.deletions.json'))
        write_json(manifest_path, manifest)
        print(json.dumps({'audit': args.output, 'manifest': manifest_path, 'totals': summarize(files), 'selected': manifest['selected_totals']}), flush=True)
    else:
        data = Path(args.manifest).read_bytes()
        if not args.approved_manifest_sha256 or hashlib.sha256(data).hexdigest().lower() != args.approved_manifest_sha256.lower():
            raise ValueError('Explicit approval of the exact deletion manifest SHA-256 is required')
        print(json.dumps(apply(root, json.loads(data), processes, args.output)), flush=True)

if __name__ == '__main__':
    main()
