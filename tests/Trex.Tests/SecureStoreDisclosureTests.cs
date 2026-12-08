using Trex.Core.Platform;

namespace Trex.Tests;

/// <summary>
/// Without a system keyring T-Rex keeps secrets in a private file. The files are the account's own, and the disclosure says plainly that anything
/// running as the account, including a Full Access agent's own shell, can read them.
/// </summary>
public sealed class SecureStoreDisclosureTests
{
    [Fact]
    public void The_plain_store_keeps_its_folder_and_files_private_to_the_account()
    {
        using var box = new Sandbox("secure-store");
        var root = Path.Combine(box.Root, "secure");
        var store = new PlainFileSecureStore(root);
        Assert.True(store.Set("mcp-token", "s3cr3t"));
        Assert.Equal("s3cr3t", store.Get("mcp-token"));
        if (OperatingSystem.IsWindows()) return;
        // Only the account itself may read or change them: no group and no other bits at all.
        const UnixFileMode shared = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
        Assert.Equal(UnixFileMode.None, File.GetUnixFileMode(root) & shared);
        Assert.True(File.GetUnixFileMode(root).HasFlag(UnixFileMode.UserRead));
        foreach (var file in Directory.GetFiles(root))
        {
            Assert.Equal(UnixFileMode.None, File.GetUnixFileMode(file) & shared);
            Assert.True(File.GetUnixFileMode(file).HasFlag(UnixFileMode.UserRead));
        }
    }

    [Fact]
    public void The_disclosure_says_who_can_read_the_file()
    {
        Assert.Contains("not encrypted", PlainFileSecureStore.Disclosure);
        Assert.Contains("any program running as you", PlainFileSecureStore.Disclosure);
        Assert.Contains("Full Access", PlainFileSecureStore.Disclosure);
    }

    [Fact]
    public void Startup_says_so_while_the_plain_store_is_in_use()
    {
        using var box = new Sandbox("secure-store-notice");
        var core = box.Core();
        try
        {
            if (core.Platform.SecureStore.IsOsProtected) return; // a keyring is present, so there is nothing to disclose
            Assert.Contains(PlainFileSecureStore.Disclosure, core.StartupNotices);
        }
        finally { core.Stop(); }
    }
}
