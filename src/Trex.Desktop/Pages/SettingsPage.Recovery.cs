using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Settings;
using Trex.Desktop.Ui;
using Avalonia.Controls;

namespace Trex.Desktop.Pages;

public sealed partial class SettingsPage
{
    private Control RecoverySection()
    {
        var reviews = new NumericUpDown { Minimum = 0, Maximum = 5, Value = Math.Clamp(S.ProgressReviewRounds, 0, 5), Width = 120, FormatString = "0" };
        reviews.ValueChanged += (_, _) => { S.ProgressReviewRounds = (int)(reviews.Value ?? 1); Save(); };
        var calls = new NumericUpDown { Minimum = 1, Maximum = 100, Value = Math.Clamp(S.MaximumAgentInvocations, 1, 100), Width = 120, FormatString = "0" };
        calls.ValueChanged += (_, _) => { S.MaximumAgentInvocations = (int)(calls.Value ?? 48); Save(); };
        var workspaceIo = new NumericUpDown { Minimum = 1, Maximum = 32768, Value = Math.Clamp(S.WorkspaceIoLimitMiB, 1, 32768),
            Width = 120, FormatString = "0" };
        Avalonia.Automation.AutomationProperties.SetName(workspaceIo, "Workspace I/O limit in MiB");
        workspaceIo.ValueChanged += (_, _) => { S.WorkspaceIoLimitMiB = (int)(workspaceIo.Value ?? 2048); Save(); };
        var limits = S.TimeLimits;
        var stall = new NumericUpDown { Minimum = 0, Maximum = 720, Value = Math.Clamp(limits.StallMinutes, 0, 720), Width = 120, FormatString = "0" };
        Avalonia.Automation.AutomationProperties.SetName(stall, "Stop a call that has gone quiet after this many minutes");
        stall.ValueChanged += (_, _) => { limits.StallMinutes = (int)(stall.Value ?? 10); Save(); };
        var content = Kit.Column(12,
            Kit.SectionHeader("Time limits", "A limit is a length of time. Leave one Unlimited and the call runs until it finishes on its own."),
            LimitRow("Planning timeout", ExecutionLimitSettings.Limit(limits.PlanningSeconds, S.MaximumPlanningMinutes, 5), value => limits.PlanningSeconds = value),
            LimitRow("Execution timeout", ExecutionLimitSettings.Limit(limits.ExecutionSeconds,
                S.MaximumExecutionMinutes != 30 ? S.MaximumExecutionMinutes : S.AgentTimeoutMinutes != 15 ? S.AgentTimeoutMinutes : 0), value => limits.ExecutionSeconds = value),
            LimitRow("Tool execution timeout", ExecutionLimitSettings.Limit(limits.ToolSeconds), value => limits.ToolSeconds = value),
            Kit.SettingRow("Largest file T-Rex may copy", "In MB. Bigger files are skipped rather than copied for the AI.", workspaceIo),
            LimitRow("Review timeout", ExecutionLimitSettings.Limit(limits.ReviewSeconds, S.MaximumReviewMinutes, 2), value => limits.ReviewSeconds = value),
            // The row said a number and left the person to wonder where it came from, on a screen where every other limit says
            // Unlimited. The default stays, because a hung call that never stops is worse, and the row now says so.
            Kit.SettingRow("Stop a silent call after (minutes)", "10 unless you change it. A call that reports nothing for that long, such as a hung render or a command waiting for input, is stopped and resumed from the saved files, so it is not left running forever. 0 never stops one.", stall),
            Kit.SettingRow("Inactivity monitoring", "Report a quiet provider while leaving the request running.", Toggle(limits.MonitorInactivity, value => { limits.MonitorInactivity = value; Save(); })),
            Kit.SettingRow("Automatic recovery", "Retry failures it can retry, and switch agents only where you have allowed it.", Toggle(limits.AutomaticRecovery, value => { limits.AutomaticRecovery = value; Save(); })),
            Kit.SectionHeader("Agent recovery", "Preserve checkpoints and continue within your approved destinations and permissions."),
            Kit.SettingRow("Progress review rounds", "Maximum follow-up reviews after planning. Required sensitive-work checks still run.", reviews),
            Kit.SettingRow("Independent review before you accept", "When on, a member on a provider that did none of the work reads the result and reports what the evidence does not support, what falls outside the request, and what could not be checked. Off is the review round as it has always been.",
                Toggle(S.IndependentReview, value => { S.IndependentReview = value; Save(); })),
            Kit.SettingRow("Agent calls per request", "How many times the AI may be asked in one request, including retries.", calls),
            Kit.SettingRow("When an agent becomes unavailable", "T-Rex can hand the work to another agent on your team, a limited number of times per agent. Ask before switching asks once per agent in a request; hand off without asking switches straight away. Every handoff is recorded with its reason in the request history.",
                Kit.Combo(RecoveryChoices, S.Recovery.Mode,
                    value => { S.Recovery.Mode = value; Save(); })),
            Kit.Text("If a task is cut off while changing files, T-Rex checks the files before it continues.", "small"));
        return content;
    }

    /// <summary>
    /// The handoff choices the engine honours (RequestEngine.ApproveFallbackAsync): ask before switching, hand off within the team without
    /// asking, or stay with the selected agent.
    /// </summary>
    public static (RecoveryMode Value, string Label)[] RecoveryChoices { get; } =
        [(RecoveryMode.AskBeforeSwitching, "Ask before switching to another agent"), (RecoveryMode.Preapproved, "Hand off to another agent on your team without asking"),
         (RecoveryMode.StaySelected, "Stay with selected agent")];

    /// <summary>A limit is a length of time a person sets, so it is set in minutes and stored in seconds.</summary>
    internal static decimal Minutes(int seconds) => Math.Round(seconds / 60m, 2);

    /// <summary>The seconds the engine stores for a limit the person set in minutes.</summary>
    internal static int Seconds(decimal minutes) => (int)Math.Round(minutes * 60m);

    private Control LimitRow(string name, TimeSpan current, Action<int> accept)
    {
        var custom = current != Timeout.InfiniteTimeSpan;
        // Unlimited is a state, not a number: the minutes box and its unit are hidden rather than shown disabled with a value, because a
        // row reading "Unlimited" beside a "5 min" that cannot be edited is two answers to one question (trial finding).
        var input = new NumericUpDown
        {
            Minimum = 0.1m, Maximum = 1440m, Increment = 1m, Value = custom ? Minutes((int)Math.Round(current.TotalSeconds)) : 5m,
            IsEnabled = custom, IsVisible = custom, Width = 110, FormatString = "0.##"
        };
        Avalonia.Automation.AutomationProperties.SetName(input, name + " in minutes");
        input.ValueChanged += (_, _) => { if (input.IsEnabled) Store(); };
        var unit = Kit.Text("min", "caption");
        unit.IsVisible = custom;
        var mode = Kit.Combo([("unlimited", "Unlimited"), ("custom", "Custom")], custom ? "custom" : "unlimited", value =>
        {
            input.IsEnabled = value == "custom";
            input.IsVisible = input.IsEnabled;
            unit.IsVisible = input.IsEnabled;
            Store();
        });
        return Kit.SettingRow(name, null, Kit.Wrap(mode, input, unit));

        void Store() { accept(input.IsEnabled ? Seconds(input.Value ?? 5m) : 0); Save(); }
    }
}
