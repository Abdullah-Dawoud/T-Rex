using System.Diagnostics;
using Trex.Core.Agents;

namespace Trex.Tests;

// Work order item 128: enriching every model had no overall deadline, so a long list on a slow endpoint blocked for tens of seconds.
public sealed class OllamaRefreshDeadlineTests
{
    [Fact]
    public async Task A_slow_details_endpoint_still_returns_the_whole_list_within_the_bound()
    {
        var models = Enumerable.Range(1, 40).Select(index => new ModelInfo { Id = $"model-{index}:7b" }).ToList();
        async Task<ModelInfo> Slow(ModelInfo model, CancellationToken token)
        {
            if (model.Id == "model-1:7b") return model with { ContextWindow = 8192 }; // one fast answer
            await Task.Delay(TimeSpan.FromSeconds(30), token);
            return model with { ContextWindow = 4096 };
        }

        var clock = Stopwatch.StartNew();
        var result = await OllamaAdapter.EnrichAllAsync(models, Slow, TimeSpan.FromMilliseconds(500), CancellationToken.None);
        clock.Stop();

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"Refresh took {clock.Elapsed}.");
        Assert.Equal(models.Select(model => model.Id), result.Select(model => model.Id));
        Assert.Equal(8192, result[0].ContextWindow);
        Assert.All(result.Skip(1), model => Assert.Null(model.ContextWindow));
    }

    [Fact]
    public async Task The_user_cancelling_still_cancels()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => OllamaAdapter.EnrichAllAsync(
            [new ModelInfo { Id = "a" }], (model, token) => Task.FromResult(model), TimeSpan.FromSeconds(5), cancel.Token));
    }
}
