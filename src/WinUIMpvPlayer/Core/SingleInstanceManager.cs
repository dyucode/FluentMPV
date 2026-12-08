using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace WinUIMpvPlayer.Core;

/// <summary>
/// Lightweight single-instance coordinator using a Named Mutex and Named Pipe.
/// Double-clicking a new video in Explorer forwards the path(s) to the existing FluentMPV window in &lt;5ms.
/// Pass "--new-window" to explicitly spawn an independent window.
/// </summary>
internal sealed class SingleInstanceManager : IDisposable
{
    private const string MutexName = @"Local\FluentMPV_SingleInstance_Mutex_v1";
    private const string PipeName = "FluentMPV_SingleInstance_Pipe_v1";

    private Mutex? _mutex;
    private bool _ownsMutex;
    private CancellationTokenSource? _cts;

    public bool TryInitializeAsPrimary(string[] args, Action<string[]> onRemoteFilesReceived)
    {
        if (args.Any(a => string.Equals(a, "--new-window", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        _mutex = new Mutex(true, MutexName, out _ownsMutex);
        if (_ownsMutex)
        {
            _cts = new CancellationTokenSource();
            _ = ListenLoopAsync(onRemoteFilesReceived, _cts.Token);
            return true;
        }

        // Another primary instance is running — forward arguments (or empty activate signal) and exit
        ForwardToPrimary(args);
        return false;
    }

    private static void ForwardToPrimary(string[] args)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(timeout: 600);
            var payload = JsonSerializer.Serialize(args);
            var bytes = Encoding.UTF8.GetBytes(payload);
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to forward args to primary instance", ex);
        }
    }

    private static async Task ListenLoopAsync(Action<string[]> onRemoteFilesReceived, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.In,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);

                using var ms = new MemoryStream();
                await server.CopyToAsync(ms, ct).ConfigureAwait(false);
                var json = Encoding.UTF8.GetString(ms.ToArray());
                var received = JsonSerializer.Deserialize<string[]>(json) ?? Array.Empty<string>();
                onRemoteFilesReceived(received);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                AppLogger.Error("SingleInstance pipe listener error", ex);
                await Task.Delay(200, ct).ConfigureAwait(false);
            }
        }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        if (_ownsMutex && _mutex != null)
        {
            try { _mutex.ReleaseMutex(); } catch { }
        }
        _mutex?.Dispose();
    }
}
