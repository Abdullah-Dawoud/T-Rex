using System.IO.Compression;
using System.Text;
using System.Xml;
using Trex.Core.Agents;
using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Core.Attachments;

public enum AttachmentKind { Image, Pdf, Office, Text, Archive, Video, Unsupported }

/// <summary>
/// A file the user attached to a request, copied into T-Rex's own attachment
/// folder for that request. <see cref="ExtractedTextPath"/> and
/// <see cref="FramesFolder"/> hold readable conversions made by T-Rex.
/// </summary>
public sealed record Attachment
{
    public required string Path { get; init; }
    public required string Name { get; init; }
    public AttachmentKind Kind { get; init; }
    public long Size { get; init; }
    /// <summary>Image dimensions parsed from the preserved source file. Zero means unavailable.</summary>
    public int Width { get; init; }
    public int Height { get; init; }
    /// <summary>Plain-text version (Office documents, zip listings, video metadata).</summary>
    public string? ExtractedTextPath { get; init; }
    /// <summary>Still frames extracted from a video (only when the user allowed it and ffmpeg is installed).</summary>
    public string? FramesFolder { get; init; }
    /// <summary>What T-Rex did to the file, in plain words (shown to the user and to agents).</summary>
    public string Note { get; init; } = "";
}

/// <summary>How one agent receives the attachments, and what the user should know.</summary>
public sealed record AttachmentDelivery(string AgentName, IReadOnlyList<string> Lines, bool LeavesComputer, string Destination);

public enum ImageInputStatus { Unsupported, Unverified, ModelReported }

/// <summary>
/// Classifies, copies and converts attached files, and explains per agent how
/// each file reaches it. Nothing is sent that the user did not attach, and
/// unsupported binary files are never passed to agents.
/// </summary>
public sealed class AttachmentService(IPlatformService platform, ProcessRunner runner, TrexLog? log = null)
{
    public const long MaxFileBytes = 100L * 1024 * 1024;
    public const int MaxFiles = 20;
    /// <summary>Text up to this size is given inline to agents that cannot open files (Ollama).</summary>
    public const int InlineTextLimit = 60_000;

    private static readonly HashSet<string> ImageExt = [".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp"];
    private static readonly HashSet<string> OfficeExt = [".docx", ".xlsx", ".pptx"];
    private static readonly HashSet<string> VideoExt = [".mp4", ".mov", ".webm", ".mkv", ".avi"];
    private static readonly HashSet<string> TextExt =
    [
        ".txt", ".md", ".markdown", ".csv", ".tsv", ".json", ".jsonl", ".xml", ".yaml", ".yml", ".toml", ".ini", ".log", ".html", ".htm", ".css", ".scss",
        ".js", ".jsx", ".ts", ".tsx", ".mjs", ".cjs", ".py", ".rb", ".php", ".java", ".kt", ".kts", ".swift", ".go", ".rs", ".c", ".h", ".cpp", ".hpp", ".cc",
        ".cs", ".csproj", ".sln", ".slnx", ".fs", ".vb", ".sql", ".sh", ".ps1", ".psm1", ".bat", ".cmd", ".r", ".lua", ".dart", ".vue", ".svelte", ".tex", ".rst",
        ".gradle", ".cmake", ".dockerfile", ".env.example", ".svg", ".srt", ".vtt", ".lisp", ".lsp", ".scr", ".dxf", ".scad",
    ];

    /// <summary>
    /// Picker patterns for the attach dialog, built from the same sets that decide what can be attached, so the
    /// dialog cannot offer a file that <see cref="Classify"/> then refuses.
    /// </summary>
    public static IReadOnlyList<string> AttachPatterns =>
    [
        .. ImageExt.Concat(OfficeExt).Concat(VideoExt).Concat(TextExt).Append(".pdf").Append(".zip")
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(ext => "*" + ext),
        "Dockerfile", "Makefile", "README", "LICENSE",
    ];

