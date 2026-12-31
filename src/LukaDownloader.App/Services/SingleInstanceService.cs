using System.IO;
using System.IO.Pipes;
using System.Text;

namespace LukaDownloader.App.Services;

public sealed class SingleInstanceService : IDisposable
{
    private const string MutexName = "Global\\LukaDownloader_SingleInstance_Mutex";
    private const string PipeName = "LukaDownloader_IPC_Pipe";

    private Mutex? _mutex;
    private CancellationTokenSource? _cts;

    public bool IsFirstInstance { get; private set; }
    public event Action<string[]>? ArgumentsReceived;

    public bool Acquire()
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        IsFirstInstance = createdNew;
        if (createdNew)
        {
            StartPipeServer();
        }
        return createdNew;
    }

    public static async Task ForwardArgsAsync(string[] args)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            await client.ConnectAsync(1500).ConfigureAwait(false);
            var payload = string.Join("\n", args);
            var bytes = Encoding.UTF8.GetBytes(payload);
            await client.WriteAsync(bytes).ConfigureAwait(false);
            await client.FlushAsync().ConfigureAwait(false);
        }
        catch
        {
            // Ignore if existing instance is closing
        }
    }

    private void StartPipeServer()
    {
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    var content = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                    var args = content.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                    ArgumentsReceived?.Invoke(args);
                }
                catch
                {
                    if (ct.IsCancellationRequested) break;
                }
            }
        }, ct);
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        if (IsFirstInstance && _mutex is not null)
        {
            try { _mutex.ReleaseMutex(); } catch { /* ignore */ }
        }
        _mutex?.Dispose();
    }
}
