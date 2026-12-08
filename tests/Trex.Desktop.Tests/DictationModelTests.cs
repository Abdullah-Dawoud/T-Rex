using Trex.Desktop.Ui;
using Xunit;

namespace Trex.Desktop.Tests;

// Nothing is downloaded and nothing is bundled: T-Rex uses the best speech model already on the machine, and refuses a file that is
// truncated or foreign instead of feeding it to the engine.
public sealed class DictationModelTests
{
    private static (string Folder, string? Env, string FolderSetting) Sandbox()
    {
        var folder = Directory.CreateTempSubdirectory("trex-model-").FullName;
        var env = Environment.GetEnvironmentVariable("TREX_WHISPER_MODEL");
        var setting = DictationOptions.ModelFolder;
        Environment.SetEnvironmentVariable("TREX_WHISPER_MODEL", null);
        DictationOptions.ModelFolder = folder;
        return (folder, env, setting);
    }

    private static void Restore(string folder, string? env, string setting)
    {
        Environment.SetEnvironmentVariable("TREX_WHISPER_MODEL", env);
        DictationOptions.ModelFolder = setting;
        Directory.Delete(folder, true);
    }

    [Fact]
    public void A_developer_override_is_used_exactly_as_given()
    {
        var folder = Directory.CreateTempSubdirectory("trex-model-").FullName;
        var file = Path.Combine(folder, "custom.bin");
        File.WriteAllBytes(file, new byte[8]);
        var previous = Environment.GetEnvironmentVariable("TREX_WHISPER_MODEL");
        try
        {
            Environment.SetEnvironmentVariable("TREX_WHISPER_MODEL", file);
            Assert.Equal(file, WhisperEngine.ModelPath());
            Assert.True(WhisperEngine.ModelReady());
        }
        finally
        {
            Environment.SetEnvironmentVariable("TREX_WHISPER_MODEL", previous);
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void The_best_model_already_on_the_machine_is_the_one_used()
    {
        var (folder, env, setting) = Sandbox();
        try
        {
            var small = Path.Combine(folder, "ggml-small-q5_1.bin");
            var baseModel = Path.Combine(folder, "ggml-base.bin");
            File.WriteAllBytes(baseModel, new byte[8]);
            Assert.Equal(baseModel, WhisperEngine.ModelPath()); // the only one there
            File.WriteAllBytes(small, new byte[8]);
            Assert.Equal(small, WhisperEngine.ModelPath());     // the better one wins without a setting
        }
        finally { Restore(folder, env, setting); }
    }

    [Fact]
    public void Nothing_on_the_machine_means_no_model_and_no_download()
    {
        var (folder, env, setting) = Sandbox();
        try
        {
            Assert.False(WhisperEngine.ModelReady());
            Assert.Equal(Path.Combine(folder, "ggml-base.bin"), WhisperEngine.ModelPath());
        }
        finally { Restore(folder, env, setting); }
    }

    [Fact]
    public void A_model_file_of_the_wrong_length_is_not_ready()
    {
        var (folder, env, setting) = Sandbox();
        try
        {
            var installed = Path.Combine(folder, "ggml-base.bin");
            File.WriteAllBytes(installed, new byte[2048]); // a truncated or foreign file
            Assert.Equal(installed, WhisperEngine.ModelPath());
            Assert.False(WhisperEngine.ModelReady());
        }
        finally { Restore(folder, env, setting); }
    }
}