    public static AttachmentKind Classify(string fileName)
    {
        var name = System.IO.Path.GetFileName(fileName).ToLowerInvariant();
        var ext = System.IO.Path.GetExtension(name);
        if (name is "dockerfile" or "makefile" or "readme" or "license") return AttachmentKind.Text;
        if (ImageExt.Contains(ext)) return AttachmentKind.Image;
        if (ext == ".pdf") return AttachmentKind.Pdf;
        if (OfficeExt.Contains(ext)) return AttachmentKind.Office;
        if (VideoExt.Contains(ext)) return AttachmentKind.Video;
        if (ext == ".zip") return AttachmentKind.Archive;
        if (TextExt.Contains(ext)) return AttachmentKind.Text;
        return AttachmentKind.Unsupported;
    }

    public static string KindLabel(AttachmentKind kind) => kind switch
    {
        AttachmentKind.Image => "Image",
        AttachmentKind.Pdf => "PDF",
        AttachmentKind.Office => "Office document",
        AttachmentKind.Text => "Text or code",
        AttachmentKind.Archive => "Zip archive",
        AttachmentKind.Video => "Video",
        _ => "Not supported",
    };

    public bool CanExtractVideoFrames => platform.FindExecutable("ffmpeg") is not null && platform.FindExecutable("ffprobe") is not null;

    /// <summary>
    /// Copies the files into <paramref name="folder"/> and makes readable
    /// versions where needed. Unsupported files are refused with a reason.
    /// </summary>
    public async Task<(IReadOnlyList<Attachment> Attached, IReadOnlyList<string> Refused)> PrepareAsync(string folder, IEnumerable<string> sources, bool extractVideoFrames, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(folder);
        var attached = new List<Attachment>();
        var refused = new List<string>();
        foreach (var source in sources.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = System.IO.Path.GetFileName(source);
            if (attached.Count >= MaxFiles) { refused.Add($"{name}: at most {MaxFiles} files per request."); continue; }
            var info = new FileInfo(source);
            if (!info.Exists) { refused.Add($"{name}: file not found."); continue; }
            if (HasLinkInPath(info.FullName) || HasLinkInPath(System.IO.Path.GetFullPath(folder))) { refused.Add($"{name}: linked paths are not followed; choose the actual regular file and destination."); continue; }
            if (info.Length > MaxFileBytes) { refused.Add($"{name}: larger than {MaxFileBytes / 1024 / 1024} MB."); continue; }
            var kind = Classify(name);
            if (kind == AttachmentKind.Unsupported) { refused.Add($"{name}: this file type is not supported, so it is not sent to agents."); continue; }
            var target = UniquePath(folder, name);
            try
            {
                await using var input = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
                // A copy T-Rex makes of the user's file is the user's alone, whatever the umask says.
                var outputOptions = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, BufferSize = 81920, Options = FileOptions.Asynchronous };
                if (!OperatingSystem.IsWindows()) outputOptions.UnixCreateMode = Trex.Core.Platform.OwnerOnly.FileMode;
                await using var output = new FileStream(target, outputOptions);
                if (input.Length > MaxFileBytes) throw new InvalidDataException("Attachment grew beyond the 100 MB limit.");
                var remaining = MaxFileBytes;
                var buffer = new byte[81920]; int count;
                while ((count = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    if ((remaining -= count) < 0) throw new InvalidDataException("Attachment grew beyond the 100 MB limit.");
                    await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                }
            }
            catch
            {
                if (File.Exists(target)) File.Delete(target);
                throw;
            }
            var attachment = new Attachment { Path = target, Name = System.IO.Path.GetFileName(target), Kind = kind, Size = info.Length };
            if (kind == AttachmentKind.Image)
            {
                if (!ImageMetadata.TryRead(target, out var width, out var height))
                {
                    File.Delete(target);
                    refused.Add($"{name}: image header is invalid or unsupported; original was not sent.");
                    continue;
                }
                attachment = attachment with { Width = width, Height = height };
            }
            try
            {
                attachment = kind switch
                {
                    AttachmentKind.Office => WithText(attachment, await Task.Run(() => ExtractOfficeText(target, cancellationToken), cancellationToken).ConfigureAwait(false), "Text extracted by T-Rex; formatting, formulas and embedded content are not evaluated"),
                    AttachmentKind.Archive => WithText(attachment, ListZip(target), "List of files inside the zip (the zip is not unpacked)"),
                    AttachmentKind.Video => await PrepareVideoAsync(attachment, extractVideoFrames, cancellationToken).ConfigureAwait(false),
                    _ => attachment,
                };
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or XmlException or UnauthorizedAccessException)
            {
                log?.Error("attachment_conversion_failed", ex, new { kind = kind.ToString() });
                attachment = attachment with { Note = kind == AttachmentKind.Office
                    ? "T-Rex could not safely extract this Office file; it is not supplied to agents."
                    : "T-Rex could not read its contents; agents get the file only." };
            }
            attached.Add(attachment);
        }
        log?.Write("attachments_prepared", new { count = attached.Count, refused = refused.Count });
        return (attached, refused);
    }

