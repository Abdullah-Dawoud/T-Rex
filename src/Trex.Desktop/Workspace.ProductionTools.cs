using Trex.Core.Connections;
using Trex.Core.Orchestration;
using Trex.Core.Settings;
using Trex.Core.Sessions;
using Trex.Core.Teams;
using Trex.Desktop.Ui;

namespace Trex.Desktop;

public sealed partial class Workspace
{
    private ProjectProfile ConversationToolProfile(string path)
    {
        var stored = Core.SettingsStore.LoadProject(path);
        return new ProjectProfile { Path = path, Name = "Conversation workspace", AllowWrites = true,
            ProductionToolGrants = [.. stored.ProductionToolGrants] };
    }

    public ProjectProfile? CurrentToolProfile => Project ?? (Session is { Projectless: true } session
        && ConversationWorkspace.IsOwned(Core.Platform.Paths.DataRoot, session.Project)
        ? ConversationToolProfile(session.Project) : null);

    public ProductionToolAccess ToolAccess(ProductionTool tool, JobTeam? team = null)
    {
        var profile = CurrentToolProfile;
        team ??= DepartmentCustomization.Resolve(Settings, profile);
        var members = Core.Router().Filter(Core.BuildMembers(profile), Core.RoutingFor(profile));
        if (team?.Approval == ApprovalLevel.ReadOnly) members = [];
        if (team?.Efficiency == EfficiencyHint.LocalFirst)
            members = members.Where(member => member.Privacy == Trex.Core.Agents.PrivacyKind.Local).ToArray();
        return Core.ProductionTools.Resolve(tool, profile, Settings.Permissions,
            members, Core.SafeMode, Settings.Approvals.AllowCommands, FullAccessActive);
    }

    public async Task<bool> EnableProductionToolsAsync(JobTeam team)
    {
        var profile = CurrentToolProfile;
        if (profile is null)
        {
            Ui?.Toast("Choose a workspace", "Open a project or submit the request to authorize tools for its conversation workspace.", ToastKind.Info);
            return false;
        }
        return await ApproveProductionToolsAsync(profile, team, "", Core.BuildMembers(profile), saveOnly: true) is not null;
    }

    private async Task<ProjectProfile?> ApproveProductionToolsAsync(ProjectProfile profile, JobTeam? team, string request,
        IReadOnlyList<TeamMember> members, bool saveOnly = false)
    {
        var required = ProductionTools.RequiredFor(team, request);
        var missing = required.Where(tool =>
        {
            var access = Core.ProductionTools.Resolve(tool, profile, Settings.Permissions, members, Core.SafeMode, Settings.Approvals.AllowCommands, FullAccessActive);
            return access.Installation.Executable is not null && !access.Authorized && access.Compatible;
        }).ToArray();
        if (missing.Length == 0 || Ui is null || Core.SafeMode || !Settings.Approvals.AllowCommands || !Settings.Permissions.RunCommands
            || !Settings.Permissions.ReadFiles || !Settings.Permissions.WriteProject || profile.AllowWrites == false) return profile;
        var originalProject = Project;
        var originalSession = Session;
        var title = "Allow production tools for this workspace?";
        var detail = $"Workspace: {profile.Path}\n\nTools: {string.Join(", ", missing.Select(tool => tool.Name))}. Compatible agents may run these programs for authorized tasks. Existing file and command approvals still apply.";
        var decisionId = Guid.NewGuid().ToString("N");
        var operation = "Run " + string.Join(", ", missing.Select(tool => tool.Name));
        var scope = saveOnly ? "Selected workspace" : "Current request or selected workspace";
        const string reason = "You have not allowed these tools in this project yet.";
        RecordPreflightApproval(decisionId, "production_tool_grant", "pending", operation, scope, reason);
        int choice;
        if (Ui is MainWindow window)
            choice = await window.Dialogs.MessageAsync(title, detail, saveOnly ? ["Save for this workspace", "Cancel"] : ["Allow for this request", "Save for this workspace", "Cancel"]);
        else
            choice = await Ui.ConfirmAsync(title, detail, saveOnly ? "Save for this workspace" : "Allow for this request", "Cancel") ? 0 : -1;
        RecordPreflightApproval(decisionId, "production_tool_grant", choice >= 0 && choice < (saveOnly ? 1 : 2) ? "accepted" : "declined", operation, scope, reason);
        if (!ReferenceEquals(originalProject, Project) || !ReferenceEquals(originalSession, Session)) return null;
        if (choice < 0 || choice >= (saveOnly ? 1 : 2)) return null;
        if (saveOnly || choice == 1)
        {
            return SaveProductionGrants(profile, missing.Select(tool => tool.Id), newConversation: !saveOnly) ? profile : null;
        }
        var draft = System.Text.Json.JsonSerializer.Deserialize<ProjectProfile>(
            System.Text.Json.JsonSerializer.Serialize(profile, Trex.Core.Json.Compact), Trex.Core.Json.Compact)!;
        draft.ProductionToolGrants.AddRange(missing.Select(tool => tool.Id));
        return draft;
    }

