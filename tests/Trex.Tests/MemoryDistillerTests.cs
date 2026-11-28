using Trex.Core.Memory;
using Trex.Core.Sessions;

namespace Trex.Tests;

public sealed class MemoryDistillerTests
{
    private static Session Run(string request, params string[] outputs)
    {
        var session = new Session { Request = request, Status = SessionStatus.Complete };
        foreach (var output in outputs) session.Artifacts.Add(new() { Path = "C:/work/" + output, Kind = ArtifactKind.File, Operation = "created" });
        return session;
    }

    [Fact]
    public void A_request_becomes_two_or_three_plain_facts_in_the_persons_own_words()
    {
        var facts = MemoryDistiller.Facts(Run("اعمل Make a 9:16 TikTok video ad, 4 seconds, in Egyptian Arabic for the company Emaar Middle Delta (إعمار وسط الدلتا).", "boy_kick_ball.mp4"));
        Assert.Equal(3, facts.Count);
        Assert.Contains(facts, fact => fact.Text == "Company: Emaar Middle Delta (إعمار وسط الدلتا)");
        var format = Assert.Single(facts, fact => fact.Text.StartsWith("Target format: "));
        Assert.Equal("Target format: 9:16 TikTok video ad, 4 seconds, Egyptian Arabic", format.Text);
        Assert.Contains(facts, fact => fact.Text == "Latest result: boy_kick_ball.mp4");
    }

    [Fact]
    public void An_Arabic_company_name_is_found_and_a_casual_request_makes_no_memory()
    {
        Assert.Contains(MemoryDistiller.Facts(Run("اعمل إعلان لشركة إعمار وسط الدلتا في القاهرة")), fact => fact.Text == "Company: إعمار وسط الدلتا");
        Assert.Empty(MemoryDistiller.Facts(Run("make a video")));
    }

    [Fact]
    public void Capture_saves_once_replaces_the_latest_result_and_never_stores_run_logs()
    {
        using var box = new Sandbox("memory-distill");
        var core = box.Core();
        var request = "Make a 9:16 TikTok ad for the company Emaar Middle Delta.";
        Assert.Equal(3, MemoryDistiller.Capture(core.Memory, box.Project, Run(request, "ad-v1.mp4")));
        Assert.Equal(0, MemoryDistiller.Capture(core.Memory, box.Project, Run(request, "ad-v1.mp4")));   // same run again: nothing new
        Assert.Equal(1, MemoryDistiller.Capture(core.Memory, box.Project, Run(request, "ad-v2.mp4")));   // a new result
        var grant = MemoryGrant.User(core.Memory.Project(box.Project).Id);
        var facts = core.Memory.Search(grant with { ReadGlobal = false }, "", 100).Select(hit => hit.Record.Content).ToList();
        Assert.Contains("Latest result: ad-v2.mp4", facts);
        Assert.DoesNotContain("Latest result: ad-v1.mp4", facts);
        Assert.Contains("Company: Emaar Middle Delta", facts);
        Assert.Equal(3, facts.Count);
    }

    [Fact]
    public void A_fact_can_be_pinned_edited_and_deleted_through_the_store_the_page_uses()
    {
        using var box = new Sandbox("memory-facts-edit");
        var core = box.Core();
        var grant = MemoryGrant.User(core.Memory.Project(box.Project).Id) with { ReadGlobal = false };
        var added = core.Memory.Record(grant, new MemoryRecord { Kind = MemoryKind.Terminology, Content = "Company: Emaar", Scope = MemoryScope.Project, Source = new("user", "statement", "Explicit user statement") });
        var pinned = core.Memory.Supersede(grant, added.Id, added with { Tags = ["pinned"] });
        var edited = core.Memory.Supersede(grant, pinned.Id, pinned with { Content = "Company: Emaar Middle Delta" });
        var shown = core.Memory.Search(grant, "", 100).Select(hit => hit.Record).ToList();
        var only = Assert.Single(shown);
        Assert.Equal("Company: Emaar Middle Delta", only.Content);
        Assert.Contains("pinned", only.Tags);
        core.Memory.Delete(grant, edited.Id);
        Assert.Empty(core.Memory.Search(grant, "", 100));
    }
}
