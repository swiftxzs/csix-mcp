using System.Collections.Concurrent;

namespace CSiBridge.Mcp;

/// <summary>
/// Single dedicated STA thread that owns every CSiBridge COM object,
/// with non-hanging timeout support so a blocked COM call never freezes stdio.
/// </summary>
public sealed class StaExecutor : IDisposable
{
    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _thread;

    public StaExecutor()
    {
        _thread = new Thread(RunLoop)
        {
            Name = "csi-bridge-com-sta",
            IsBackground = true
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    private void RunLoop()
    {
        foreach (var work in _queue.GetConsumingEnumerable())
        {
            work();
        }
    }

    public Task<T> RunAsync<T>(Func<T> func, TimeSpan? timeout = null)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Add(() =>
        {
            try
            {
                tcs.SetResult(func());
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });

        if (timeout is null || timeout.Value <= TimeSpan.Zero)
            return tcs.Task;

        return WithTimeoutAsync(tcs.Task, timeout.Value);
    }

    private static async Task<T> WithTimeoutAsync<T>(Task<T> task, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource();
        var delay = Task.Delay(timeout, cts.Token);
        var winner = await Task.WhenAny(task, delay);
        if (winner == task)
        {
            cts.Cancel();
            return await task;
        }

        throw new TimeoutException(
            $"CSiBridge COM call timed out after {(int)timeout.TotalSeconds}s. " +
            "Check whether CSiBridge is displaying a modal dialog or still running a long analysis.");
    }

    public T Run<T>(Func<T> func) => RunAsync(func).GetAwaiter().GetResult();

    public void Dispose()
    {
        _queue.CompleteAdding();
    }
}
