using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// Retention applies a maximum count the window never showed, so a cap the user never set could remove history while the setting read
/// "Forever", and failed deletions were counted in <c>LastRetentionFailures</c> but never shown. The count the next pass would remove is
/// now known before it runs, and the cap is part of what the setting states.
/// </summary>
public sealed class SessionRetentionCountTests
{
    [Fact]
    public void The_count_the_next_retention_pass_would_remove_is_known_before_it_runs()
    {
        using var sandbox = new Sandbox("retention-count-preview");
        var store = new SessionStore(sandbox.Platform.Paths.Sessions);
        store.Save(new Session { Request = "recent", Status = SessionStatus.Complete });
        for (var index = 0; index < 3; index++)
        {
            var session = new Session { Request = "old " + index, Status = SessionStatus.Complete };
            store.Save(session);
            SessionRetentionTests.SetIndexTimes(sandbox.Platform.Paths.Sessions, session.Id, DateTimeOffset.UtcNow.AddDays(-200));
        }

        Assert.Equal(3, store.CountExpired(90, 500));
        Assert.Equal(3, store.ApplyRetention(90, 500));
        Assert.Single(store.List());
    }

    [Fact]
    public void The_maximum_count_is_visible_even_when_the_period_reads_forever()
    {
        using var sandbox = new Sandbox("retention-cap-preview");
        var store = new SessionStore(sandbox.Platform.Paths.Sessions);
        for (var index = 0; index < 6; index++) store.Save(new Session { Request = "session " + index, Status = SessionStatus.Complete });

        // "Forever" still keeps at most MaxSessions, so the count says what that cap will remove.
        Assert.Equal(0, store.CountExpired(0, 500));
        Assert.Equal(4, store.CountExpired(0, 2));
        Assert.Equal(4, store.ApplyRetention(0, 2));
        Assert.Equal(2, store.List().Count);
    }
}