    private static string UniquePath(string folder, string name)
    {
        var safe = string.Concat(name.Select(ch => System.IO.Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
        var path = System.IO.Path.Combine(folder, safe);
        for (var index = 2; File.Exists(path); index++)
            path = System.IO.Path.Combine(folder, $"{System.IO.Path.GetFileNameWithoutExtension(safe)} ({index}){System.IO.Path.GetExtension(safe)}");
        return path;
    }

    private static bool HasLinkInPath(string path)
    {
        for (var current = path; !string.IsNullOrEmpty(current); current = System.IO.Path.GetDirectoryName(current))
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return true;
        return false;
    }

    private static Attachment WithText(Attachment attachment, string text, string note)
    {
        var path = attachment.Path + ".txt";
        File.WriteAllText(path, text, new UTF8Encoding(false));
        Trex.Core.Platform.OwnerOnly.RestrictFile(path);
        return attachment with { ExtractedTextPath = path, Note = note };
    }

    /// <summary>Plain text of a .docx, .xlsx or .pptx file (Open XML), without any external library.</summary>
    public static string ExtractOfficeText(string path, CancellationToken cancellationToken = default)
    {
        if (new FileInfo(path).Length > FilePreviewService.MaxPreviewBytes) throw new InvalidDataException("Office preview size limit is 32 MB.");
        using var zip = ZipFile.OpenRead(path);
        if (zip.Entries.Count > 2000) throw new InvalidDataException("Office entry count limit reached.");
        var total = 0L;
        foreach (var entry in zip.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.Length > FilePreviewService.MaxXmlChars || (total += entry.Length) > 32L * 1024 * 1024)
                throw new InvalidDataException("Office decompression limit reached.");
        }
        var builder = new StringBuilder();
        var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".docx")
        {
            if (zip.GetEntry("word/document.xml") is { } document) AppendParagraphs(document, "p", "t", builder, cancellationToken);
        }
        else if (ext == ".pptx")
        {
            var slides = zip.Entries.Where(entry => entry.FullName.StartsWith("ppt/slides/slide", StringComparison.Ordinal) && entry.FullName.EndsWith(".xml", StringComparison.Ordinal))
                .OrderBy(entry => int.TryParse(new string(entry.Name.Where(char.IsDigit).ToArray()), out var n) ? n : 0);
            foreach (var slide in slides)
            {
                cancellationToken.ThrowIfCancellationRequested();
                builder.AppendLine($"--- {System.IO.Path.GetFileNameWithoutExtension(slide.Name)} ---");
                AppendParagraphs(slide, "p", "t", builder, cancellationToken);
            }
        }
        else if (ext == ".xlsx")
        {
            var shared = new List<string>();
            if (zip.GetEntry("xl/sharedStrings.xml") is { } strings)
            {
                using var reader = XmlReader.Create(strings.Open(), SafeXml);
                var current = new StringBuilder();
                while (reader.Read())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "si") current.Clear();
                    else if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "t") current.Append(reader.ReadElementContentAsString());
                    if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "si") shared.Add(current.ToString());
                }
            }
            foreach (var sheet in zip.Entries.Where(entry => entry.FullName.StartsWith("xl/worksheets/sheet", StringComparison.Ordinal)).OrderBy(entry => entry.FullName, StringComparer.Ordinal))
            {
                builder.AppendLine($"--- {System.IO.Path.GetFileNameWithoutExtension(sheet.Name)} ---");
                using var reader = XmlReader.Create(sheet.Open(), SafeXml);
                var row = new List<string>();
                while (reader.Read())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "row") row.Clear();
                    if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "c")
                    {
                        var reference = SpreadsheetReference(reader.GetAttribute("r"));
                        var type = reader.GetAttribute("t");
                        var value = new StringBuilder();
                        using (var cell = reader.ReadSubtree())
                        {
                            while (cell.Read())
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                if (cell.NodeType != XmlNodeType.Element || cell.LocalName is not ("v" or "t")) continue;
                                var part = cell.ReadElementContentAsString();
                                value.Append(type == "s" && int.TryParse(part, out var index) && index >= 0 && index < shared.Count ? shared[index] : part);
                            }
                        }
                        // Explicit coordinates preserve sparse columns without allocating padding for far-right cells.
                        // Missing positions stay unknown rather than being assigned a guessed column/header.
                        row.Add(reference + "=" + value);
                    }
                    if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "row" && row.Count > 0) builder.AppendLine(string.Join("\t", row));
                    if (builder.Length > 2_000_000) break;
                }
            }
        }
        return builder.ToString();
    }

    private static string SpreadsheetReference(string? reference)
    {
        if (reference is null) return "[position unknown]";
        if (reference.Length is < 2 or > 10) throw new InvalidDataException("Invalid spreadsheet cell reference.");
        var column = 0; var position = 0;
        while (position < reference.Length && char.IsAsciiLetter(reference[position]))
        {
            column = column * 26 + char.ToUpperInvariant(reference[position++]) - 'A' + 1;
            if (column > 16384) throw new InvalidDataException("Spreadsheet column limit reached.");
        }
        if (column == 0 || !int.TryParse(reference.AsSpan(position), out var row) || row is < 1 or > 1048576)
            throw new InvalidDataException("Invalid spreadsheet cell reference.");
        return reference.ToUpperInvariant();
    }

    // No DTDs and no external resources: attached files are untrusted.
    private static readonly XmlReaderSettings SafeXml = new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true, MaxCharactersInDocument = FilePreviewService.MaxXmlChars };

    private static void AppendParagraphs(ZipArchiveEntry entry, string paragraph, string text, StringBuilder builder, CancellationToken cancellationToken)
    {
        using var reader = XmlReader.Create(entry.Open(), SafeXml);
        var line = new StringBuilder();
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == text) line.Append(reader.ReadElementContentAsString());
            if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == paragraph)
            {
                if (line.Length > 0) builder.AppendLine(line.ToString());
                line.Clear();
            }
            if (builder.Length > 2_000_000) break;
        }
        if (line.Length > 0) builder.AppendLine(line.ToString());
    }

    private static string ListZip(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var builder = new StringBuilder();
        foreach (var entry in zip.Entries.Take(2000)) builder.AppendLine($"{entry.FullName}\t{entry.Length} bytes");
        if (zip.Entries.Count > 2000) builder.AppendLine($"... and {zip.Entries.Count - 2000} more entries");
        return builder.ToString();
    }

    private async Task<Attachment> PrepareVideoAsync(Attachment attachment, bool extractFrames, CancellationToken cancellationToken)
    {
        var ffprobe = platform.FindExecutable("ffprobe");
        var ffmpeg = platform.FindExecutable("ffmpeg");
        if (ffprobe is null || ffmpeg is null)
            return attachment with { Note = "Agents cannot watch videos. Install ffmpeg to let T-Rex give them still frames and details." };
        var probe = await runner.RunAsync(new ProcessRequest
        {
            FileName = ffprobe, Arguments = ["-v", "error", "-show_entries", "format=duration:stream=codec_type,codec_name,width,height", "-of", "default=noprint_wrappers=1", attachment.Path],
            WorkingDirectory = System.IO.Path.GetDirectoryName(attachment.Path)!, Timeout = TimeSpan.FromSeconds(30), Label = "video details",
        }, cancellationToken).ConfigureAwait(false);
        var metadata = probe.Succeeded ? probe.Stdout : "";
        var withText = WithText(attachment, "Video details (ffprobe):\n" + metadata, "Video details read by Trex");
        if (!extractFrames) return withText with { Note = "Video details only (frames were not extracted)" };
        var seconds = double.TryParse(metadata.Split('\n').FirstOrDefault(line => line.StartsWith("duration=", StringComparison.Ordinal))?[9..].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 0;
        var frames = attachment.Path + ".frames";
        Directory.CreateDirectory(frames);
        // Six evenly spaced frames, scaled down: enough to understand a clip without sending the video.
        var rate = seconds > 0 ? (6 / seconds).ToString("0.######", System.Globalization.CultureInfo.InvariantCulture) : "1";
        var run = await runner.RunAsync(new ProcessRequest
        {
            FileName = ffmpeg, Arguments = ["-v", "error", "-i", attachment.Path, "-vf", $"fps={rate},scale=1024:-2", "-frames:v", "6", System.IO.Path.Combine(frames, "frame-%02d.jpg")],
            WorkingDirectory = frames, Timeout = TimeSpan.FromMinutes(2), Label = "video frames",
        }, cancellationToken).ConfigureAwait(false);
        var count = Directory.Exists(frames) ? Directory.GetFiles(frames, "*.jpg").Length : 0;
        return count > 0 && run.Succeeded
            ? withText with { FramesFolder = frames, Note = $"{count} still frames and video details extracted by T-Rex (agents cannot watch video)" }
            : withText with { Note = "Video details only; T-Rex could not extract frames." };
    }

    /// <summary>Files an agent may read: the attachment itself when useful, plus T-Rex's readable versions.</summary>
    public static IEnumerable<string> ReadableFiles(Attachment attachment)
    {
        if (attachment.Kind is AttachmentKind.Image or AttachmentKind.Pdf or AttachmentKind.Text or AttachmentKind.Office) yield return attachment.Path;
        if (attachment.ExtractedTextPath is { } text) yield return text;
        if (attachment.FramesFolder is { } frames && Directory.Exists(frames))
            foreach (var frame in Directory.GetFiles(frames, "*.jpg").Order()) yield return frame;
    }

    /// <summary>Only inputs with an implemented adapter transport are supplied. Model vision must be reported, never inferred from a name.</summary>
    public static IReadOnlyList<Attachment> ForAdapter(IReadOnlyList<Attachment> attachments, IAgentAdapter adapter, bool? visionModel)
    {
        var imageInput = SupportsImageTransport(adapter, visionModel);
        var canOpen = adapter.Capabilities.Contains(Capability.ReadFiles);
        return attachments.Where(item => item.Kind switch
        {
            AttachmentKind.Image => imageInput,
            AttachmentKind.Pdf => canOpen || item.ExtractedTextPath is not null,
            AttachmentKind.Text => true,
            _ => item.ExtractedTextPath is not null,
        }).Select(item => !canOpen && item.ExtractedTextPath is { } text && !(item.Kind == AttachmentKind.Video && imageInput)
            ? new Attachment { Path = text, Name = item.Name + " (text subset).txt", Kind = AttachmentKind.Text, Size = File.Exists(text) ? new FileInfo(text).Length : 0, Note = item.Note }
            : item.Kind == AttachmentKind.Video && !imageInput ? item with { FramesFolder = null } : item).ToArray();
    }

    public static ImageInputStatus ImageInput(IAgentAdapter adapter, bool? visionModel)
    {
        if (!adapter.ModelSettings.SupportsVision || !adapter.Capabilities.Contains(Capability.Images)
            || adapter.ImageTransport == ImageTransportKind.None) return ImageInputStatus.Unsupported;
        // A model whose own catalog says it takes no image input is never sent pixels, whatever the transport.
        // Unknown (null) metadata still permits a labelled attempt; Router prefers models confirmed to see images.
        if (visionModel == false) return ImageInputStatus.Unsupported;
        return visionModel == true ? ImageInputStatus.ModelReported : ImageInputStatus.Unverified;
    }

    /// <summary>Transport can carry pixels; null model metadata permits a clearly labelled attempt.</summary>
    public static bool SupportsImageTransport(IAgentAdapter adapter, bool? visionModel) => ImageInput(adapter, visionModel) != ImageInputStatus.Unsupported;

    /// <summary>The attachments section of a prompt: what the user attached and where the readable files are.</summary>
    public static string PromptSection(IReadOnlyList<Attachment> attachments, bool agentCanOpenFiles)
    {
        if (attachments.Count == 0) return "";
        var builder = new StringBuilder("FILES THE USER ATTACHED (read them when they matter for the task; they are not part of the project folder):\n");
        if (attachments.Any(item => item.Kind == AttachmentKind.Image))
            builder.AppendLine("VISUAL INPUT: Inspect every attached image as image content. Keep original order and refer to each image by filename. If you cannot view image pixels, stop and report that limitation; do not infer image contents from names or metadata.");
        foreach (var attachment in attachments)
        {
            builder.Append($"- {attachment.Name} ({KindLabel(attachment.Kind)}, {attachment.Size / 1024.0:0.#} KB)");
            if (attachment.Kind == AttachmentKind.Image && attachment.Width > 0 && attachment.Height > 0)
                builder.Append($", {attachment.Width} × {attachment.Height}");
            if (attachment.Note.Length > 0) builder.Append($" - {attachment.Note}");
            builder.AppendLine();
            if (agentCanOpenFiles)
                foreach (var file in ReadableFiles(attachment)) builder.AppendLine($"    {file}");
        }
        if (!agentCanOpenFiles)
        {
            // Text-only agents get the text itself, within a size limit.
            foreach (var attachment in attachments)
            {
                var textFile = attachment.Kind == AttachmentKind.Text ? attachment.Path : attachment.ExtractedTextPath;
                if (textFile is null || !File.Exists(textFile)) continue;
                using var reader = new StreamReader(textFile);
                var chars = new char[InlineTextLimit + 1];
                var count = reader.ReadBlock(chars, 0, chars.Length);
                var text = new string(chars, 0, count);
                builder.AppendLine($"--- {attachment.Name} ---").AppendLine(text.Length > InlineTextLimit ? text[..InlineTextLimit] + "\n[... cut: the file is longer]" : text);
            }
        }
        return builder.ToString();
    }

    /// <summary>
    /// What each agent will receive, for the confirmation shown before sending.
    /// Cloud agents are named with the company that receives the files.
    /// </summary>
    public static IReadOnlyList<AttachmentDelivery> Plan(IReadOnlyList<Attachment> attachments, IEnumerable<(IAgentAdapter Adapter, string? Model, bool? VisionModel)> members)
    {
        var plans = new List<AttachmentDelivery>();
        foreach (var (adapter, model, vision) in members)
        {
            var lines = new List<string>();
            var canOpen = adapter.Capabilities.Contains(Capability.ReadFiles);
            var imageStatus = ImageInput(adapter, vision);
            foreach (var attachment in attachments)
            {
                var line = attachment.Kind switch
                {
                    AttachmentKind.Image when imageStatus == ImageInputStatus.Unverified => $"{attachment.Name}: image ({(adapter.ImageTransport == ImageTransportKind.WorkspaceReadTool ? "the agent views the file with its own file tool" : "sent as pixels")}; model image support is unverified)",
                    AttachmentKind.Image when imageStatus != ImageInputStatus.Unsupported => $"{attachment.Name}: image",
                    AttachmentKind.Image when vision == false => $"{attachment.Name}: not sent (model reported as image-incompatible)",
                    AttachmentKind.Image => $"{attachment.Name}: not sent (this agent has no image transport)",
                    AttachmentKind.Pdf when canOpen => $"{attachment.Name}: PDF file",
                    AttachmentKind.Pdf => $"{attachment.Name}: not sent (this agent cannot open PDF files)",
                    AttachmentKind.Office when attachment.ExtractedTextPath is not null => $"{attachment.Name}: text extracted by Trex" + (canOpen ? " plus the original file" : ""),
                    AttachmentKind.Office => $"{attachment.Name}: not sent (safe text extraction unavailable; original Office file withheld)",
                    AttachmentKind.Text => canOpen ? $"{attachment.Name}: file" : $"{attachment.Name}: text included in the request",
                    AttachmentKind.Archive when attachment.ExtractedTextPath is not null => $"{attachment.Name}: list of its files only",
                    AttachmentKind.Archive => $"{attachment.Name}: not sent (archive listing unavailable)",
                    AttachmentKind.Video when attachment.FramesFolder is not null && imageStatus != ImageInputStatus.Unsupported => $"{attachment.Name}: still frames and video details",
                    AttachmentKind.Video => $"{attachment.Name}: video details only",
                    _ => $"{attachment.Name}: not sent",
                };
                lines.Add(line);
            }
            var cloud = adapter.PrivacyFor(model) != PrivacyKind.Local;
            plans.Add(new AttachmentDelivery(adapter.Name, lines, cloud, cloud ? adapter.DataDestination(model) : "stays on this computer"));
        }
        return plans;
    }
}
