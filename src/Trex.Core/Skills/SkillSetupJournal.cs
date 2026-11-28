using System.Security.Cryptography;
using System.Text;
using Trex.Core.Runtime;
using Trex.Core.Settings;

namespace Trex.Core.Skills;

public enum SetupItemState { Pending, Running, Completed, Failed, Cancelled, Skipped }
public sealed record SetupJournalItem(string SkillId, bool WasInstalled, bool WasAttached, SetupItemState State = SetupItemState.Pending,
    string Detail = "Not started", string OwnedStamp = "", bool AddedAttachment = false);
public sealed record SetupJournalJob(string Id, string TeamId, DateTimeOffset UpdatedAt, IReadOnlyList<SetupJournalItem> Items);

/// <summary>Profile-local action journal; installation, credentials and settings retain their existing owners.</summary>
public sealed class SkillSetupJournal(SkillManager manager, TrexSettings settings, Action saveSettings)
{
    private string PathFor(string id) => Guid.TryParseExact(id, "N", out _) ? Path.Combine(manager.SetupJobsDirectory, id + ".json") : throw new ArgumentException("Invalid setup job.");
    private void Save(SetupJournalJob job) => Json.WriteFile(PathFor(job.Id), job with { UpdatedAt = DateTimeOffset.UtcNow });
    public SetupJournalJob Get(string id) => Json.ReadFile<SetupJournalJob>(PathFor(id)) ?? throw new InvalidOperationException("Setup job is unavailable.");
    public SetupJournalJob? Latest(string teamId)
    {
        if (!Directory.Exists(manager.SetupJobsDirectory)) return null;
        foreach (var path in Directory.EnumerateFiles(manager.SetupJobsDirectory, "*.json").OrderByDescending(File.GetLastWriteTimeUtc).Take(200))
        {
            if (new FileInfo(path).Length > 256 * 1024) continue;
            var job = Json.ReadFile<SetupJournalJob>(path);
            if (job?.TeamId == teamId) return job with { Items = job.Items.Select(item => item.State == SetupItemState.Running
                ? item with { State = SetupItemState.Cancelled, Detail = "Previous action interrupted; inspect actual installation before retry." } : item).ToArray() };
        }
        return null;
    }
    public SetupJournalJob Begin(string teamId, IEnumerable<string> skillIds)
    {
        var ids = skillIds.Distinct(StringComparer.Ordinal).ToArray();
        if (string.IsNullOrWhiteSpace(teamId) || teamId.Length > 200 || ids.Length is < 1 or > 100 || ids.Any(id => string.IsNullOrWhiteSpace(id) || id.Length > 200)) throw new ArgumentException("Choose bounded team capabilities.");
        var installed = manager.Installed().Select(skill => skill.Id).ToHashSet();
        var job = new SetupJournalJob(Guid.NewGuid().ToString("N"), teamId, DateTimeOffset.UtcNow,
            ids.Select(id => new SetupJournalItem(id, installed.Contains(id), settings.TeamSkills.GetValueOrDefault(teamId)?.Contains(id) == true)).ToArray());
        Save(job); return job;
    }
    private void Update(string jobId, string skillId, SetupItemState state, string detail, bool retainStamp = true, bool claimInstallation = false)
    {
        var job = Get(jobId);
        if (!job.Items.Any(item => item.SkillId == skillId)) throw new InvalidOperationException("Capability is outside this reviewed setup job.");
        var installed = manager.Installed().FirstOrDefault(skill => skill.Id == skillId);
        Save(job with { Items = job.Items.Select(item => item.SkillId != skillId ? item : item with
        {
            State = state, Detail = Redactor.Redact(detail)[..Math.Min(Redactor.Redact(detail).Length, 500)],
            OwnedStamp = !item.WasInstalled && installed is not null && !retainStamp && claimInstallation && item.OwnedStamp.Length == 0 ? Stamp(installed) : item.OwnedStamp,
            AddedAttachment = item.AddedAttachment || state != SetupItemState.Running && !item.WasAttached && settings.TeamSkills.GetValueOrDefault(job.TeamId)?.Contains(skillId) == true,
        }).ToArray() });
    }
    public void Pause(string jobId, string skillId)
    {
        var job = Get(jobId); var item = job.Items.Single(item => item.SkillId == skillId);
        if (item.State != SetupItemState.Completed) Update(jobId, skillId, SetupItemState.Cancelled, "Paused; completed steps retained.");
    }
    public async Task ExecuteAsync(string jobId, string skillId, string action, Func<Task> perform)
    {
        var absentBeforeAction = manager.Installed().All(skill => skill.Id != skillId);
        Update(jobId, skillId, SetupItemState.Running, action);
        try
        {
            await perform();
            var result = new SkillSetupService(manager, settings, saveSettings).Inspect(skillId, Get(jobId).TeamId);
            Update(jobId, skillId, result.Attached && result.Validated && result.Enabled ? SetupItemState.Completed : SetupItemState.Pending, result.Detail, retainStamp: false, claimInstallation: absentBeforeAction);
        }
        catch (OperationCanceledException) { Update(jobId, skillId, SetupItemState.Cancelled, "Action cancelled; inspect retained progress.", retainStamp: false, claimInstallation: absentBeforeAction); throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SkillException or InvalidOperationException or HttpRequestException)
        {
            var detail = ex is SkillException { Stage.Length: > 0 } failure
                ? failure.Stage + ": " + failure.Message + " " + failure.NextAction : ex.Message;
            Update(jobId, skillId, SetupItemState.Failed, detail, retainStamp: false, claimInstallation: absentBeforeAction); throw;
        }
    }
    public Task UndoAsync(string jobId, IReadOnlySet<string> approvedRemovals)
    {
        var job = Get(jobId);
        var previous = settings.TeamSkills.GetValueOrDefault(job.TeamId);
        var detach = job.Items.Where(item => item.AddedAttachment && !item.WasAttached && item.State != SetupItemState.Skipped).Select(item => item.SkillId).ToHashSet();
        settings.TeamSkills[job.TeamId] = (previous ?? []).Where(id => !detach.Contains(id)).ToList();
        try { saveSettings(); }
        catch { if (previous is null) settings.TeamSkills.Remove(job.TeamId); else settings.TeamSkills[job.TeamId] = previous; throw; }
        foreach (var item in job.Items.Where(item => item.State != SetupItemState.Skipped))
        {
            var detail = "Setup attachment undone; installation and permissions retained.";
            var installed = manager.Installed().FirstOrDefault(skill => skill.Id == item.SkillId);
            var shared = settings.TeamSkills.Values.Concat(settings.AgentSkills.Values).Any(ids => ids.Contains(item.SkillId));
            try
            {
                Update(jobId, item.SkillId, SetupItemState.Running, "Undo in progress; actual installation must be inspected after interruption.");
                if (installed is null && !item.WasInstalled && item.OwnedStamp.Length > 0 && manager.HasManagedPackage(item.SkillId))
                    throw new IOException("Registry removal completed but managed package cleanup is incomplete. Repair remaining files through the existing installer; no cleanup success is claimed.");
                if (approvedRemovals.Contains(item.SkillId) && !item.WasInstalled && !shared && installed is not null && item.OwnedStamp.Length > 0 && Stamp(installed) == item.OwnedStamp)
                {
                    manager.Remove(item.SkillId);
                    if (manager.HasManagedPackage(item.SkillId)) throw new IOException("Registry removal completed but managed package cleanup is incomplete. Close the process using its files, then repair through the existing installer.");
                    detail = "New unused installation removed after review.";
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SkillException)
            { Update(jobId, item.SkillId, SetupItemState.Failed, "Undo incomplete: " + ex.Message); throw; }
            Update(jobId, item.SkillId, SetupItemState.Skipped, detail);
        }
        return Task.CompletedTask;
    }
    private static string Stamp(InstalledSkill skill)
    {
        try
        {
            var hashes = new SortedDictionary<string, string>(StringComparer.Ordinal);
            if (Directory.Exists(skill.Folder))
            {
                var pending = new Queue<string>(); pending.Enqueue(skill.Folder); long bytes = 0; int entries = 0;
                while (pending.Count > 0)
                {
                    var directory = pending.Dequeue(); if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) return "";
                    foreach (var path in Directory.EnumerateFileSystemEntries(directory))
                    {
                        if (++entries > 400 || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return "";
                        if (Directory.Exists(path)) { pending.Enqueue(path); continue; }
                        bytes += new FileInfo(path).Length; if (bytes > 20 * 1024 * 1024) return "";
                        hashes[Path.GetRelativePath(skill.Folder, path)] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
                    }
                }
            }
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new
            { skill.InstalledAt, skill.Manifest.Version, skill.Enabled, skill.FileHashes, skill.PermissionChoices, content = hashes }, Json.Compact))));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }
}