    internal async Task<bool> EnsureAntigravityWorkspaceBindingAsync(ProjectProfile profile)
    {
        var binding = WorkspaceMcpTransport.CheckAntigravityBinding(profile.Path);
        if (binding == AntigravityWorkspaceBinding.Ready) return true;
        var project = Project;
        if (Ui is null || project is null
            || !SessionStore.SamePath(project.Path, profile.Path) || IsRunning) return false;
        if (Core.SafeMode || !Settings.Permissions.ReadFiles || !Settings.Permissions.McpTools
            || !Settings.Permissions.WriteProject || project.AllowWrites == false)
        {
            Ui.Toast("Workspace setup blocked", "Project setup needs an active writable project and enabled file reads and MCP tools.", ToastKind.Info);
            return false;
        }
        if (binding == AntigravityWorkspaceBinding.Conflicting)
        {
            Ui.Toast("Workspace tool settings conflict", "Review the trex_workspace entry and trex-workspace agent under this project's .agents folder, then recheck in Settings.", ToastKind.Error);
            return false;
        }
        var repair = binding == AntigravityWorkspaceBinding.StaleRelay;
        var title = repair ? "Repair the Antigravity workspace relay?" : "Connect Antigravity to this project?";
        var detail = repair
            ? "Project permissions are enabled. The workspace tool connection points to a previous T-Rex version. Update only that relay path for this project."
            : "Project permissions are enabled. The connection this project needs is missing. Add its relay and custom agent to this project.";
        if (!await Ui.ConfirmAsync(title, detail + " Antigravity's native permission rules still apply.",
            repair ? "Repair relay" : "Connect workspace", "Cancel") || !ReferenceEquals(Project, project) || IsRunning
            || !Settings.Permissions.ReadFiles || !Settings.Permissions.McpTools
            || !Settings.Permissions.WriteProject || project.AllowWrites == false) return false;
        try
        {
            await WorkspaceMcpTransport.ConfigureAntigravityAsync(profile.Path, default, repair);
            if (ReferenceEquals(Project, project)) NotifyConnectionsChanged();
            return ReferenceEquals(Project, project);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException or ArgumentException)
        {
            Ui.Toast("Workspace MCP setup needs attention", Trex.Core.Runtime.Redactor.Redact(error.Message), ToastKind.Error);
            return false;
        }
    }

    public bool SaveProductionGrants(ProjectProfile profile, IEnumerable<string> ids, bool enabled = true, bool newConversation = false)
    {
        if (Core.SafeMode || (Project is null ? CurrentToolProfile?.Path != profile.Path
            && !(newConversation && ConversationWorkspace.IsOwned(Core.Platform.Paths.DataRoot, profile.Path))
            : !ReferenceEquals(Project, profile))) return false;
        var original = profile.ProductionToolGrants.ToArray();
        foreach (var id in ids)
        {
            profile.ProductionToolGrants.RemoveAll(value => value == id);
            if (enabled) profile.ProductionToolGrants.Add(id);
        }
        try { Core.SettingsStore.SaveProject(profile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            profile.ProductionToolGrants = [.. original];
            ReportPersistenceFailure(ex);
            return false;
        }
        NotifyConnectionsChanged();
        return true;
    }
}
