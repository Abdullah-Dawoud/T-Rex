using Trex.ModelCheck;

namespace Trex.Tests;

// The release build must never ship a truncated or wrong speech model, so the check it runs is tested here instead of inside the script.
public sealed class ModelCheckTests
{
    private static string Write(byte[] bytes)
    {
        var folder = Directory.CreateTempSubdirectory("trex-modelcheck-").FullName;
        var path = Path.Combine(folder, "model.bin");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static void Remove(string path)
    {
        try { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void The_published_file_is_accepted()
    {
        var path = Write([1, 2, 3, 4]);
        try
        {
            Assert.Equal(ModelFileCheck.Result.Ok, ModelFileCheck.Verify(path, 4, ModelFileCheck.Sha256Of(path), out var detail));
            Assert.Equal("", detail);
        }
        finally { Remove(path); }
    }

    [Fact]
    public void A_truncated_file_is_refused()
    {
        var path = Write([1, 2, 3]);
        try
        {
            // The published size is what a half-finished download fails first.
            Assert.Equal(ModelFileCheck.Result.WrongSize, ModelFileCheck.Verify(path, 4, ModelFileCheck.Sha256Of(path), out var detail));
            Assert.Contains("3 bytes", detail);
            Assert.Contains("4", detail);
        }
        finally { Remove(path); }
    }

    [Fact]
    public void A_file_of_the_right_size_with_the_wrong_contents_is_refused()
    {
        var published = Write([1, 2, 3, 4]);
        var impostor = Write([9, 9, 9, 9]);
        try
        {
            Assert.Equal(ModelFileCheck.Result.WrongHash, ModelFileCheck.Verify(impostor, 4, ModelFileCheck.Sha256Of(published), out var detail));
            Assert.Contains("SHA-256", detail);
        }
        finally { Remove(published); Remove(impostor); }
    }

    [Fact]
    public void A_missing_file_is_refused()
    {
        var folder = Directory.CreateTempSubdirectory("trex-modelcheck-").FullName;
        var path = Path.Combine(folder, "absent.bin");
        try
        {
            Assert.Equal(ModelFileCheck.Result.Missing, ModelFileCheck.Verify(path, 4, new string('0', 64), out var detail));
            Assert.Contains("no file", detail);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
