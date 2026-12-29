using System.IO.Pipes;

namespace CodeSwitchX.Chats.Tests;

/// <summary>A pipe between an app and a real chat host that can be cut, as it is when the app is replaced.</summary>
internal sealed class CutPipe : IAsyncDisposable
{
    private readonly string _host;
    private readonly CancellationTokenSource _over = new();
    private readonly Task _run;
    private readonly Lock _gate = new();
    private Stream? _app;
    private Stream? _to;

    public CutPipe(string host)
    {
        _host = host;
        Name = host + "-cut";
        _run = Task.Run(RunAsync);
    }

    public string Name { get; }

    public void Cut()
    {
        lock (_gate)
        {
            _app?.Dispose();
            _to?.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _over.CancelAsync();
        Cut();
        await _run;
        _over.Dispose();
    }

    private async Task RunAsync()
    {
        while (!_over.IsCancellationRequested)
        {
            try
            {
                await using var app = new NamedPipeServerStream(Name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await app.WaitForConnectionAsync(_over.Token);
                await using var to = new NamedPipeClientStream(".", _host, PipeDirection.InOut, PipeOptions.Asynchronous);
                await to.ConnectAsync(5_000, _over.Token);
                lock (_gate)
                {
                    (_app, _to) = (app, to);
                }

                await Task.WhenAny(app.CopyToAsync(to), to.CopyToAsync(app));
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or TimeoutException)
            {
                // cut
            }
        }
    }
}
