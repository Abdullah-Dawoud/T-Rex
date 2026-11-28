using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Trex.Core;
using Trex.Core.Memory;
using Trex.Core.Sessions;

namespace Trex.Cli;

/// <summary>Local fixtures only. Never mutates installed profiles or reports synthetic provider states as real accounts.</summary>
internal static class IntelligenceReviewSeed
{
    public static async Task<object> RunAsync(TrexCore core, string project)
    {
        var home = Path.GetFullPath(core.Platform.Paths.DataRoot);
        var phase = Directory.GetParent(home)?.FullName ?? "";
        var capabilitiesReview = Path.GetFileName(phase).StartsWith("trex-control-review-20261026-capabilities", StringComparison.OrdinalIgnoreCase);
        var experienceReview = Path.GetFileName(phase).Equals("trex-control-review-20261027-experience-v1", StringComparison.OrdinalIgnoreCase);
        if (!(Path.GetFileName(phase).StartsWith("trex-control-review-20261026-intelligence", StringComparison.OrdinalIgnoreCase) || capabilitiesReview || experienceReview)
            || !SessionStore.SamePath(Environment.GetEnvironmentVariable("TREX_HOME") ?? "", home)
            || !SessionStore.SamePath(project, Path.Combine(phase, "projects", "coding")))
            throw new InvalidOperationException("Intelligence fixtures require the explicit isolated review home and synthetic coding project.");
        var marker = Path.Combine(home, "intelligence-review-fixtures.json");
        if (File.Exists(marker)) return new { synthetic = true, message = "Already seeded; current review choices preserved." };
        await ProfessionalReviewSeed.RunAsync(core, project);
        var output = Path.Combine(project, "review-artifacts"); Directory.CreateDirectory(output);
        if (capabilitiesReview)
            await File.WriteAllTextAsync(Path.Combine(output, "CAPABILITIES-FIRST.md"), "# Unified capability review\n\nPrepared headlessly. No interactive desktop, account login or AI provider was used.\nOpen Tools to discover Skills, executable tools and account connectors together. Installed, configured, server-connected and AI-tested remain separate states.\nUse type/search filters and inspect source, permissions, requirements and the one next action.\nAll inherited activity/recovery examples remain synthetic. Native browser rendering, physical terminal input and provider logins require manual acceptance.\n");
        await File.WriteAllTextAsync(Path.Combine(output, "READ-ME-FIRST.md"), "# Synthetic intelligent workspace review\n\nNo model, provider account, paid API, test command or real fallback ran while seeding.\nInspect Skills filters, Settings > Agent recovery, Live work > Memory used, and Files.\nImages are real local assets; document text is synthetic. Office/PDF previews are bounded subsets, not full rendering.\n");
        await File.WriteAllTextAsync(Path.Combine(output, "data.csv"), "Item,Value\nA,12\nB,18\n");
        await File.WriteAllTextAsync(Path.Combine(output, "sources.md"), "# Synthetic research fixture\nSource A reports 12; Source B reports 18. Preserve the contradiction; do not average claims into a verified fact.\n");
        var repo = new DirectoryInfo(AppContext.BaseDirectory);
        while (repo is not null && !File.Exists(Path.Combine(repo.FullName, "Trex.slnx"))) repo = repo.Parent;
        if (repo is not null)
            foreach (var asset in new[] { "trex-dark-256.png", "trex-light-256.png" })
                File.Copy(Path.Combine(repo.FullName, "src", "Trex.Desktop", "Assets", asset), Path.Combine(output, asset), true);
        WritePdf(Path.Combine(output, "review.pdf"));
        WriteOffice(Path.Combine(output, "review.docx"), "word/document.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument",
            "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:r><w:t>Synthetic document preview inside T-Rex.</w:t></w:r></w:p><w:sectPr/></w:body></w:document>");
        WriteOffice(Path.Combine(output, "review.xlsx"), "xl/workbook.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument",
            "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Review\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>",
            new Dictionary<string,string> {
                ["xl/_rels/workbook.xml.rels"] = "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/></Relationships>",
                ["xl/worksheets/sheet1.xml"] = "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData><row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>Synthetic spreadsheet</t></is></c><c r=\"B1\"><v>30</v></c></row></sheetData></worksheet>" });
        WriteOffice(Path.Combine(output, "review.pptx"), "ppt/presentation.xml", "application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument",
            "<p:presentation xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><p:sldIdLst><p:sldId id=\"256\" r:id=\"rId1\"/></p:sldIdLst><p:sldSz cx=\"9144000\" cy=\"6858000\"/></p:presentation>",
            new Dictionary<string,string> {
                ["ppt/_rels/presentation.xml.rels"] = "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/slide\" Target=\"slides/slide1.xml\"/></Relationships>",
                ["ppt/slides/slide1.xml"] = "<p:sld xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><p:cSld><p:spTree><p:nvGrpSpPr><p:cNvPr id=\"1\" name=\"\"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr/><p:sp><p:nvSpPr><p:cNvPr id=\"2\" name=\"Review\"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr><p:spPr/><p:txBody><a:bodyPr/><a:lstStyle/><a:p><a:r><a:t>Synthetic slide preview inside Trex</a:t></a:r></a:p></p:txBody></p:sp></p:spTree></p:cSld><p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr></p:sld>" });
        var grant = MemoryGrant.User(core.Memory.Project(project).Id);
        core.Memory.Record(grant, new() { Kind = MemoryKind.Workflow, Status = MemoryStatus.NeedsVerification,
            Content = "Synthetic handoff: source inspection finished; implementation remains. Check current files before continuing. Arabic / English: تحقق من المصدر قبل المتابعة.",
            Source = new("document", Path.Combine(output, "READ-ME-FIRST.md"), "Synthetic review fixture; no model ran") });
        var session = new Session { Id = "trex-intelligence-coding", Project = project, Team = "software-builder", Title = "Intelligent workspace · synthetic examples",
            Request = "Inspect shared Skills, memory freshness, recovery checkpoints and real local file previews. All provider states below are simulations.",
            Status = SessionStatus.Unverified, Agents = ["Codex · synthetic", "Claude · synthetic"], Leader = "Codex · synthetic",
            Outcome = new() { Headline = "Review fixtures only", Reason = "No AI or actual provider fallback ran. Inspect generated files locally and review policy boundaries.", Verification = "Not run; seeded demonstration only." } };
        void Add(RuntimeEventKind kind, string title, string detail, string state = "Simulated") => RuntimeEvents.Append(session,
            new() { Kind = kind, Source = RuntimeEventSource.Synthetic, Title = title, Detail = detail, State = state, Agent = "T-Rex · synthetic", RunId = "intelligence-review" });
        Add(RuntimeEventKind.RequestStarted, "Synthetic review task", session.Request);
        Add(RuntimeEventKind.SkillUsed, "Shared Skill supplied · simulated", "One T-Rex installation; compatible Codex/Claude instruction paths. Supplied does not prove use. Inspect Skills > Installed for real registry status.");
        Add(RuntimeEventKind.MemoryRead, "Scoped memory retrieval · simulated", "Project grant and source hashes determine actual retrieval. Changed-source records are withheld, not silently rewritten.");
        foreach (var state in new[] { "RateLimited", "Disconnected", "UsageExhausted", "Unknown" })
        {
            var blocked = state is "Disconnected" or "Unknown";
            session.RecoveryCheckpoints.Add(new() { Objective = "Synthetic continuation example", FailedAgent = "Codex · synthetic", NextAgent = blocked ? "" : "Claude · synthetic",
                Availability = state, State = blocked ? "Blocked · simulation" : "Continued · simulation", WriteInspectionRequired = blocked,
                CompletedTasks = ["Synthetic source inspection"], RemainingTasks = ["Synthetic verification"], FileObservations = ["No actual task writes occurred"],
                NextAction = blocked ? "Inspect uncertain effects and obtain destination authorization." : "Preapproved exact destination, model, project and bounded invocation budget required." });
            Add(blocked ? RuntimeEventKind.ApprovalRequired : RuntimeEventKind.Retry, state + " recovery example · simulated", blocked ? "Blocked pending source/side-effect inspection or explicit destination approval." : "Simulated resumed task; no account state or live quota is asserted.");
        }
        Add(RuntimeEventKind.ReviewFinding, "Source freshness conflict · simulated", "Old source-backed claims are not supplied as current context. Inspect the actual benchmark reports for measured evidence.");
        Add(RuntimeEventKind.TestCompleted, "Quality gate example · simulated", "No test ran while seeding; this is a display example, not passing-test evidence.", "Not run");
        foreach (var file in Directory.GetFiles(output)) session.Artifacts.Add(new() { Kind = ArtifactKind.File, Name = Path.GetFileName(file), Path = file, Detail = "Local synthetic review artifact" });
        core.Sessions.Save(session);
        var profile = core.SettingsStore.LoadProject(project); profile.LastSessionId = session.Id; core.SettingsStore.SaveProject(profile);
        core.Settings.Recovery = new(); // Conservative default; no fixture grants authorize a real provider.
        if (capabilitiesReview) core.Settings.Notifications.Enabled = false;
        core.Settings.WorkspacePanelOpen = true;
        core.Settings.AdditionalData ??= new(); core.Settings.AdditionalData["workspace_utility"] = JsonSerializer.SerializeToElement("Files");
        core.SettingsStore.Save(core.Settings);
        await File.WriteAllTextAsync(marker, JsonSerializer.Serialize(new { synthetic = true, version = 1, session = session.Id, artifacts = output, note = "No AI, accounts, quota checks or paid services. Existing review profiles preserved." }));
        return new { synthetic = true, session = session.Id, artifacts = output, profile = home };
    }

