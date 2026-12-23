using System.IO;
using System.IO.Pipes;
using System.Text;

namespace ChronoTap.App.Services;

public sealed class SingleInstanceService : IDisposable
{
    private const string MutexName = @"Local\ChronoTap_SingleInstance_Mutex_v1";
    private const string PipeName = "ChronoTap_SingleInstance_Pipe_v1";

    private Mutex? _mutex;
    private CancellationTokenSource? _pipeCts;
    private Task? _pipeListenerTask;
    private bool _ownsMutex;

    public event Action? ActivateWindowRequested;

    public bool TryAcquirePrimaryInstance()
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        _ownsMutex = createdNew;
        if (!createdNew)
        {
            NotifyExistingInstance();
            return false;
        }

        _pipeCts = new CancellationTokenSource();
        _pipeListenerTask = Task.Run(() => ListenForActivationAsync(_pipeCts.Token));
        return true;
    }

    private static void NotifyExistingInstance()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(timeout: 1000);
            var payload = Encoding.UTF8.GetBytes("ACTIVATE");
            client.Write(payload, 0, payload.Length);
            client.Flush();
        }
        catch
        {
            // Existing instance might be starting/closing; ignore cleanly
        }
    }

    private async Task ListenForActivationAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.In,
                    maxNumberOfServerInstances: 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                using var reader = new StreamReader(server, Encoding.UTF8);
                var message = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                if (message.Contains("ACTIVATE", StringComparison.Ordinal))
                {
                    ActivateWindowRequested?.Invoke();
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(200, ct).ConfigureAwait(false);
            }
        }
    }

    public void Dispose()
    {
        _pipeCts?.Cancel();
        _pipeCts?.Dispose();
        if (_ownsMutex && _mutex is not null)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch
            {
                // Ignore
            }
        }

        _mutex?.Dispose();
    }
}
