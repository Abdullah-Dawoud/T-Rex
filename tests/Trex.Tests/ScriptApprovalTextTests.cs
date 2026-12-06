using System.Security.Cryptography;
using System.Text;
using Trex.Core.Orchestration;

namespace Trex.Tests;

/// <summary>
/// Work order item 26: the run_script approval described its arguments through Redactor.Redact, which replaced assignment-shaped text
/// such as KEY=value before the user saw it. The arguments are now shown in full with only recognised secret tokens masked, the exact
/// command line is the payload, and the approval names the SHA-256 of exactly the arguments that run.
/// </summary>
public sealed class ScriptApprovalTextTests
{
    [Fact]
    public void Assignment_shaped_arguments_are_shown_and_the_hash_covers_them()
    {
        string[] literal = ["MODE=release", "--out", "build/a b"];
        var request = RequestEngine.ScriptApproval("pwsh", "C:/project/tools/build.ps1", "ABC123", "C:/project",
            literal, ["-File", "C:/project/tools/build.ps1", .. literal], "Fixture agent", "fixture", "task-1");

        Assert.Contains("\"MODE=release\"", request.Detail);
        Assert.Contains("\"build/a b\"", request.Detail);
        Assert.DoesNotContain("REDACTED", request.Detail);
        var sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("""["MODE=release","--out","build/a b"]""")));
        Assert.Contains("Arguments SHA-256: " + sha, request.Detail);
        Assert.Equal("""["pwsh","-File","C:/project/tools/build.ps1","MODE=release","--out","build/a b"]""", request.Payload);
        Assert.Equal(ApprovalRisk.Sensitive, request.Risk);
    }

    [Fact]
    public void A_recognised_secret_token_is_masked_with_a_visible_marker()
    {
        var token = "ghp_" + new string('a', 36);
        var request = RequestEngine.ScriptApproval("pwsh", "C:/project/run.ps1", "ABC123", "C:/project",
            ["TOKEN=" + token], ["-File", "C:/project/run.ps1", "TOKEN=" + token], "Fixture agent", "fixture", "task-1");
        Assert.DoesNotContain(token, request.Detail);
        Assert.DoesNotContain(token, request.Payload);
        Assert.Contains("TOKEN=[secret ghp_…", request.Detail);
        Assert.Contains("1 secret value(s) masked", request.Detail);
    }
}
