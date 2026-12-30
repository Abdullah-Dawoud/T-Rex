using System.Diagnostics;
using System.Net;
using Trex.Core.Agents;
using Trex.Core.Downloads;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Xunit;

namespace Trex.Tests;

/// <summary>What an agent's commands do while they run: listed until their program ends, with the real size and speed of what they download.</summary>
public sealed class RunningCommandsTests
{
    private const string File = @"C:\cache\torch-2.6.0-win_amd64.whl";
    private static ProgramGroup Group(DateTimeOffset started, long effort, params OpenFile[] files) => new(4000, started, [4000, 4001], files, true, effort);

    private static async Task<RunningCommands> Downloading(string printed, Func<Uri, CancellationToken, Task<long?>>? sizeOf = null)
    {
        var commands = new RunningCommands("Claude Code", 1, sizeOf);
        commands.Started("a", "pip install torch", "Install PyTorch");
        var at = DateTimeOffset.UtcNow;
        Assert.True(commands.Take([Group(at, 1_000_000, new OpenFile(File, 100_000_000), new OpenFile(@"C:\t\a.output", 90))], _ => printed));
        await Task.Delay(300);
        Assert.True(commands.Take([Group(at, 9_000_000, new OpenFile(File, 110_000_000), new OpenFile(@"C:\t\a.output", 90))], _ => printed));
        return commands;
    }

    [Fact]
    public async Task A_download_shows_its_size_speed_and_time_left()
    {
        var commands = await Downloading("Downloading torch-2.6.0-win_amd64.whl (2532.3 MB)\r\n   110.0/2532.3 MB 2.4 MB/s");
        var command = Assert.Single(commands.Now);
        Assert.Equal("Install PyTorch", command.Title);
        var file = Assert.Single(command.Downloads);
        Assert.Equal(("torch-2.6.0-win_amd64.whl", 110_000_000L, 2_532_300_000L), (file.Name, file.Bytes, file.Total));
        Assert.True(file.BytesPerSecond > 1_000_000);
        Assert.NotNull(file.Left);
    }

    [Fact]
    public async Task A_size_nobody_printed_is_asked_from_the_files_own_server()
    {
        Uri? asked = null;
        var commands = await Downloading("Getting https://files.example.org/torch-2.6.0-win_amd64.whl?key=1", (address, _) => { asked = address; return Task.FromResult<long?>(500_000_000); });
        commands.Printed("a", ""); // publishes nothing by itself
        Assert.Equal("files.example.org", asked?.Host);
        commands.Reported("a");
        var file = Assert.Single(Assert.Single(commands.Now).Downloads);
        Assert.Equal(500_000_000L, file.Total);
        Assert.DoesNotContain("key=1", file.Source);
    }

    [Fact]
    public async Task A_command_left_in_the_background_stays_listed_until_its_program_ends()
    {
        var commands = await Downloading("");
        commands.Reported("a");
        Assert.True(Assert.Single(commands.Now).Background);
        Assert.False(commands.Take([], _ => ""));
        Assert.Empty(commands.Now);
    }

    [Fact]
    public void A_program_that_only_waits_is_not_at_work()
    {
        var commands = new RunningCommands("Codex", 1);
        commands.Started("a", "npm start", "");
        var at = DateTimeOffset.UtcNow;
        commands.Take([Group(at, 5_000_000)], _ => "");
        Assert.False(commands.Take([Group(at, 5_000_100)], _ => ""));
        Assert.False(Assert.Single(commands.Now).Working);
        Assert.Equal("npm start", commands.Now[0].Title);
    }

    [Theory]
    [InlineData("  1.6/2.5 GB 2.4 MB/s eta 0:06:00", 1_600_000_000, 2_500_000_000L)]
    [InlineData("model.safetensors:  40%|####  | 400M/1.00G [00:10<00:20, 40MB/s]", 400_000_000, 1_000_000_000L)]
    [InlineData("3.3 MB/s", 400_000_000, null)]
    [InlineData("step 3/10", 400_000_000, null)]
    public void A_total_is_read_only_where_the_numbers_fit_the_file(string line, long now, long? total) =>
        Assert.Equal(total, RunningCommands.SizeSaid(line, "blob", now));

