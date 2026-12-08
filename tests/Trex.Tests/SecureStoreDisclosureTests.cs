using System.Security.Cryptography;
using Trex.Core.Platform;

namespace Trex.Tests;

/// <summary>
/// Without a system keyring T-Rex keeps secrets in a private file. The files are the account's own, and the disclosure says plainly that anything
/// running as the account, including a Full Access agent's own shell, can read them.
/// </summary>
public sealed class SecureStoreDisclosureTests
{
    /// <summary>A store whose protector refuses its own bytes, the way a profile copied from another account behaves.</summary>
    private sealed class RefusingStore(string root) : FileBackedSecureStore(root)
    {
        public bool RefuseWrites { get; set; }
        public bool RefuseReads { get; set; }
        public override string Mechanism => "Test protector";
        public override bool IsOsProtected => true;
        protected override byte[] Protect(byte[] plain) => RefuseWrites ? throw new CryptographicException("cannot protect") : plain;
        protected override byte[]? Unprotect(byte[] cipher) => RefuseReads ? throw new CryptographicException("cannot unprotect") : cipher;
    }

    [Fact]
    public void A_secret_that_cannot_be_written_or_read_is_reported_not_thrown()
    {
        using var box = new Sandbox("secure-store-refusing");
        var store = new RefusingStore(Path.Combine(box.Root, "secure"));
        Assert.True(store.Set("mcp-token", "s3cr3t"));
        store.RefuseReads = true;
        // A secret that cannot be decrypted reads as missing: the user is asked for it again instead of seeing a cryptography exception.
        Assert.Null(store.Get("mcp-token"));
        store.RefuseWrites = true;
        Assert.False(store.Set("other-token", "s3cr3t"));
    }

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
