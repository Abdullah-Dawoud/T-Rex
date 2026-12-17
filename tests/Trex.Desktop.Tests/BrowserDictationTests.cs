using System.Globalization;
using System.Net.Http;
using Trex.Desktop.Ui;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class BrowserDictationTests
{
    [Fact]
    public async Task The_page_is_served_locally_and_what_it_hears_reaches_the_message_box()
    {
        string? url = null;
        BrowserDictation.OpenWindow = address => url = address;
        var dictation = BrowserDictation.ForTest("ar-EG");
        var finals = new List<string>(); var partials = new List<string>(); var failures = new List<string>();
        dictation.Final += finals.Add; dictation.Partial += partials.Add; dictation.Failed += failures.Add;
        try
        {
            dictation.Start();
            Assert.StartsWith("http://127.0.0.1:", url);
            using var http = new HttpClient();
            var page = await http.GetStringAsync(url);
            Assert.Contains("ar-EG", page);
            Assert.DoesNotContain("__TOKEN__", page);
            await http.PostAsync(url + "p", new StringContent("مرحبا"));
            await http.PostAsync(url + "f", new StringContent("مرحبا بك"));
            await http.PostAsync(url + "e", new StringContent("not-allowed"));
            Assert.Equal(["مرحبا"], partials);
            Assert.Equal(["مرحبا بك"], finals);
            Assert.Contains("microphone", Assert.Single(failures));
            // A request with the wrong secret path is not served.
            var other = url!.Replace(url.Split('/')[3], "0000000000000000");
            await Assert.ThrowsAnyAsync<Exception>(() => http.GetStringAsync(other));
            // Stop: the page is told, and the session ends once it reports done.
            var stopping = dictation.StopAsync();
            Assert.Equal("stop", await http.GetStringAsync(url + "c"));
            await http.PostAsync(url + "d", new StringContent(""));
            await stopping;
        }
        finally { BrowserDictation.OpenWindow = null; dictation.Dispose(); }
    }

    [Fact]
    public void The_language_follows_the_person_s_own_setup_and_is_never_asked()
    {
        Assert.Equal("ar-EG", BrowserDictation.SpokenLanguage(new CultureInfo("ar-SA")));
        Assert.False(string.IsNullOrEmpty(BrowserDictation.SpokenLanguage(CultureInfo.InvariantCulture)));
    }
}