    private static void WriteOffice(string path, string main, string contentType, string relationship, string xml, Dictionary<string,string>? extra = null)
    {
        if (File.Exists(path)) return;
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Add(string name, string value) { using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false)); writer.Write(value); }
        var overrides = main.StartsWith("xl/") ? "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>"
            : main.StartsWith("ppt/") ? "<Override PartName=\"/ppt/slides/slide1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.presentationml.slide+xml\"/>" : "";
        Add("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/" + main + "\" ContentType=\"" + contentType + "\"/>" + overrides + "</Types>");
        Add("_rels/.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"" + relationship + "\" Target=\"" + main + "\"/></Relationships>");
        Add(main, xml); foreach (var item in extra ?? []) Add(item.Key, item.Value);
    }

    private static void WritePdf(string path)
    {
        var content = "BT /F1 18 Tf 50 740 Td (Synthetic T-Rex PDF preview) Tj ET";
        var objects = new[] { "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>", "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>", "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>", "<< /Length " + content.Length + " >>\nstream\n" + content + "\nendstream" };
        var builder = new StringBuilder("%PDF-1.4\n"); var offsets = new List<int> { 0 };
        for (var i = 0; i < objects.Length; i++) { offsets.Add(builder.Length); builder.Append(i + 1).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n"); }
        var xref = builder.Length; builder.Append("xref\n0 6\n0000000000 65535 f \n");
        foreach (var offset in offsets.Skip(1)) builder.Append(offset.ToString("D10")).Append(" 00000 n \n");
        builder.Append("trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
        File.WriteAllText(path, builder.ToString(), Encoding.ASCII);
    }
}
