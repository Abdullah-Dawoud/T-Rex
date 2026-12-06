using System.Reflection;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Settings;

namespace Trex.Tests;

/// <summary>
/// Work order item 43: a restricted request (a local-first department, a recovery inspection) never carries the user's Full Access grant into
/// the engine. The engine's grant equals the restricted value T-Rex computed for the request, so a local-first request whose outside reads are
/// off does not enter the folder-approval flow. An ordinary request keeps the grant exactly as before.
/// </summary>
public sealed class RestrictedRequestGrantTests
{
    private static bool FullAccessGranted(RequestEngine engine) =>
        (bool)typeof(RequestEngine).GetProperty("FullAccessGranted", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(engine)!;

    private static RequestEngine Create(Sandbox box, string? department, bool inspectionOnly)
    {
        var core = box.Core();
        core.Settings.Permissions.ReadOutsideProject = false;
        var profile = core.SettingsStore.LoadProject(box.Project);
        if (department is not null) profile = new ProjectProfile { Path = box.Project, Department = department };
        return core.CreateRequest(box.Project, "Summarize the notes", new ScriptedHost(),
            [new(new OllamaAdapter(() => "fixture"), "fixture", null, false, PrivacyKind.Local)], profile, [], [],
            inspectionOnly: inspectionOnly, nativeWorkspaceAutonomy: () => true);
    }

    [Fact]
    public void A_local_first_request_has_no_Full_Access_and_does_not_ask_about_outside_folders()
    {
        using var box = new Sandbox("grant-local-first");
        var engine = Create(box, "local-private", inspectionOnly: false);
        Assert.False(FullAccessGranted(engine));
        Assert.Null(engine.Options.NativeWorkspaceAutonomy);
        Assert.False(engine.Options.Permissions.ReadOutsideProject);
        var outside = Path.Combine(Path.GetTempPath(), "trex-outside-" + Guid.NewGuid().ToString("N")[..8], "notes.txt");
        Assert.Equal(OutsideReadDecision.Off, OutsideReadPolicy.Decide(outside, engine.Options.Permissions, FullAccessGranted(engine), [], box.Home));
    }

    [Fact]
    public void A_recovery_inspection_has_no_Full_Access()
    {
        using var box = new Sandbox("grant-inspection");
        Assert.False(FullAccessGranted(Create(box, null, inspectionOnly: true)));
    }

    [Fact]
    public void An_ordinary_request_keeps_the_grant()
    {
        using var box = new Sandbox("grant-ordinary");
        Assert.True(FullAccessGranted(Create(box, null, inspectionOnly: false)));
    }
}