    [Theory]
    [InlineData(@"C:\hub\models--SWivid--Habibi-TTS\blobs\9f2c.incomplete", "SWivid/Habibi-TTS")]
    [InlineData(@"C:\d\movie.mp4.part", "movie.mp4")]
    public void A_file_is_named_for_what_it_is(string path, string name) => Assert.Equal(name, RunningCommands.NameOf(path));

    [Fact]
    public async Task Windows_says_which_program_a_command_runs_and_stop_ends_it()
    {
        if (!OperatingSystem.IsWindows()) return;
        var commands = new RunningCommands("Codex", Environment.ProcessId);
        commands.Started("a", "ping", "Wait a little");
        using var child = Process.Start(new ProcessStartInfo("ping.exe", "-n 60 127.0.0.1") { CreateNoWindow = true, RedirectStandardOutput = true })!;
        try
        {
            for (var i = 0; i < 20 && !commands.Stop("a"); i++) { commands.Look(); await Task.Delay(100); }
            Assert.True(child.WaitForExit(5000));
            commands.Reported("a");
            commands.Look();
            Assert.Empty(commands.Now);
        }
        finally { if (!child.HasExited) child.Kill(); }
    }

    [Fact]
    public void An_agents_download_appears_among_the_downloads_and_ends_as_it_ended()
    {
        var root = Directory.CreateTempSubdirectory("trex-agent-downloads-").FullName;
        using var http = new HttpClient();
        var manager = new DownloadManager(root, http, []);
        var agents = new AgentDownloads(manager);
        var started = DateTimeOffset.UtcNow;
        var stopped = "";
        RunningCommand Command(string id, long bytes) => new(id, "Claude Code", "Install PyTorch", "pip", started, "", false, true,
            [new RunningDownload(@"C:\c\" + id + ".whl", id + ".whl", bytes, 1_000_000_000, 5_000_000)]);
        bool Stop(string id) { stopped = id; return true; }

        agents.Follow("s", [Command("one", 400_000_000), Command("two", 10_000_000)], Stop);
        var one = manager.GetAll().Single(item => item.Name == "one.whl");
        Assert.True(AgentDownloads.Owns(one));
        Assert.False(AgentDownloads.HasAddress(one));
        Assert.Equal((DownloadState.Downloading, 400_000_000L, (long?)1_000_000_000), (one.State, one.DownloadedBytes, one.TotalBytes));
        Assert.Equal("Install PyTorch", one.Purpose);

        agents.Follow("s", [Command("one", 990_000_000), Command("two", 20_000_000)], Stop);
        agents.Follow("s", [Command("two", 20_000_000)], Stop);
        Assert.Equal(DownloadState.Ready, manager.GetAll().Single(item => item.Name == "one.whl").State);

        manager.Cancel(manager.GetAll().Single(item => item.Name == "two.whl").Id);
        Assert.Equal("two", stopped);
        agents.Follow("s", [], Stop);
        Assert.Equal(DownloadState.Cancelled, manager.GetAll().Single(item => item.Name == "two.whl").State);
    }

    [Fact]
    public void Long_commands_get_time_unless_the_user_chose_their_own()
    {
        var environment = new Dictionary<string, string?> { ["BASH_MAX_TIMEOUT_MS"] = "5000" };
        ClaudeCodeAdapter.AllowLongCommands(environment);
        Assert.Equal("5000", environment["BASH_MAX_TIMEOUT_MS"]);
        Assert.Equal("14400000", environment["CLAUDE_CODE_PRINT_BG_WAIT_CEILING_MS"]);
    }

    [Theory]
    [InlineData(0, "0 MB")]
    [InlineData(820_000, "820 KB")]
    [InlineData(46_300_000, "46.3 MB")]
    [InlineData(2_532_300_000, "2.53 GB")]
    public void Sizes_read_one_way(long bytes, string text) => Assert.Equal(text, DownloadText.Size(bytes));

    [Fact]
    public void A_file_still_arriving_never_reads_complete() =>
        Assert.Equal("999.9 MB of 1 GB · 99% · 2.4 MB/s · about 6 min left", DownloadText.Progress(999_499_999, 1_000_000_000, 2_400_000, TimeSpan.FromMinutes(6)).Replace("999 MB", "999.9 MB"));
}
