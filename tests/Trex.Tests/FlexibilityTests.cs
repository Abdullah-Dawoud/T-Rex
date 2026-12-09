using Trex.Core.Agents;
using Trex.Core.Settings;

namespace Trex.Tests;

public class FlexibilityTests
{
    [Fact]
    public void Two_projects_keep_independent_agents_models_skills_and_drafts()
    {
        using var sandbox = new Sandbox("project-state");
        var second = Path.Combine(sandbox.Root, "second project");
        Directory.CreateDirectory(second);
        var core = sandbox.Core();
        var first = core.SettingsStore.LoadProject(sandbox.Project);
        var other = core.SettingsStore.LoadProject(second);
        first.PreferredAgents = ["codex"];
        first.AgentOptions["codex"] = new AgentOptions { Model = "model-one", CustomModel = true };
        first.SkillOverrides["sample"] = true;
        first.Drafts["chat-one"] = "first draft";
        other.PreferredAgents = ["hermes"];
        other.AgentOptions["hermes"] = new AgentOptions { Model = "model-two", CustomModel = true };
        other.SkillOverrides["sample"] = false;
        other.Drafts["chat-two"] = "second draft";
        core.SettingsStore.SaveProject(first);
        core.SettingsStore.SaveProject(other);
        var restoredFirst = core.SettingsStore.LoadProject(sandbox.Project);
        var restoredOther = core.SettingsStore.LoadProject(second);
        Assert.Equal("first draft", restoredFirst.Drafts["chat-one"]);
        Assert.Equal("second draft", restoredOther.Drafts["chat-two"]);
        Assert.Single(restoredFirst.Drafts);
        Assert.Single(restoredOther.Drafts);
        Assert.True(restoredFirst.SkillOverrides["sample"]);
        Assert.False(restoredOther.SkillOverrides["sample"]);
        Assert.Equal("model-one", Assert.Single(core.BuildMembers(restoredFirst)).Model);
        Assert.Equal("model-two", Assert.Single(core.BuildMembers(restoredOther)).Model);
    }

    [Fact]
    public async Task TREX_model_adapter_uses_provider_model_and_auto_route()
    {
        using var sandbox = new Sandbox("provider-route");
        using var server = new FakeProvider();
        var core = sandbox.Core();
        core.Settings.Providers.Add(new ProviderProfile { Id = "omniroute", Name = "OmniRoute", BaseUrl = server.Url });
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        profile.PreferredAgents = ["agex-models"];
        profile.AgentOptions["agex-models"] = new AgentOptions { ProviderId = "omniroute", Model = "auto", CustomModel = true };
        var member = Assert.Single(core.BuildMembers(profile));
        Assert.Equal("auto", member.Model);
        Assert.Equal(server.Url, member.Provider!.BaseUrl);
        var adapter = Assert.IsType<ProviderAdapter>(member.Adapter);
        var detection = await core.Registry.CheckHealthAsync(adapter.Id, CancellationToken.None);
        Assert.Equal(AgentStatus.Supported, detection.Status);
        var result = await adapter.RunAsync(detection, new AgentInvocation
        {
            Prompt = "What is in this project?", WorkingDirectory = sandbox.Project, Model = member.Model, Provider = member.Provider,
        }, CancellationToken.None);
        Assert.True(result.Success, result.Reason);
        Assert.Equal("Provider answered", result.Text);
        Assert.Contains("\"model\":\"auto\"", server.LastBody);
    }

    private sealed class FakeProvider : IDisposable
    {
        private readonly LoopbackHttpServer _server;
        public string Url { get; }
        public string LastBody { get; private set; } = "";

        public FakeProvider()
        {
            _server = new LoopbackHttpServer((path, request) =>
            {
                LastBody = request;
                return path.EndsWith("/models", StringComparison.Ordinal)
                    ? """{"data":[{"id":"auto"},{"id":"provider/model"}]}"""
                    : """{"choices":[{"message":{"content":"Provider answered"}}],"usage":{"prompt_tokens":10,"completion_tokens":2}}""";
            });
            Url = $"http://127.0.0.1:{_server.Port}/v1";
        }
        public void Dispose() => _server.Dispose();
    }
}
