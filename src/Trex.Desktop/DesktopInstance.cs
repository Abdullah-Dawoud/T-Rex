using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace Trex.Desktop;

/// <summary>Same-user, normalized-profile activation. Success requires the UI to acknowledge a restored window.</summary>
public static class DesktopInstance
{
    public static string Identity(string? home)
    {
        var path = Path.TrimEndingDirectorySeparator(Trex.Core.Platform.PlatformFactory.ResolvePaths(home).DataRoot);
        if (OperatingSystem.IsWindows()) path = path.ToUpperInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserName + "|" + path)))[..24];
    }

    public static async Task<bool> ActivateAsync(string pipe, TimeSpan timeout)
    {
        using var cancel = new CancellationTokenSource(timeout);
        try
        {
            await using var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
            // The running instance serves one activation at a time and then opens its pipe again. On Linux and macOS the pipe is a socket,
            // and a connection in that short gap is refused at once instead of waiting; try again until the timeout.
            while (true)
            {
                try { await client.ConnectAsync(cancel.Token).ConfigureAwait(false); break; }
                catch (IOException) when (!cancel.IsCancellationRequested) { await Task.Delay(50, cancel.Token).ConfigureAwait(false); }
            }
            await client.WriteAsync(new byte[] { 1 }, cancel.Token).ConfigureAwait(false);
            await client.FlushAsync(cancel.Token).ConfigureAwait(false);
            var response = new byte[1];
            return await client.ReadAsync(response, cancel.Token).ConfigureAwait(false) == 1 && response[0] == 1;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException) { return false; }
    }

    public static async Task ListenAsync(string pipe, Func<Task<bool>> activate, CancellationToken token, Action<Exception>? onFailure = null)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
                request.CancelAfter(TimeSpan.FromSeconds(5));
                var message = new byte[1];
                if (await server.ReadAsync(message, request.Token).ConfigureAwait(false) != 1 || message[0] != 1) continue;
                var accepted = false;
                try { accepted = await activate().WaitAsync(request.Token).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not (OutOfMemoryException or StackOverflowException)) { onFailure?.Invoke(ex); }
                await server.WriteAsync(new byte[] { accepted ? (byte)1 : (byte)0 }, request.Token).ConfigureAwait(false);
                await server.FlushAsync(request.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                try { await Task.Delay(100, token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
            }
        }
    }
}
