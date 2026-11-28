using System.Net;
using System.Text.RegularExpressions;

namespace Trex.Core.Runtime;

/// <summary>Observes URLs without treating a printed address as proof that a server is available.</summary>
public static class LocalPreviewDiscovery
{
    private static readonly Regex Address = new(@"https?://[^\s<>""']+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static IReadOnlyList<Uri> Candidates(string observedOutput)
    {
        // Avoid unbounded scans of provider output and do not accept credentials or non-loopback hosts.
        if (observedOutput.Length > 32_768) observedOutput = observedOutput[^32_768..];
        return Address.Matches(observedOutput).Select(match => match.Value.TrimEnd('.', ',', ';', ')'))
            .Select(value => Uri.TryCreate(value, UriKind.Absolute, out var uri) ? uri : null)
            .Where(uri => uri is not null && uri.IsLoopback && uri.UserInfo.Length == 0 && uri.Port > 0)
            .Select(uri => new UriBuilder(uri!) { Fragment = "", Query = "" }.Uri)
            .DistinctBy(uri => uri.AbsoluteUri).Take(4).ToArray();
    }

    /// <summary>A bounded HEAD request proves only HTTP reachability, never successful page rendering.</summary>
    public static async Task<bool> VerifyAsync(Uri uri, CancellationToken cancellationToken = default)
    {
        if (!uri.IsAbsoluteUri || !uri.IsLoopback || uri.UserInfo.Length != 0 ||
            uri.Scheme is not ("http" or "https")) return false;
        using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(2) };
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, uri);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            return response.StatusCode is >= HttpStatusCode.OK and < HttpStatusCode.MultipleChoices;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException) { return false; }
    }
}
