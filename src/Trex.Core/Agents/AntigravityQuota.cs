using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Trex.Core.Agents;

/// <summary>
/// Reads Antigravity's own quota report from its local language server. While Antigravity (the IDE or an interactive
/// agy session) runs, the server writes a discovery file ~/.gemini/antigravity/daemon/hub_&lt;port&gt;.json holding its
/// local HTTP port and a per-session CSRF token. T-Rex sends the same local GetUserStatus request Antigravity's own UI
/// uses; it returns, per model, the remaining fraction of the quota and its reset time. Nothing leaves the computer,
/// the token is never logged or stored, and nothing is estimated: without a running server the quota stays unknown.
/// </summary>
public static class AntigravityQuota
{
    public sealed record Hub(int Pid, int HttpPort, string CsrfToken, string Version);

    public static string DaemonFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "antigravity", "daemon");

    /// <summary>Discovery files whose server process is still running, newest first.</summary>
    public static IReadOnlyList<Hub> LiveHubs(string folder, Func<int, bool>? alive = null)
    {
        alive ??= IsAlive;
        var hubs = new List<(DateTime At, Hub Hub)>();
        if (!Directory.Exists(folder)) return [];
        foreach (var file in Directory.EnumerateFiles(folder, "hub_*.json"))
        {
            try
            {
                if (new FileInfo(file).Length > 4096) continue;
                using var document = JsonDocument.Parse(File.ReadAllText(file));
                var root = document.RootElement;
                if (!root.TryGetProperty("pid", out var pid) || !pid.TryGetInt32(out var processId)
                    || !root.TryGetProperty("httpPort", out var port) || !port.TryGetInt32(out var httpPort) || httpPort is <= 0 or > 65535
                    || !root.TryGetProperty("csrfToken", out var token) || token.GetString() is not { Length: > 0 } csrf) continue;
                if (!alive(processId)) continue;
                var version = root.TryGetProperty("lsVersion", out var ls) && ls.ValueKind == JsonValueKind.String ? ls.GetString() ?? "" : "";
                hubs.Add((File.GetLastWriteTimeUtc(file), new Hub(processId, httpPort, csrf, version)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        }
        return hubs.OrderByDescending(item => item.At).Select(item => item.Hub).ToArray();
    }

    private static bool IsAlive(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return !process.HasExited; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    /// <summary>Asks one live server for its user status. Returns null when no server answers.</summary>
    public static async Task<AccountUsage?> ReadAsync(string folder, CancellationToken cancellationToken, HttpMessageHandler? handler = null)
    {
        foreach (var hub in LiveHubs(folder))
        {
            using var client = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
            client.Timeout = TimeSpan.FromSeconds(6);
            using var request = new HttpRequestMessage(HttpMethod.Post,
                $"http://127.0.0.1:{hub.HttpPort.ToString(CultureInfo.InvariantCulture)}/exa.language_server_pb.LanguageServerService/GetUserStatus")
            { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
            request.Headers.Add("X-Codeium-Csrf-Token", hub.CsrfToken);
            request.Headers.Add("Connect-Protocol-Version", "1");
            try
            {
                using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) continue;
                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                if (Parse(body) is { } usage) return usage;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested) { }
        }
        return null;
    }

    /// <summary>
    /// Parses GetUserStatus: userStatus.cascadeModelConfigData.clientModelConfigs[] with label and
    /// quotaInfo {remainingFraction, resetTime}; the plan comes from planStatus.planInfo.planName or userTier.name.
    /// A model without quotaInfo is skipped, never guessed. A missing remainingFraction with a reset time means none left.
    /// </summary>
    public static AccountUsage? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("userStatus", out var status) || status.ValueKind != JsonValueKind.Object) return null;
            var windows = new List<UsageWindow>();
            if (status.TryGetProperty("cascadeModelConfigData", out var data) && data.TryGetProperty("clientModelConfigs", out var configs) && configs.ValueKind == JsonValueKind.Array)
                foreach (var config in configs.EnumerateArray())
                {
                    if (!config.TryGetProperty("quotaInfo", out var quota) || quota.ValueKind != JsonValueKind.Object) continue;
                    var label = config.TryGetProperty("label", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() ?? "Model" : "Model";
                    DateTimeOffset? reset = quota.TryGetProperty("resetTime", out var at) && at.ValueKind == JsonValueKind.String
                        && DateTimeOffset.TryParse(at.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : null;
                    double? remaining = quota.TryGetProperty("remainingFraction", out var fraction) && fraction.ValueKind == JsonValueKind.Number ? fraction.GetDouble() : null;
                    if (remaining is null && reset is null) continue;
                    windows.Add(new UsageWindow(label, Math.Clamp((1 - (remaining ?? 0)) * 100, 0, 100), reset));
                }
            var plan = status.TryGetProperty("planStatus", out var planStatus) && planStatus.TryGetProperty("planInfo", out var planInfo)
                && planInfo.TryGetProperty("planName", out var planName) && planName.ValueKind == JsonValueKind.String ? planName.GetString() ?? ""
                : status.TryGetProperty("userTier", out var tier) && tier.TryGetProperty("name", out var tierName) && tierName.ValueKind == JsonValueKind.String ? tierName.GetString() ?? "" : "";
            if (windows.Count == 0) return AccountUsage.NotReported("Antigravity's language server answered but reported no model quota.") with { Plan = plan };
            return new AccountUsage { Reported = true, Plan = plan, Windows = windows, Origin = UsageOrigin.ProviderQuota,
                Source = "Antigravity local language server (GetUserStatus)" };
        }
        catch (JsonException) { return null; }
    }
}
