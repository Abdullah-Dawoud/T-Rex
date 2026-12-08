using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The speech model is loaded into native code, so a downloaded file must match the pinned SHA-256 before it is used; a mismatch names both hashes
/// and the file is deleted instead of loaded.
/// </summary>
public sealed class WhisperModelHashTests
{
    [Fact]
    public void A_downloaded_model_that_does_not_match_the_pinned_hash_is_refused()
    {
        var folder = Path.Combine(Path.GetTempPath(), "trex-whisper-" + Guid.NewGuid().ToString("N")[..8]);
        var previous = Trex.Desktop.Ui.DictationOptions.ModelFolder;
        try
        {
            Trex.Desktop.Ui.DictationOptions.ModelFolder = folder;
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, Trex.Desktop.Ui.WhisperEngine.ModelFile);
            File.WriteAllText(path, "not the published model");
            var problem = Trex.Desktop.Ui.WhisperEngine.ModelProblem(path);
            Assert.Contains("does not match", problem);
            Assert.Contains(Trex.Desktop.Ui.WhisperEngine.ModelSha256, problem);
            Assert.Contains(Trex.Desktop.Ui.WhisperEngine.Sha256Of(path), problem);

            // A model the user supplied themselves is their own choice and is not checked.
            Assert.Equal("", Trex.Desktop.Ui.WhisperEngine.ModelProblem(Path.Combine(folder, "own-model.bin")));
        }
        finally
        {
            Trex.Desktop.Ui.DictationOptions.ModelFolder = previous;
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
        }
    }
}
