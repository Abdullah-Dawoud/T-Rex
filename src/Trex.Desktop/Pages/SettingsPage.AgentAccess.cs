using Avalonia.Controls;
using Trex.Core.Agents;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Pages;

/// <summary>
/// Agent access: the access level of each native agent CLI (Codex, Claude Code, Antigravity). Standard by default. A higher level is set
/// only after a confirmation that names the exact flags; going back to Standard revokes it. Each change is recorded in the access ledger.
/// </summary>
public sealed partial class SettingsPage
{
    public static (NativeAccessLevel Value, string Label)[] AccessChoices { get; } =
        [(NativeAccessLevel.Standard, "Standard"), (NativeAccessLevel.Extended, "Extended"), (NativeAccessLevel.Full, "Full")];

    private Control AgentAccess()
    {
        var rows = Kit.Column(8,
            Kit.SectionHeader("Agent access", "How much of its own access each agent's CLI gets when T-Rex starts it. Standard uses T-Rex's permissions for each request."),
            Kit.Text("Extended and Full pass the agent's own permission flags, as if you ran it yourself with them. They apply when T-Rex lets the agent change files; planning and review stay read-only. "
                + "T-Rex's own tools (connected tools, the terminal, browser and computer control, secrets) still ask as before.", "small"));
        foreach (var agent in NativeAccess.Agents)
        {
            var options = S.AgentOptions.GetValueOrDefault(agent);
            var current = options?.NativeAccess ?? NativeAccessLevel.Standard;
            var since = options?.NativeAccessGrantedAt is { } at ? " Granted " + at.ToLocalTime().ToString("g") + "." : "";
            ComboBox? combo = null;
            combo = Kit.Combo(AccessChoices, current, async value =>
            {
                if (!await ChangeAccessAsync(agent, value) && combo is not null)
                    combo.SelectedIndex = Array.FindIndex(AccessChoices, choice => choice.Value == (S.AgentOptions.GetValueOrDefault(agent)?.NativeAccess ?? NativeAccessLevel.Standard));
            });
            Avalonia.Automation.AutomationProperties.SetName(combo, NativeAccess.AgentName(agent) + " access level");
            rows.Children.Add(Kit.SettingRow(NativeAccess.AgentName(agent), NativeAccess.Contract(agent, current).Allows + since, combo));
        }
        return rows;
    }

    /// <summary>Confirms a higher level with its exact flags, then saves and records it. Going back to Standard needs no confirmation.</summary>
    private async Task<bool> ChangeAccessAsync(string agent, NativeAccessLevel level)
    {
        var current = S.AgentOptions.GetValueOrDefault(agent)?.NativeAccess ?? NativeAccessLevel.Standard;
        if (level == current) return true;
        if (level != NativeAccessLevel.Standard)
        {
            var contract = NativeAccess.Contract(agent, level);
            if (!await Window.ConfirmAsync($"Give {NativeAccess.AgentName(agent)} {NativeAccess.LevelName(level)} access?", NativeAccess.ConsentText(contract),
                    $"Allow {NativeAccess.LevelName(level)} access", "Cancel"))
                return false;
        }
        Workspace.Core.SetNativeAccess(agent, level);
        Workspace.SaveSettings();
        return true;
    }

    /// <summary>The header text while any agent has a level above Standard, for example "Claude Code: Full access". Empty at Standard.</summary>
    public static string AccessIndicator(Trex.Core.Settings.TrexSettings settings) => string.Join(", ",
        NativeAccess.Agents.Select(agent => (agent, level: settings.AgentOptions.GetValueOrDefault(agent)?.NativeAccess ?? NativeAccessLevel.Standard))
            .Where(item => item.level != NativeAccessLevel.Standard)
            .Select(item => NativeAccess.AgentName(item.agent) + ": " + NativeAccess.LevelName(item.level) + " access"));
}
