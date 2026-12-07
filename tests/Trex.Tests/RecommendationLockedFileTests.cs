using Trex.Core.Teams;

namespace Trex.Tests;

/// <summary>Item 205: one unreadable file ended the scan of its whole folder.</summary>
public class RecommendationLockedFileTests
{
    [Fact]
    public void A_locked_file_does_not_hide_the_rest_of_the_folder()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("trex-reco-lock-").FullName;
        try
        {
            // Enumeration order is by name on NTFS: the locked file comes first.
            File.WriteAllText(Path.Combine(root, "a-package.json"), "{}");
            File.WriteAllText(Path.Combine(root, "package.json"), "{\"dependencies\":{\"react\":\"1\"}}");
            File.WriteAllText(Path.Combine(root, "z-model.ifc"), "");
            using (File.Open(Path.Combine(root, "package.json"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var found = ProjectRecommendations.Inspect(root);
                Assert.Contains(found, item => item.Stack == "BIM");
            }
            Assert.Contains(ProjectRecommendations.Inspect(root), item => item.Stack == "React");
        }
        finally { Directory.Delete(root, true); }
    }
}
