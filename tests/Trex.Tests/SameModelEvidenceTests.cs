using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>Item 202: a run lost its evidence when one call reported its model and another did not.</summary>
public class SameModelEvidenceTests
{
    [Fact]
    public void An_unreported_call_on_the_same_model_keeps_the_run_evidence()
    {
        var session = new Session();
        session.Runs.Add(new()
        {
            RunId = "run", Agent = "Coder", Provider = "Fixture", Model = "model-one",
            AdapterCalls = [new("model-one", null, 1, "Complete"), new("", null, 1, "Complete")],
        });
        RuntimeEvents.Append(session, new() { RunId = "run", Agent = "Coder", Kind = RuntimeEventKind.ToolStarted, Title = "Read a file" });

        var row = Assert.Single(UsageLedger.Contributions(session).Models);

        Assert.Equal(2, row.Invocations);
        Assert.Equal(1, row.ToolCalls);
        Assert.False(row.WorkAttributionPartial);
    }
}
