using System.Text.Json.Nodes;
using Trex.Core.Spino;

namespace Trex.Tests;

/// <summary>Spino's folders live in the same projects.json Spino's tools read, and keep what the tools wrote there.</summary>
public sealed class SpinoProjectsTests
{
    [Fact]
    public void A_folder_shares_projects_json_with_the_tools_and_keeps_their_notes()
    {
        var folder = Path.Combine(Path.GetTempPath(), "spino-projects-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "projects.json"), """{"job hunt":{"name":"Job hunt","folders":[],"notes":"Prefers remote","created":"2026-01-01"}}""");
            var projects = new SpinoProjects(folder);
            var cv = Path.Combine(folder, "cv.pdf");
            File.WriteAllText(cv, "x");
            projects.AddReference("job HUNT", cv);
            projects.Create("Applications");
            projects.Move("20260101-000000-abcd", "Applications");
            projects.Move("20260101-000000-abcd", "Job hunt");   // a chat is in one folder at a time
            var job = projects.Get("Job hunt")!;
            Assert.Equal([cv], job.References);
            Assert.Equal("Prefers remote", job.Notes);
            Assert.Equal(["20260101-000000-abcd"], job.Chats);
            Assert.Empty(projects.Get("Applications")!.Chats);
            var saved = JsonNode.Parse(File.ReadAllText(projects.FilePath))!["job hunt"]!;
            Assert.Equal("2026-01-01", saved["created"]!.GetValue<string>());
            Assert.Contains("Prefers remote", SpinoProjects.Note(job));
            Assert.Throws<FileNotFoundException>(() => projects.AddReference("Job hunt", Path.Combine(folder, "missing.pdf")));
            Assert.Throws<ArgumentException>(() => projects.Move("../escape", "Job hunt"));
        }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
    }

    [Fact]
    public void Renaming_a_folder_keeps_its_chats_references_and_notes()
    {
        var folder = Path.Combine(Path.GetTempPath(), "spino-projects-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "projects.json"), """{"job hunt":{"name":"Job hunt","folders":[],"notes":"Prefers remote","created":"2026-01-01"}}""");
            var projects = new SpinoProjects(folder);
            var cv = Path.Combine(folder, "cv.pdf");
            File.WriteAllText(cv, "x");
            projects.AddReference("Job hunt", cv);
            projects.Move("20260101-000000-abcd", "Job hunt");
            projects.Create("Applications");

            projects.Rename("job HUNT", "  شغل 2026 ");
            var renamed = projects.Get("شغل 2026")!;
            Assert.Equal("شغل 2026", renamed.Name);
            Assert.Equal([cv], renamed.References);
            Assert.Equal(["20260101-000000-abcd"], renamed.Chats);
            Assert.Equal("Prefers remote", renamed.Notes);
            Assert.Null(projects.Get("Job hunt"));
            // Spino's tools look a project up by its key first, so an old key never answers for another folder's name.
            var saved = JsonNode.Parse(File.ReadAllText(projects.FilePath))!.AsObject();
            Assert.False(saved.ContainsKey("job hunt"));
            Assert.Equal("2026-01-01", saved["شغل 2026"]!["created"]!.GetValue<string>());

            projects.Rename("Applications", "APPLICATIONS");   // only the letters' case
            Assert.Equal("APPLICATIONS", projects.Get("applications")!.Name);
            Assert.Throws<ArgumentException>(() => projects.Rename("APPLICATIONS", "شغل 2026"));
            Assert.Throws<ArgumentException>(() => projects.Rename("APPLICATIONS", " "));
            Assert.Throws<ArgumentException>(() => projects.Rename("missing", "New"));
            Assert.Equal(2, projects.List().Count);
        }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
    }
}
