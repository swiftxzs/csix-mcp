using System.Collections.Concurrent;

namespace CSiBridge.Mcp;

/// <summary>
/// Single dedicated STA thread that owns every CSiBridge COM object.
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

    public Task<T> RunAsync<T>(Func<T> func)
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
        return tcs.Task;
    }

    public T Run<T>(Func<T> func) => RunAsync(func).GetAwaiter().GetResult();

    public void Dispose()
    {
        _queue.CompleteAdding();
    }
}
