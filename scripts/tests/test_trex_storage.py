import ctypes
import datetime as dt
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
sys.dont_write_bytecode = True
import trex_storage as storage

@unittest.skipUnless(os.name == 'nt', 'Real NTFS identities and allocation are required')
class StorageSafetyTests(unittest.TestCase):
    def setUp(self):
        self.scratch = Path(tempfile.mkdtemp(prefix='trex-storage-tests-'))
        self.root = self.scratch / '.tmp'
        self.root.mkdir()
        self.old = self.root / 'trex-old-build'
        for name in ['trex-reliability-build', 'trex-ownership-build', 'trex-old-build']:
            self.binary(name, 'T-Rex.dll', b'MZ' + b'fixture' * 1024)
        self.processes = {'complete': True, 'observed_utc': storage.utc(), 'processes': []}

    def tearDown(self):
        # Verify the absolute target before recursive fixture cleanup. Never follow junctions.
        target = storage.full(self.scratch)
        prefix = storage.full(tempfile.gettempdir()) + os.sep + 'trex-storage-tests-'
        self.assertTrue(target.startswith(prefix))
        for directory, children, files in os.walk(target, topdown=True, followlinks=False):
            for name in list(children):
                path = Path(directory) / name
                if getattr(os.lstat(path), 'st_file_attributes', 0) & 0x400:
                    os.rmdir(path)
                    children.remove(name)
        shutil.rmtree(target)

    def binary(self, name, filename, contents=b'fixture' * 2048):
        path = self.root / name / 'Trex.Desktop' / 'Debug' / 'net10.0' / filename
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(contents)
        return path

    def manifest(self):
        files, dirs, skipped = storage.scan(self.root)
        return storage.plan(self.root, files, skipped, self.processes)

    def apply(self, manifest):
        return storage.apply(self.root, manifest, self.processes, self.scratch / 'result.json')

    def test_dry_run_retains_two_slots_and_every_file(self):
        before = {str(p) for p in self.root.rglob('*')}
        plan = self.manifest()
        self.assertEqual({'trex-old-build'}, {row['path'] for row in plan['entries'] if row['disposable']})
        self.assertEqual(before, {str(p) for p in self.root.rglob('*')})

    def test_exact_disposable_output_removed_current_outputs_preserved(self):
        result = self.apply(self.manifest())
        self.assertEqual([], result['failures'])
        self.assertFalse(self.old.exists())
        self.assertTrue((self.root / 'trex-reliability-build').exists())
        self.assertTrue((self.root / 'trex-ownership-build').exists())
        self.assertGreater(result['released_file_allocation_bytes'], 0)

    def test_active_process_reference_prevents_deletion(self):
        self.processes['processes'] = [{'pid': 123, 'temporary_roots': ['trex-old-build'], 'executable': ''}]
        self.assertFalse(any(row['disposable'] for row in self.manifest()['entries']))

    def test_running_module_hardlink_alias_is_retained(self):
        original = self.binary('trex-old-build', 'shared-runtime.dll')
        live = self.root / 'trex-reliability-build' / 'Trex.Desktop' / 'Debug' / 'net10.0' / 'live-runtime.dll'
        os.link(original, live)
        self.processes['processes'] = [{'pid': 123, 'temporary_roots': ['trex-reliability-build'], 'modules': [str(live)]}]
        self.assertFalse(any(row['disposable'] for row in self.manifest()['entries']))

    def test_profile_memory_and_user_source_in_build_are_never_candidates(self):
        self.binary('trex-old-build', 'home/settings.json', b'preserve')
        self.binary('trex-old-build', 'memory.sqlite', b'preserve')
        self.binary('trex-old-build', 'user-source.cs', b'preserve')
        self.assertFalse(any(row['disposable'] for row in self.manifest()['entries']))

    def test_credentials_and_unknown_files_are_retained_even_inside_build_output(self):
        for filename in ['.env', 'server.key', 'certificate.pfx', 'credentials.JSON', 'unique-notes.md', 'obj/user-source.cs']:
            with self.subTest(filename=filename):
                path = self.binary('trex-old-build', filename, b'preserve unique data')
                self.assertFalse(any(row['disposable'] for row in self.manifest()['entries']))
                path.unlink()

    def test_compressed_file_uses_physical_size_and_deletes_under_exclusive_handle(self):
        path = self.binary('trex-old-build', 'compressed.dll', b'a' * 131072)
        subprocess.run(['compact.exe', '/C', '/I', '/Q', str(path)], check=True, capture_output=True)
        info = storage.metadata(path)
        self.assertLess(info['allocated_bytes'], info['logical_bytes'])
        manifest = self.manifest()
        result = self.apply(manifest)
        self.assertEqual([], result['failures'])
        self.assertEqual(manifest['selected_totals']['reclaimable_allocation_bytes'], result['released_file_allocation_bytes'])

    def test_shared_external_hardlink_reclaims_no_data_for_shared_file(self):
        original = self.binary('trex-old-build', 'shared.dll')
        retained = self.root / 'retained-cache.dll'
        os.link(original, retained)
        manifest = self.manifest()
        marker = next(row for row in manifest['deletion_files'] if row['path'].endswith('T-Rex.dll'))
        result = self.apply(manifest)
        self.assertEqual(marker['allocated_bytes'], result['released_file_allocation_bytes'])
        self.assertEqual(b'fixture' * 2048, retained.read_bytes())
        self.assertEqual(1, storage.metadata(retained)['links'])

    def test_two_internal_hardlinks_count_allocation_once(self):
        first = self.binary('trex-old-build', 'a.dll')
        second = first.with_name('b.dll')
        os.link(first, second)
        manifest = self.manifest()
        result = self.apply(manifest)
        self.assertEqual(manifest['selected_totals']['reclaimable_allocation_bytes'], result['released_file_allocation_bytes'])
        self.assertFalse(first.exists())
        self.assertFalse(second.exists())

    def test_locked_file_retains_entire_root(self):
        locked = self.binary('trex-old-build', 'locked.dll')
        manifest = self.manifest()
        handle = storage.open_handle(locked, deleting=True)
        try:
            try:
                result = self.apply(manifest)
                self.assertEqual(0, result['deleted_files'])
                self.assertTrue(result['failures'])
            except ValueError:
                pass  # The fresh rescan may reject the locked root even earlier.
            self.assertTrue(locked.exists())
            self.assertTrue((locked.parent / 'T-Rex.dll').exists())
        finally:
            storage.K.CloseHandle(handle)

    def test_changed_manifest_file_is_rejected_before_deletion(self):
        manifest = self.manifest()
        self.binary('trex-old-build', 'T-Rex.dll', b'changed')
        with self.assertRaises(ValueError):
            self.apply(manifest)
        self.assertTrue(self.old.exists())

    def test_new_file_in_candidate_requires_a_new_manifest(self):
        manifest = self.manifest()
        added = self.binary('trex-old-build', 'new-build.dll')
        with self.assertRaises(ValueError):
            self.apply(manifest)
        self.assertTrue(added.exists())
        self.assertTrue((added.parent / 'T-Rex.dll').exists())

    def test_empty_profile_cannot_be_deleted_by_forging_directory_entry(self):
        manifest = self.manifest()
        profile = self.root / 'trex-user-review' / 'home'
        profile.mkdir(parents=True)
        manifest['entries'].append({'path': 'trex-user-review', 'disposable': True})
        with self.assertRaises(ValueError):
            self.apply(manifest)
        self.assertTrue(profile.exists())

    def test_escape_and_root_deletion_are_rejected(self):
        for path in [self.root, self.root / '..' / 'outside', self.scratch / '.tmp-other' / 'file']:
            with self.assertRaises(ValueError):
                storage.boundary(path, self.root)

    def test_hand_edited_profile_entry_cannot_authorize_deletion(self):
        manifest = self.manifest()
        profile = self.root / 'trex-user-review' / 'home' / 'memory.sqlite'
        profile.parent.mkdir(parents=True)
        profile.write_bytes(b'unique user memory')
        manifest['deletion_files'].append({'path': os.path.relpath(profile, self.root), **storage.metadata(profile)})
        with self.assertRaises(ValueError):
            self.apply(manifest)
        self.assertEqual(b'unique user memory', profile.read_bytes())

    def test_stale_or_incomplete_process_inventory_blocks_cleanup(self):
        manifest = self.manifest()
        self.processes['complete'] = False
        with self.assertRaises(ValueError):
            self.apply(manifest)
        self.processes.update(complete=True, observed_utc=(dt.datetime.now(dt.timezone.utc) - dt.timedelta(minutes=5)).isoformat())
        with self.assertRaises(ValueError):
            self.apply(manifest)
        self.assertTrue(self.old.exists())

    def test_junction_is_not_traversed_or_deleted(self):
        outside = self.scratch / 'outside'
        outside.mkdir()
        sentinel = outside / 'keep.txt'
        sentinel.write_text('preserve unrelated data')
        junction = self.old / 'linked'
        pwsh = Path.home() / '.cache/codex-runtimes/codex-primary-runtime/dependencies/native/powershell/pwsh.exe'
        literal = lambda value: "'" + str(value).replace("'", "''") + "'"
        subprocess.run([str(pwsh), '-NoProfile', '-NonInteractive', '-Command',
                        'New-Item -ItemType Junction -Path ' + literal(junction) + ' -Target ' + literal(outside) + ' | Out-Null'], check=True, capture_output=True)
        files, dirs, skipped = storage.scan(self.root)
        self.assertTrue(any(row['path'].endswith('linked') for row in skipped))
        self.assertFalse(any(row['path'].endswith('keep.txt') for row in files))
        self.assertFalse(any(row['disposable'] for row in storage.plan(self.root, files, skipped, self.processes)['entries']))
        with self.assertRaises(ValueError):
            storage.boundary(junction / 'keep.txt', self.root)
        self.assertEqual('preserve unrelated data', sentinel.read_text())

if __name__ == '__main__':
    unittest.main(verbosity=2)
