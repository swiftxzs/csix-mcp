using System.Collections.Concurrent;

namespace CSiBridge.Mcp;

/// <summary>
/// Single dedicated STA thread that owns every CSiBridge COM object,
/// with non-hanging timeout support so a blocked COM call never freezes stdio.
/// </summary>
public sealed class StaExecutor : IDisposable
{
    private readonly BlockingCollection<Action> _queue = new(64);
    private long _started;
    internal int QueueLength => _queue.Count;
    internal long BusyMilliseconds
    {
        get
        {
            long start = Interlocked.Read(ref _started);
            return start == 0 ? 0 : Environment.TickCount64 - start;
        }
    }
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
            Interlocked.Exchange(ref _started, Environment.TickCount64);
            try { work(); }
            finally { Interlocked.Exchange(ref _started, 0); }
        }
    }

    // Carry the request deadline across async handlers and the dedicated STA queue.
    private static readonly AsyncLocal<CancellationToken> Current = new();
    internal static CancellationToken Token => Current.Value;

    internal static void Cleanup(Action restore)
    {
        var token = Current.Value;
        Current.Value = CancellationToken.None;
        try { restore(); }
        finally { Current.Value = token; }
    }

    [System.Runtime.InteropServices.DllImport("ole32.dll")]
    private static extern int CoEnableCallCancellation(nint reserved);
    [System.Runtime.InteropServices.DllImport("ole32.dll")]
    private static extern int CoDisableCallCancellation(nint reserved);
    [System.Runtime.InteropServices.DllImport("ole32.dll")]
    private static extern int CoCancelCall(uint threadId, uint timeout);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    internal sealed record Budget(TimeProvider Clock, long Start, TimeSpan Limit)
    {
        internal TimeSpan Elapsed => Clock.GetElapsedTime(Start);
        internal TimeSpan Remaining => TimeSpan.FromTicks(Math.Max(0, (Limit - Elapsed).Ticks));
    }
    private static readonly AsyncLocal<Budget?> ActiveBudget = new();
    internal static Budget? Deadline => ActiveBudget.Value;

    internal static async Task<T> WithDeadlineAsync<T>(Func<Task<T>> action, TimeSpan timeout,
        Action<Task>? onTimeout = null, TimeProvider? clock = null, CancellationToken external = default)
    {
        if (timeout <= TimeSpan.Zero && !external.CanBeCanceled) return await action();
        clock ??= TimeProvider.System;
        var budget = timeout > TimeSpan.Zero ? new Budget(clock, clock.GetTimestamp(), timeout) : null;
        using var timer = timeout > TimeSpan.Zero ? new CancellationTokenSource(timeout, clock) : new CancellationTokenSource();
        var source = external.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(Token, timer.Token, external)
            : CancellationTokenSource.CreateLinkedTokenSource(Token, timer.Token);
        var token = source.Token;
        var task = Task.Run(async () =>
        {
            ActiveBudget.Value = budget;
            Current.Value = token;
            token.ThrowIfCancellationRequested();
            return await action();
        }, token);
        try
        {
            return await task.WaitAsync(token);
        }
        catch (Exception) when (external.IsCancellationRequested)
        {
            onTimeout?.Invoke(task);
            throw new OperationCanceledException("Operation cancelled by client.", external);
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            onTimeout?.Invoke(task);
            throw new TimeoutException($"Deadline of {timeout.TotalSeconds}s exceeded. CSI may still finish an accepted call. Verify model state before retrying.");
        }
        finally
        {
            // A non-cooperative handler may still use its token after the caller has returned.
            if (task.IsCompleted)
            {
                _ = task.Exception;
                source.Dispose();
            }
            else
                _ = task.ContinueWith(t => { _ = t.Exception; source.Dispose(); }, TaskScheduler.Default);
        }
    }

    public Task<T> RunAsync<T>(Func<T> func, TimeSpan? timeout = null)
    {
        if (timeout > TimeSpan.Zero)
            return WithDeadlineAsync(() => RunAsync(func), timeout.Value);

        var token = Token;
        if (token.IsCancellationRequested) return Task.FromCanceled<T>(token);
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_queue.TryAdd(() =>
        {
            Current.Value = token;
            bool enabled = false;
            try
            {
                token.ThrowIfCancellationRequested();
                enabled = token.CanBeCanceled && CoEnableCallCancellation(0) >= 0;
                uint threadId = GetCurrentThreadId();
                // Dispose before taking the next item so a late callback cannot cancel it.
                using var registration = enabled ? token.Register(() => CoCancelCall(threadId, 0)) : default;
                token.ThrowIfCancellationRequested();
                var result = func();
                token.ThrowIfCancellationRequested();
                tcs.SetResult(result);
            }
            catch (Exception) when (token.IsCancellationRequested) { tcs.SetCanceled(token); }
            catch (Exception ex) { tcs.SetException(ex); }
            finally
            {
                if (enabled) CoDisableCallCancellation(0);
                Current.Value = default;
            }
        })) throw new CsiError("STA queue at capacity", CsiErrorCode.OPERATION_TIMEOUT);
        return tcs.Task;
    }

    public T Run<T>(Func<T> func) => RunAsync(func).GetAwaiter().GetResult();

    public void Dispose()
    {
        _queue.CompleteAdding();
    }
}
