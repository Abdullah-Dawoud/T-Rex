using System.Text.Json;
using Trex.Core.Orchestration;

namespace Trex.Tests;

/// <summary>
/// Work order item 56: every ledger save wrote the same "&lt;path&gt;.tmp" and swallowed IO errors, so two completions at once raced on that file
/// and the slower save could leave older counters on disk. Saves are now serialized and each uses its own temporary file.
/// </summary>
public sealed class AgentLedgerParallelTests
{
    [Fact]
    public async Task Many_parallel_completions_all_reach_the_saved_ledger()
    {
        var folder = Directory.CreateTempSubdirectory("trex-ledger-").FullName;
        try
        {
            var path = Path.Combine(folder, "agents.json");
            var ledger = new AgentLedger(path);
            const int agents = 8, perAgent = 25;
            await Task.WhenAll(Enumerable.Range(0, agents).SelectMany(agent => Enumerable.Range(0, perAgent).Select(_ => Task.Run(() =>
            {
                ledger.Assigned($"agent-{agent}", retry: false);
                ledger.Finished($"agent-{agent}", success: true, seconds: 1);
            }))));

            var saved = JsonSerializer.Deserialize<Dictionary<string, AgentCounters>>(File.ReadAllText(path))!;
            for (var agent = 0; agent < agents; agent++)
            {
                Assert.Equal(perAgent, saved[$"agent-{agent}"].Assigned);
                Assert.Equal(perAgent, saved[$"agent-{agent}"].Completed);
            }
            Assert.Equal([path], Directory.GetFiles(folder));
            var reloaded = new AgentLedger(path);
            Assert.Equal(perAgent, reloaded.Counters("agent-3").Completed);
        }
        finally { Directory.Delete(folder, true); }
    }
}
