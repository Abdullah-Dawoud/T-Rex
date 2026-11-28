using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Trex.Core.Updates;

namespace Trex.Core.Connections;

/// <summary>
/// Path-safe archive extraction for verified portable packages (tar and a pinned 7-Zip decoder).
/// Refuses links, junctions, path escapes, encrypted entries and oversized archives.
/// </summary>
public static class VerifiedArchive
{
    public const string ExtractorSha256 = "9bf582b894dfa665f852d7e9112b02290a1c303c2d95a21fcdc41ffcb03143b7";
    private const long ExpandedLimit = 18L * 1024 * 1024 * 1024;

    private static string TarPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "tar.exe");
    internal static string EntryPath(string root, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Any(c => char.IsControl(c) || c is ':' or '*' or '?' or '"' or '<' or '>' or '|') || name.StartsWith('/') || name.StartsWith('\\') || name.Split('/','\\').Any(part => part is ".." or "." || part.TrimEnd(' ','.') != part || Regex.IsMatch(part,@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))) throw new InstallFailedException("The archive contains an unsafe path.");
        var target = Path.GetFullPath(Path.Combine(root,name.Replace('/',Path.DirectorySeparatorChar)));
        if (!target.StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) throw new InstallFailedException("The archive escapes its installation folder.");
        return target;
    }
    internal static void SafePath(string path)
    {
        for (var item = Path.GetFullPath(path); !string.IsNullOrEmpty(item); item = Path.GetDirectoryName(item))
            if ((Directory.Exists(item) || File.Exists(item)) && (File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0) throw new InstallFailedException("Installation paths cannot contain links or junctions.");
    }

    internal static IEnumerable<FileInfo> SafeFiles(string root, Action? check = null)
    {
        check?.Invoke(); SafePath(root);
        var pending = new Stack<(DirectoryInfo Folder,int Depth)>(); pending.Push((new DirectoryInfo(root),0)); var entries=0;
        while(pending.Count>0)
        {
            var folder=pending.Pop(); if(folder.Depth>100) throw new InstallFailedException("The installation has too many nested folders.");
            foreach(var entry in folder.Folder.EnumerateFileSystemInfos())
            {
                check?.Invoke();
                // Directory enumeration supplies attributes and file size in one native scan.
                // Validate every entry, including directories, without reopening all its ancestors.
                var attributes = entry.Attributes;
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new InstallFailedException("Installation paths cannot contain links or junctions.");
                if(++entries>150000) throw new InstallFailedException("The installation has too many files.");
                if((attributes & FileAttributes.Directory) != 0) pending.Push(((DirectoryInfo)entry,folder.Depth+1)); else yield return (FileInfo)entry;
            }
        }
    }

    public static async Task ExtractVerifiedAsync(string archive, string destination, Action check, CancellationToken cancellationToken, string? extractor = null)
    {
        if (extractor is not null)
        {
            SafePath(extractor);
            if (!File.Exists(extractor) || await UpdateService.HashFileAsync(extractor, cancellationToken).ConfigureAwait(false) != ExtractorSha256)
                throw new InstallFailedException("The private archive decoder failed integrity verification.");
            var detail = await ArchiveProcessAsync(extractor,["l","-slt","-ba","--",archive],check,cancellationToken).ConfigureAwait(false);
            ValidateSevenZipListing(detail,destination);
            check();
            await ArchiveProcessAsync(extractor,["x","-y","-o" + destination,"--",archive],check,cancellationToken).ConfigureAwait(false);
            foreach (var file in SafeFiles(destination,check)) { }
            return;
        }
        var listing = await TarAsync(["-tvf",archive],check,cancellationToken).ConfigureAwait(false);
        long total = 0; var count = 0; var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in listing.Split('\n',StringSplitOptions.RemoveEmptyEntries))
        {
            var match = Regex.Match(line.TrimEnd('\r'), @"^([-d])[rwxstST-]{9}\s+\d+\s+\S+\s+\S+\s+(\d+)\s+\S+\s+\d+\s+\S+\s+(.+)$",RegexOptions.CultureInvariant);
            if (!match.Success) throw new InstallFailedException("The archive contains an unsupported entry or link.");
            var name = match.Groups[3].Value.TrimEnd('/'); EntryPath(destination,name);
            if (!names.Add(name) || ++count > 150000) throw new InstallFailedException("The archive contains duplicate paths or too many entries.");
            total = checked(total + long.Parse(match.Groups[2].Value,System.Globalization.CultureInfo.InvariantCulture));
            if (total > ExpandedLimit) throw new InstallFailedException("The archive exceeds its expanded size limit.");
        }
        if (count == 0) throw new InstallFailedException("The archive is empty.");
        check(); await TarAsync(["-xf",archive,"-C",destination,"--no-same-owner","--no-same-permissions"],check,cancellationToken).ConfigureAwait(false);
        foreach (var file in SafeFiles(destination,check)) { }
    }
    internal static void ValidateSevenZipListing(string listing, string destination)
    {
        long total = 0; var count = 0; var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var block in Regex.Split(listing.Trim(), @"\r?\n\s*\r?\n"))
        {
            var fields = new Dictionary<string,string>(StringComparer.Ordinal);
            foreach (var line in block.Split('\n',StringSplitOptions.RemoveEmptyEntries))
            {
                var separator = line.IndexOf(" = ",StringComparison.Ordinal);
                if (separator < 1 || !fields.TryAdd(line[..separator],line[(separator+3)..].TrimEnd('\r')))
                    throw new InstallFailedException("The archive listing is malformed.");
            }
            if (!fields.TryGetValue("Path",out var name) || !fields.TryGetValue("Size",out var size) ||
                !long.TryParse(size,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var bytes) ||
                fields.GetValueOrDefault("Encrypted") != "-" || fields.Keys.Any(k => k.Contains("Link",StringComparison.OrdinalIgnoreCase)) ||
                !fields.TryGetValue("Attributes",out var attributes) || attributes.Any(c => !"DARS H_-01234567".Contains(c)))
                throw new InstallFailedException("The archive contains an unsupported entry or link.");
            EntryPath(destination,name);
            if (!names.Add(name.Replace('\\','/')) || ++count > 150000) throw new InstallFailedException("The archive contains duplicate paths or too many entries.");
            total = checked(total + bytes);
            if (total > ExpandedLimit) throw new InstallFailedException("The archive exceeds its expanded size limit.");
        }
        if (count == 0) throw new InstallFailedException("The archive is empty.");
    }
    private static async Task<string> TarAsync(string[] arguments, Action check, CancellationToken cancellationToken)
        => await ArchiveProcessAsync(TarPath,arguments,check,cancellationToken).ConfigureAwait(false);
    private static async Task<string> ArchiveProcessAsync(string executable, string[] arguments, Action check, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); deadline.CancelAfter(TimeSpan.FromMinutes(20)); cancellationToken = deadline.Token;
        check(); var start = new ProcessStartInfo(executable) { UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true };
        start.Environment["LC_ALL"]="C"; foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InstallFailedException("The built-in archive tool could not start.");
        using var registration = cancellationToken.Register(() => { try { process.Kill(true); } catch (InvalidOperationException) { } });
        async Task<string> ReadAsync(StreamReader reader) { var text=new StringBuilder(); var buffer=new char[8192]; while (true) { var n=await reader.ReadAsync(buffer,cancellationToken).ConfigureAwait(false); if(n==0) break; if(text.Length+n>32*1024*1024) { process.Kill(true); throw new InstallFailedException("The archive listing is too large."); } text.Append(buffer,0,n); } return text.ToString(); }
        var stdout=ReadAsync(process.StandardOutput); var stderr=ReadAsync(process.StandardError);
        try { while (!process.HasExited) { check(); await Task.Delay(100,cancellationToken).ConfigureAwait(false); } await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false); var output=await stdout.ConfigureAwait(false); var error=await stderr.ConfigureAwait(false); if(process.ExitCode!=0) throw new InstallFailedException("The archive decoder could not read the verified package: " + error.Trim()[..Math.Min(error.Trim().Length,512)]); return output; }
        finally { if(!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false); } }
    }
}
