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
}
