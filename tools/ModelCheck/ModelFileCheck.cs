using System.Security.Cryptography;

namespace Trex.ModelCheck;

/// <summary>
/// The size and SHA-256 check a speech model must pass before it goes into a package. It lives here, in C#, rather than in the build
/// script so it can be unit-tested: a release that ships a truncated or wrong model is worse than a release that fails to build.
/// </summary>
public static class ModelFileCheck
{
    public enum Result { Ok, Missing, WrongSize, WrongHash }

    /// <summary>Checks the file at <paramref name="path"/>. <paramref name="detail"/> says what was wrong when the result is not Ok.</summary>
    public static Result Verify(string path, long expectedBytes, string expectedSha256, out string detail)
    {
        detail = "";
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            detail = $"there is no file at {path}";
            return Result.Missing;
        }
        var length = new FileInfo(path).Length;
        if (expectedBytes > 0 && length != expectedBytes)
        {
            detail = $"{path} is {length} bytes, the published file is {expectedBytes}";
            return Result.WrongSize;
        }
        var actual = Sha256Of(path);
        if (!actual.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            detail = $"{path} has SHA-256 {actual}, the published file has {expectedSha256.ToLowerInvariant()}";
            return Result.WrongHash;
        }
        return Result.Ok;
    }

    /// <summary>The SHA-256 of a file, lower case, in one pass.</summary>
    public static string Sha256Of(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}
