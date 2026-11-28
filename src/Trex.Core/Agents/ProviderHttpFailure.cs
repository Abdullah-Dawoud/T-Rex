using System.Text.Json;

namespace Trex.Core.Agents;

internal static class ProviderHttpFailure
{
    public static async Task<ProviderFailure> ReadAsync(HttpResponseMessage response, CancellationToken token)
    {
        var code = "";
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            var data = new byte[16_384]; var length = 0;
            while (length < data.Length)
            {
                var count = await stream.ReadAsync(data.AsMemory(length), token); if (count == 0) break; length += count;
            }
            using var json = JsonDocument.Parse(data.AsMemory(0, length));
            if (json.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object && error.TryGetProperty("code", out var value) && value.ValueKind == JsonValueKind.String)
            {
                var reported = value.GetString() ?? "";
                code = reported[..Math.Min(reported.Length, 100)];
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException) { }
        var retry = response.Headers.RetryAfter;
        var time = retry?.Date ?? (retry?.Delta is { } delta ? DateTimeOffset.UtcNow + delta : (DateTimeOffset?)null);
        return AgentAvailability.HttpFailure((int)response.StatusCode, code, time);
    }
}
