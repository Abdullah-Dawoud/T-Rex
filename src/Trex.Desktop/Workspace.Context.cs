using Trex.Core.Agents;
using Trex.Core.Sessions;
using Trex.Desktop.Ui;

namespace Trex.Desktop;

public sealed partial class Workspace
{
    private readonly Dictionary<string, long> _skillSizes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Characters of text a skill folder carries (instruction files only, capped), cached per folder.</summary>
    private long SkillChars(Trex.Core.Skills.InstalledSkill skill)
    {
        var key = skill.Folder + "|" + skill.Manifest.Version;
        if (_skillSizes.TryGetValue(key, out var cached)) return cached;
        long chars = skill.Manifest.Description.Length + skill.Manifest.Name.Length + 120;
        try
        {
            if (skill.Folder.Length > 0 && Directory.Exists(skill.Folder))
                foreach (var file in Directory.EnumerateFiles(skill.Folder, "*.md", SearchOption.TopDirectoryOnly).Take(8))
                    chars += Math.Min(new FileInfo(file).Length, 40_000);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return _skillSizes[key] = chars;
    }

    /// <summary>
    /// The Context Window Inspector for the conversation on screen. Everything comes from this conversation's own turns,
    /// its Team, project and active skills, so another session or Team never changes these numbers.
    /// </summary>
    public ContextBreakdown BuildContext(string draft = "")
    {
        var members = Members();
        var window = (long)members.Select(member => member.ContextWindow ?? 0).DefaultIfEmpty(0).Max();
        var turns = Session is { } current ? Thread.Where(turn => turn.Id != current.Id).Append(current).ToList() : Thread.ToList();
        long messageChars = ConversationContext(turns).Length + draft.Length;
        if (Session is { } live)
            lock (live) messageChars += live.Messages.Sum(message => (long)message.Text.Length) + live.Tasks.Sum(task => (long)task.Result.Length);

        var team = Trex.Core.Teams.DepartmentCustomization.Resolve(Settings, Project);
        long systemPrompt = 3200 + (team is null ? 0 : Trex.Core.Teams.JobTeamCatalog.Brief(team).Length) + (Project?.Instructions.Length ?? 0);

        var systemTools = members.SelectMany(member => member.Adapter.Capabilities.Select(capability => member.Name + ": " + capability)).Distinct().ToList();
        var enabled = Settings.EnabledAgents.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var deferredSystem = Core.Registry.Adapters.Where(adapter => !members.Any(member => member.Id == adapter.Id) && enabled.Contains(adapter.Id))
            .SelectMany(adapter => adapter.Capabilities.Select(capability => adapter.Name + ": " + capability)).Distinct().ToList();

        var installed = Core.Skills.Installed();
        var active = EffectiveSkills().Select(skill => skill.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var activeSkills = installed.Where(skill => active.Contains(skill.Id)).ToList();
        var mcpTools = Core.ToolServers().Where(server => server.Enabled).Select(server => server.Name)
            .Concat(activeSkills.Where(skill => skill.Manifest.Kind == Trex.Core.Skills.SkillKind.Mcp).Select(skill => skill.Manifest.Name)).Distinct().ToList();
        var deferredMcp = installed.Where(skill => skill.Manifest.Kind == Trex.Core.Skills.SkillKind.Mcp && skill.Enabled && !active.Contains(skill.Id))
            .Select(skill => skill.Manifest.Name).Where(name => !mcpTools.Contains(name)).Distinct().ToList();

        var memory = new List<(string Path, long Chars)>();
        if (Project is { } project)
        {
            foreach (var name in new[] { "AGENTS.md", "CLAUDE.md", "GEMINI.md" })
            {
                try
                {
                    var path = Path.Combine(project.Path, name);
                    if (File.Exists(path)) memory.Add((name, Math.Min(new FileInfo(path).Length, 60_000)));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            if (project.Instructions.Length > 0) memory.Add(("Project instructions", project.Instructions.Length));
        }

        return ContextBreakdown.Build(new ContextInputs
        {
            Window = window > 0 ? window : ContextBreakdown.DefaultWindow,
            MessageChars = messageChars,
            SystemPromptChars = systemPrompt,
            SystemTools = systemTools, DeferredSystemTools = deferredSystem,
            McpTools = mcpTools, DeferredMcpTools = deferredMcp,
            Skills = activeSkills.Where(skill => skill.Manifest.Kind == Trex.Core.Skills.SkillKind.Instructions)
                .Select(skill => (skill.Manifest.Name, SkillChars(skill))).ToList(),
            McpInstructionChars = activeSkills.Where(skill => skill.Manifest.Kind == Trex.Core.Skills.SkillKind.Mcp).Sum(skill => (long)skill.Manifest.Description.Length),
            MemoryFiles = memory,
        });
    }

    /// <summary>
    /// Automatic compaction: when the conversation reaches the autocompact buffer, the next request carries a summary
    /// instead of the older turns. Returns true when it compacted.
    /// </summary>
    internal bool AutoCompactIfNeeded()
    {
        if (IsRunning || Session is null || !BuildContext().NearLimit) return false;
        var done = CompactContext();
        if (done) Ui?.Toast("Context compacted", "This conversation reached its context limit. Older turns were summarized; files and history are unchanged.", ToastKind.Info);
        return done;
    }
}
