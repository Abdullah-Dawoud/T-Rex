using Trex.Core.Agents;

namespace Trex.Tests;

/// <summary>
/// Work order item 127: the endpoint builder forced port 11434 onto any OLLAMA_HOST written without a port, including an HTTPS reverse
/// proxy, so a proxied Ollama was contacted on the wrong port.
/// </summary>
public sealed class OllamaEndpointPortTests
{
    [Theory]
    [InlineData("https://ollama.example.test", "https://ollama.example.test/")]
    [InlineData("https://ollama.example.test/", "https://ollama.example.test/")]
    [InlineData("https://ollama.example.test:8443", "https://ollama.example.test:8443/")]
    [InlineData("ollama.example.test", "http://ollama.example.test:11434/")]
    [InlineData("http://ollama.example.test", "http://ollama.example.test:11434/")]
    [InlineData("http://ollama.example.test:8080", "http://ollama.example.test:8080/")]
    [InlineData("192.0.2.10:9000", "http://192.0.2.10:9000/")]
    [InlineData("0.0.0.0", "http://127.0.0.1:11434/")]
    [InlineData("", "http://127.0.0.1:11434/")]
    public void The_default_port_is_added_only_to_an_http_address_without_a_port(string host, string expected) =>
        Assert.Equal(expected, OllamaAdapter.Endpoint(host).ToString());

    [Fact]
    public void An_https_address_without_a_port_is_contacted_on_443()
    {
        Assert.Equal(443, OllamaAdapter.Endpoint("https://ollama.example.test").Port);
        Assert.Equal(11434, OllamaAdapter.Endpoint("ollama.example.test").Port);
    }
}
