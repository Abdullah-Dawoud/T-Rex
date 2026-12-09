using System.Text;
using Trex.Core;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// An isolated T-Rex environment: its own data folder (TREX_HOME), a temporary
/// project and fake agents for every supported CLI. Nothing touches the real
/// user profile or real agents.
/// </summary>
public sealed class Sandbox : IDisposable
{
    private static readonly string[] Variables =
    [
        "TREX_HOME", "TREX_CODEX_PATH", "TREX_ANTIGRAVITY_PATH", "TREX_CLAUDE_CODE_PATH", "TREX_GEMINI_CLI_PATH", "TREX_OLLAMA_PATH", "TREX_OPENCODE_PATH", "TREX_HERMES_PATH", "FAKE_OPENCODE_MODE", "FAKE_HERMES_MODE",
        "FAKE_PLAN_DIR", "FAKE_LOG", "FAKE_CODEX_MODE", "FAKE_AGY_MODE", "FAKE_AGY_FAIL_ONCE_MARKER", "FAKE_CLAUDE_MODE", "FAKE_GEMINI_MODE", "OLLAMA_HOST", "TREX_SKIP_LOGIN_SHELL", "FAKE_PROMPT_DIR",
        "TREX_HIDE_TOOLS", "TREX_BRIDGE_PACKAGE", "TREX_BRIDGE_SHA256", "FAKE_HOLD_STDOUT",
    ];
    private readonly Dictionary<string, string?> _saved = new();

    public Sandbox(string name = "")
    {
        foreach (var variable in Variables) _saved[variable] = Environment.GetEnvironmentVariable(variable);
        Root = Path.Combine(Path.GetTempPath(), "trex-tests", (name.Length > 0 ? name + "-" : "") + Guid.NewGuid().ToString("N")[..10]);
        Home = Path.Combine(Root, "home");
        Project = Path.Combine(Root, "project with spaces é");
        Plans = Path.Combine(Root, "plans");
        LogFile = Path.Combine(Root, "fake.log");
        Directory.CreateDirectory(Home);
        Directory.CreateDirectory(Project);
        Directory.CreateDirectory(Plans);
        Environment.SetEnvironmentVariable("TREX_HOME", Home);
        Environment.SetEnvironmentVariable("FAKE_PLAN_DIR", Plans);
        Environment.SetEnvironmentVariable("FAKE_LOG", LogFile);
        Environment.SetEnvironmentVariable("TREX_SKIP_LOGIN_SHELL", "1");
        // Nothing listens here, so Ollama is always "not running" in tests.
        Environment.SetEnvironmentVariable("OLLAMA_HOST", "127.0.0.1:1");
        foreach (var id in new[] { "CODEX", "ANTIGRAVITY", "CLAUDE_CODE", "GEMINI_CLI", "OPENCODE", "HERMES" }) Environment.SetEnvironmentVariable($"TREX_{id}_PATH", FakeAgentPath);
        Environment.SetEnvironmentVariable("TREX_OLLAMA_PATH", null);
        Platform = PlatformFactory.Create(Home);
    }

    public string Root { get; }
    public string Home { get; }
    public string Project { get; }
    public string Plans { get; }
    public string LogFile { get; }
    public IPlatformService Platform { get; }

    public static string FakeAgentPath
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
            if (directory is null) throw new InvalidOperationException("Repository root not found.");
            var configuration = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}") ? "Release" : "Debug";
            var name = OperatingSystem.IsWindows() ? "Trex.FakeAgent.exe" : "Trex.FakeAgent";
            var reviewSibling = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Trex.FakeAgent", configuration, "net10.0", name));
            if (File.Exists(reviewSibling)) return reviewSibling;
            return Path.Combine(directory.FullName, "tests", "Trex.FakeAgent", "bin", configuration, "net10.0", name);
        }
    }

    /// <summary>
    /// What the fake agent does when it is run. Every test that sets a mode and then asserts the state that follows is only as strong as this
    /// fixture and <see cref="LeaderPlans"/>: if a mode stops producing the failure it names, the test keeps passing while proving nothing, so
    /// change these two with the same care as production code, and never to make a red test green.
    /// </summary>
    public void Mode(string agent, string mode) => Environment.SetEnvironmentVariable($"FAKE_{agent.ToUpperInvariant()}_MODE", mode);

    /// <summary>
    /// Leader replies in order: the first call gets plans[0], and so on. Load-bearing the same way <see cref="Mode"/> is: a test that asserts
    /// what the engine did with a plan is only as strong as the plan text this writes.
    /// </summary>
    public void LeaderPlans(params string[] plans)
    {
        for (var index = 0; index < plans.Length; index++)
            File.WriteAllText(Path.Combine(Plans, $"leader-{index + 1}.json"), plans[index], new UTF8Encoding(false));
    }

    public string[] FakeLog() => File.Exists(LogFile) ? File.ReadAllLines(LogFile) : [];

    public TrexCore Core(bool safeMode = false)
    {
        var core = new TrexCore(Platform, safeMode);
        core.Start();
        // Legacy multi-agent fixtures opt in explicitly; production profiles start without selected providers.
        if (core.Settings.EnabledAgents.Count == 0) core.Settings.EnabledAgents = ["codex", "antigravity"];
        return core;
    }

    public void Dispose()
    {
        foreach (var (variable, value) in _saved) Environment.SetEnvironmentVariable(variable, value);
        try { Directory.Delete(Root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Scripted user for the engine: fixed approval decision and answers.</summary>
public sealed class ScriptedHost(ApprovalDecision approval = ApprovalDecision.Allow, params string[] answers) : IEngineHost
{
    private readonly Queue<string> _answers = new(answers);
    public int ApprovalRequests { get; private set; }
    public List<string> ApprovalTitles { get; } = [];
    public List<ApprovalRequest> ApprovalList { get; } = [];
    public List<string> Questions { get; } = [];
    /// <summary>Optional per-request answer; null falls back to the fixed decision.</summary>
    public Func<ApprovalRequest, ApprovalDecision?>? Decide { get; init; }

    public Task<ApprovalDecision> RequestApprovalAsync(ApprovalRequest request, CancellationToken cancellationToken)
    {
        ApprovalRequests++;
        ApprovalTitles.Add(request.Title);
        ApprovalList.Add(request);
        return Task.FromResult(Decide?.Invoke(request) ?? approval);
    }

    public Task<string?> AskUserAsync(PendingQuestion question, CancellationToken cancellationToken)
    {
        Questions.Add(question.Question);
        return Task.FromResult<string?>(_answers.Count > 0 ? _answers.Dequeue() : null);
    }
}
