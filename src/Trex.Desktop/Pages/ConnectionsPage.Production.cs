using Trex.Core.Connections;
using Trex.Core.Memory;
using Trex.Core.Runtime;
using Trex.Core.Teams;
using Trex.Desktop.Ui;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Trex.Desktop.Pages;

public sealed partial class ConnectionsPage
{
    private readonly Dictionary<string, Control> _productionCards = new(StringComparer.Ordinal);

    private bool _productionBusy;

    /// <summary>One program (CAD, 3D, design, video): its state and every action the user can take on it.</summary>
    private Control ProductionToolCard(ProductionTool tool, Action refresh)
    {
        var registry = Workspace.Core.ProductionTools;
        var access = Workspace.ToolAccess(tool);
        var status = access.Installation;
        var actions = Kit.Wrap();
        if (tool.Id == "blender" && status.Executable is { } blender && !Workspace.Core.SafeMode)
            actions.Children.Add(Kit.Button("Open Blender", () => OpenBlender(blender), "primary", Icons.External));
        if (status.Executable is not null && !Workspace.Core.SafeMode)
            actions.Children.Add(Kit.Button("Verify executable", async () =>
            {
                if (_productionBusy) return;
                _productionBusy = true;
                try
                {
                    var check = await registry.VerifyAsync(status, CancellationToken.None, refresh: true);
                    Window.Toast(tool.Name, check.Detail, check.Succeeded ? ToastKind.Success : ToastKind.Error);
                    Workspace.NotifyConnectionsChanged();
                }
                finally { _productionBusy = false; refresh(); }
            }, "subtle", Icons.Refresh));
        if (!Workspace.Core.SafeMode && (status.Executable is null || access.Operational == false))
            actions.Children.Add(Kit.Button("Use existing installation…", async () =>
            {
                if (_productionBusy) return;
                _productionBusy = true;
                try { await ChooseProductionExecutableAsync(tool); }
                finally { _productionBusy = false; refresh(); }
            }, "subtle", Icons.Folder));
        if (status.Executable is null && !status.PartialManagedInstallation)
        {
            if (registry.IsCompatible(tool) && !Workspace.Core.SafeMode && Workspace.Settings.Permissions.Network)
                actions.Children.Add(Kit.Button(registry.HasCachedRelease(tool) ? "Resume installation" : "Install verified release", async () =>
                {
                    if (_productionBusy) return;
                    _productionBusy = true;
                    try { await InstallProductionToolAsync(tool); }
                    finally { _productionBusy = false; refresh(); }
                }, "primary", Icons.Download));
            else actions.Children.Add(Kit.Button("Official setup", () => Workspace.Core.Platform.OpenUrl(new Uri(tool.Source)), "subtle", Icons.External));
        }
        if ((status.Managed || status.PartialManagedInstallation) && registry.IsCompatible(tool) && !Workspace.Core.SafeMode)
            actions.Children.Add(Kit.Button(status.PartialManagedInstallation ? "Remove incomplete install…" : "Uninstall managed copy…", async () =>
            {
                if (_productionBusy) return;
                _productionBusy = true;
                try
                {
                    var title = status.PartialManagedInstallation ? $"Remove incomplete {tool.Name} files?" : $"Uninstall T-Rex's copy of {tool.Name}?";
                    if (!await Window.ConfirmAsync(title, "This removes files from T-Rex's managed runtime folder. Project assets and other installations are kept.", "Remove files", "Cancel")) return;
                    if (registry.Inspect(tool) != status)
                    {
                        Window.Toast("Installation changed", "Review the current installation before removing files.", ToastKind.Info);
                        return;
                    }
                    await registry.RemoveAsync(tool.Id, CancellationToken.None);
                    Workspace.NotifyConnectionsChanged();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InstallFailedException)
                { Window.Toast("Uninstall incomplete", Redactor.Redact(ex.Message), ToastKind.Error); }
                finally { _productionBusy = false; refresh(); }
            }, "subtle"));
        if (Workspace.CurrentToolProfile is { } project && status.Executable is not null && !Workspace.Core.SafeMode)
        {
            if (project.Trusted || Workspace.FullAccessActive)
                // One policy for every standard program: trusting the folder (or Full Access) covers them all.
                actions.Children.Add(Kit.Text(project.Trusted ? "Allowed · trusted folder" : "Allowed · Full Access", "caption", "Text3Brush"));
            else
            {
                var grant = new CheckBox { Content = "Allow in this workspace", IsChecked = project.ProductionToolGrants.Contains(tool.Id) };
                AutomationProperties.SetName(grant, $"Allow {tool.Name} in this workspace");
                grant.IsCheckedChanged += (_, _) =>
                {
                    if (!Workspace.SaveProductionGrants(project, [tool.Id], grant.IsChecked == true)) refresh();
                };
                actions.Children.Add(grant);
            }
            var settings = Workspace.Settings;
            if (!settings.Permissions.ReadFiles || !settings.Permissions.WriteProject || !settings.Permissions.RunCommands
                || !settings.Approvals.AllowCommands || project.AllowWrites == false)
                actions.Children.Add(Kit.Button("Review blocked permissions", () => _ = ReviewProductionPermissionsAsync(tool, project), "subtle", Icons.Lock));
        }
        else if (status.Executable is not null && Workspace.CurrentToolProfile is null && !Workspace.Core.SafeMode)
            actions.Children.Add(Kit.Button("Open project folder...", () => _ = Window.PickProjectAsync(), "subtle", Icons.Folder));
        var state = access.State switch
        {
            _ when access.Operational == false => "Verification failed",
            RequirementState.Ready => "Ready for agent use",
            RequirementState.NotInstalled when status.PartialManagedInstallation => "Incomplete managed installation",
            RequirementState.NotInstalled when registry.IsCompatible(tool) => "Available to install",
            RequirementState.NotInstalled => "Executable not detected",
            RequirementState.NeedsPermission => "Workspace permission required",
            RequirementState.NeedsDependency => "Compatible agent required",
            _ => "Verification required",
        };
        var brush = access.State == RequirementState.Ready ? "SuccessBrush"
            : access.Operational == false || status.PartialManagedInstallation ? "DangerBrush"
            : access.State == RequirementState.NotInstalled ? "Text2Brush" : "WarningBrush";
        var location = status.Source;
        var size = status.Executable is null && !status.PartialManagedInstallation && registry.IsCompatible(tool) && tool.Portable is { } pin
            ? DownloadsPage.Size(ProductionTools.DownloadBytes(pin)) : "";
        var metadata = string.Join(" · ", new[] { location, access.Operational == true ? access.Verification?.Version : null, size, tool.License }
            .Where(value => !string.IsNullOrEmpty(value)));
        var card = Kit.Card(Kit.Column(5, Kit.Row(8, Kit.Icon(Icons.Tool, 18, "AccentBrush"), Kit.Text(tool.Name, "subtitle")),
            Kit.Text(tool.Purpose, "small"), Kit.Text(state, "small", brush), Kit.Text(metadata, "caption"),
            access.Operational == false && access.State != RequirementState.NeedsCheck
                ? Kit.Text(access.Verification!.Detail, "small", "DangerBrush") : null,
            status.PartialManagedInstallation && status.Executable is not null ? Kit.Text("A separate managed installation is incomplete.", "caption", "WarningBrush") : null,
            Kit.Text("Agent access · " + access.Detail, "small"),
            status.Executable is not null ? new Expander { Header = "Executable path", Content = Kit.Selectable(status.Executable, "small") } : null,
            actions), 12);
        _productionCards[tool.Id] = card;
        return card;
    }

