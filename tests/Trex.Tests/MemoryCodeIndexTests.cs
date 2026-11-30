using Trex.Core.Memory;

namespace Trex.Tests;

public sealed class MemoryCodeIndexTests
{
    [Theory]
    [InlineData(".git/info/exclude", "Private.cs")]
    [InlineData(".gitignore", "[Pp]rivate.cs")]
    public async Task Current_git_ignore_policy_blocks_cached_symbols_before_reindex(string policy, string pattern)
    {
        using var box = new Sandbox();
        var start = new System.Diagnostics.ProcessStartInfo("git") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "-C", box.Project, "init", "--quiet" }) start.ArgumentList.Add(arg);
        using (var git = System.Diagnostics.Process.Start(start)!) { await git.WaitForExitAsync(); Assert.Equal(0, git.ExitCode); }
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db")); var grant = MemoryGrant.User(store.Project(box.Project).Id);
        File.WriteAllText(Path.Combine(box.Project, "Private.cs"), "class Private {} ");
        var index = new MemoryCodeIndex(store); await index.IndexAsync(grant, box.Project);
        Assert.NotEmpty((await index.SearchAsync(grant, box.Project, "Private")));
        File.WriteAllText(Path.Combine(box.Project, policy), pattern);
        Assert.Empty((await index.SearchAsync(grant, box.Project, "Private")));
    }
    [Fact]
    public async Task Indexes_exact_symbols_and_syntax_relationships_with_ranges()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        File.WriteAllText(Path.Combine(box.Project, "Example.cs"), "using System;\nnamespace Demo;\nclass Example : IDisposable { public void Dispose() { Console.WriteLine(1); } }");
        var index = new MemoryCodeIndex(store);
        Assert.Equal(1, (await index.IndexAsync(grant, box.Project)).Changed);
        var hit = Assert.Single((await index.SearchAsync(grant, box.Project, "Demo.Example.Dispose")));
        Assert.Equal("method", hit.Kind);
        Assert.Equal(3, hit.Line);
        Assert.Contains(hit.Relationships, x => x.Contains("syntax-invokes:Console.WriteLine", StringComparison.Ordinal));
        Assert.Equal(64, hit.FileHash.Length);
    }

    [Fact]
    public async Task Hash_changes_override_timestamps_and_unchanged_files_are_reused()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        var path = Path.Combine(box.Project, "Code.cs");
        File.WriteAllText(path, "class Before {}");
        var stamp = File.GetLastWriteTimeUtc(path);
        var index = new MemoryCodeIndex(store);
        await index.IndexAsync(grant, box.Project);
        Assert.Equal(1, (await index.IndexAsync(grant, box.Project)).Unchanged);
        File.WriteAllText(path, "class AfterX {}");
        File.SetLastWriteTimeUtc(path, stamp);
        Assert.Empty((await index.SearchAsync(grant, box.Project, "Before")));
        Assert.Equal(1, (await index.IndexAsync(grant, box.Project)).Changed);
        Assert.Single((await index.SearchAsync(grant, box.Project, "AfterX")));
    }

    [Fact]
    public async Task Deleted_and_newly_ignored_files_are_removed()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        File.WriteAllText(Path.Combine(box.Project, "Keep.cs"), "class Keep {}");
        File.WriteAllText(Path.Combine(box.Project, "Gone.cs"), "class Gone {}");
        var index = new MemoryCodeIndex(store);
        await index.IndexAsync(grant, box.Project);
        File.Delete(Path.Combine(box.Project, "Gone.cs"));
        File.WriteAllText(Path.Combine(box.Project, ".gitignore"), "Keep.cs\n");
        Assert.Empty((await index.SearchAsync(grant, box.Project, "Keep")));
        Assert.Equal(2, (await index.IndexAsync(grant, box.Project)).Removed);
    }

    [Fact]
    public async Task Permission_and_registered_root_precede_file_access()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        var index = new MemoryCodeIndex(store);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => index.IndexAsync(grant with { ReadCode = false }, box.Project));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => index.SearchAsync(grant with { ReadCode = false }, box.Project, "x"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => index.IndexAsync(grant, box.Home));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => index.IndexAsync(grant with { WriteProject = false }, box.Project));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => index.SearchAsync(grant with { ProjectId = "forged" }, box.Project, "x"));
    }

    [Fact]
    public async Task Project_isolation_applies_before_symbol_matching()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var a = MemoryGrant.User(store.Project(box.Project).Id);
        var b = MemoryGrant.User(store.Project(box.Home).Id);
        File.WriteAllText(Path.Combine(box.Project, "Alpha.cs"), "class PrivateAlpha {}");
        File.WriteAllText(Path.Combine(box.Home, "Beta.cs"), "class PrivateBeta {}");
        var index = new MemoryCodeIndex(store);
        await index.IndexAsync(a, box.Project);
        await index.IndexAsync(b, box.Home);
        Assert.Empty((await index.SearchAsync(a, box.Project, "PrivateBeta")));
        Assert.Single((await index.SearchAsync(b, box.Home, "PrivateBeta")));
    }

    [Fact]
    public async Task Skips_generated_binary_oversized_and_configured_ignores()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        Directory.CreateDirectory(Path.Combine(box.Project, "obj"));
        File.WriteAllText(Path.Combine(box.Project, "obj", "Build.cs"), "class Build {}");
        File.WriteAllText(Path.Combine(box.Project, "Auto.g.cs"), "class Auto {}");
        File.WriteAllText(Path.Combine(box.Project, "Skip.cs"), "class Skip {}");
        File.WriteAllText(Path.Combine(box.Project, "Binary.cs"), "\0class Binary {}");
        File.WriteAllText(Path.Combine(box.Project, "Huge.cs"), new string('x', 2 * 1024 * 1024 + 1));
        var index = new MemoryCodeIndex(store);
        await index.IndexAsync(grant, box.Project, ["Skip.cs"]);
        Assert.Empty((await index.SearchAsync(grant, box.Project, "")));
    }

    [Fact]
    public async Task Nested_gitignore_and_oversized_ignore_policy_fail_closed()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        var nested = Path.Combine(box.Project, "nested");
        Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Combine(nested, "Private.cs"), "class Private {}");
        File.WriteAllText(Path.Combine(nested, ".gitignore"), "Private.cs\n!Private.cs");
        var index = new MemoryCodeIndex(store);
        await index.IndexAsync(grant, box.Project);
        Assert.Empty((await index.SearchAsync(grant, box.Project, "Private")));
        File.WriteAllText(Path.Combine(box.Project, "Visible.cs"), "class Visible {}");
        File.WriteAllText(Path.Combine(box.Project, ".gitignore"), new string('#', 65 * 1024));
        await index.IndexAsync(grant, box.Project);
        Assert.Empty((await index.SearchAsync(grant, box.Project, "Visible")));
    }

    [Fact]
    public async Task Cancellation_preserves_committed_files_for_resume()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        File.WriteAllText(Path.Combine(box.Project, "One.cs"), "class One {}");
        File.WriteAllText(Path.Combine(box.Project, "Two.cs"), "class Two {}");
        var index = new MemoryCodeIndex(store);
        using var cancel = new CancellationTokenSource();
        var progress = new CancelAfterFirst(cancel);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => index.IndexAsync(grant, box.Project, progress: progress, token: cancel.Token));
        var resumed = await index.IndexAsync(grant, box.Project);
        Assert.Equal(1, resumed.Unchanged);
        Assert.Equal(1, resumed.Changed);
    }

    private sealed class CancelAfterFirst(CancellationTokenSource source) : IProgress<CodeIndexProgress>
    {
        public void Report(CodeIndexProgress value) { if (value.Changed == 1) source.Cancel(); }
    }
}