    private Control ProductionDetectButton(Action refresh) => Kit.Button("Detect existing installations", () =>
    {
        if (Workspace.Core.Platform is Trex.Core.Platform.PlatformServiceBase local) local.RefreshSearchPath();
        Workspace.NotifyConnectionsChanged();
        refresh();
    }, "subtle", Icons.Refresh);

    /// <summary>Opens a file picker, verifies the chosen program with a version check and saves its location in the profile.</summary>
    internal async Task ChooseProductionExecutableAsync(ProductionTool tool)
    {
        try
        {
            var files = await Window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose the " + tool.Name + " executable",
                FileTypeFilter = OperatingSystem.IsWindows()
                    ? [new FilePickerFileType("Application executables") { Patterns = ["*.exe", "*.com"] }]
                    : [FilePickerFileTypes.All],
            });
            if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
            if (!await Window.ConfirmAsync("Verify and use this executable?", path + "\nT-Rex will run a version check and save this location after verification.", "Verify and use", "Cancel")) return;
            var check = await Workspace.Core.ProductionTools.UseExistingAsync(tool.Id, path, CancellationToken.None);
            Window.Toast(tool.Name, check.Detail, check.Succeeded ? ToastKind.Success : ToastKind.Error);
            Workspace.NotifyConnectionsChanged();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        { Window.Toast(tool.Name, Redactor.Redact(ex.Message), ToastKind.Error); }
    }

    private async Task ReviewProductionPermissionsAsync(ProductionTool tool, Trex.Core.Settings.ProjectProfile profile)
    {
        var current = Workspace.Settings;
        var options = Kit.Column(8,
            Kit.Text($"Workspace · {profile.Name}", "small"),
            Kit.Text("These permissions allow an eligible agent to read inputs, run the tool and save project outputs. Command and sensitive action prompts still apply.", "small"));
        var permissions = current.Permissions;
        var commandPolicy = new CheckBox { Content = "Allow commands under the approval policy", IsChecked = current.Approvals.AllowCommands };
        commandPolicy.IsCheckedChanged += (_, _) =>
        {
            current.Approvals.AllowCommands = commandPolicy.IsChecked == true;
            Workspace.SaveSettings();
        };
        options.Children.Add(Kit.Text("Profile permissions apply to all workspaces.", "caption"));
        foreach (var item in PermissionsView.ItemsFor(p => p.ReadFiles, p => p.WriteProject, p => p.RunCommands))
        {
            var enabled = new CheckBox { Content = item.Label, IsChecked = item.Get(permissions) };
            enabled.IsCheckedChanged += (_, _) => { item.Set(permissions, enabled.IsChecked == true); Workspace.SaveSettings(); };
            options.Children.Add(enabled);
        }
        options.Children.Add(commandPolicy);
        if (profile.AllowWrites == false)
        {
            options.Children.Add(Kit.Text("This project also blocks file changes. Change its project policy to allow writes.", "small"));
            options.Children.Add(Kit.Button("Open project permissions", () =>
            {
                Window.Dialogs.Close(0);
                Window.Navigate("projects");
                Window.Page<ProjectsPage>("projects").ShowPermissionSettings(profile.Path);
            }, "subtle"));
        }
        await Window.Dialogs.ShowAsync(tool.Name + " permissions", options, ["Done"]);
    }

    private void OpenBlender(string executable)
    {
        if (Workspace.Core.SafeMode) return;
        try
        {
            MemorySelectedFiles.DemandRegular(executable);
            var start = new System.Diagnostics.ProcessStartInfo(executable) { WorkingDirectory = Path.GetDirectoryName(executable)!, UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("--disable-autoexec");
            using var launched = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("Blender did not start.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { Window.Toast("Could not open Blender", Redactor.Redact(ex.Message), ToastKind.Error); }
    }

    public async Task InstallProductionToolAsync(ProductionTool tool)
    {
        if (Workspace.Core.SafeMode)
        {
            Window.Toast("Install unavailable", "Exit safe mode to use production tools.", ToastKind.Info);
            return;
        }
        try
        {
            var registry = Workspace.Core.ProductionTools;
            if (registry.Inspect(tool).Executable is null)
            {
                if (!Workspace.Settings.Permissions.Network || !registry.IsCompatible(tool) || tool.Portable is not { } pin)
                {
                    Window.Toast("Install unavailable", "Check network permission and platform compatibility, or choose an existing executable.", ToastKind.Info);
                    return;
                }
                var body = $"T-Rex checks the local cache first. Any remaining download comes from {pin.Source.Host} and may be up to {DownloadsPage.Size(ProductionTools.DownloadBytes(pin))}. Track or cancel it in Downloads. License {tool.License}.";
                var fit = Trex.Core.Integrations.ToolFits.For(tool, Workspace.Core.Computer);
                body += "\n\n" + (fit.LevelText + ". " + fit.Reason + " " + fit.Lighter).Trim();
                if (!await Window.ConfirmAsync($"Install {tool.Name} {pin.Version}?", body, "Install", "Cancel")) return;
            }
            await registry.InstallAsync(tool.Id, CancellationToken.None);
            Workspace.NotifyConnectionsChanged();
            Window.Toast(tool.Name, "Executable verified. Review workspace access in Tools.", ToastKind.Success);
        }
        catch (OperationCanceledException) { Window.Toast(tool.Name, "Installation cancelled.", ToastKind.Info); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InstallFailedException or InvalidOperationException or HttpRequestException)
        { Window.Toast(tool.Name, Redactor.Redact(ex.Message), ToastKind.Error); }
    }
}
