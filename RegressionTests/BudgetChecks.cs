using CSiBridge.Mcp;

internal static class BudgetChecks
{
    // Each test runs one gateway timer and advances monotonic time inside the worker.
    sealed class Clock : TimeProvider, ITimer
    {
        long seconds;
        double deadline;
        Action? expire;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => seconds;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            expire = () => callback(state);
            Change(dueTime, period);
            return this;
        }
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            deadline = seconds + dueTime.TotalSeconds;
            return true;
        }
        public void Advance(int delta)
        {
            seconds += delta;
            if (seconds >= deadline) expire?.Invoke();
        }
        public void Dispose() => expire = null;
        public ValueTask DisposeAsync() { Dispose(); return default; }
    }

    internal static async Task Run()
    {
        if (ConfigurationDoctor.Warning(1800, 600) == null || ConfigurationDoctor.Warning(0, 600) == null ||
            ConfigurationDoctor.Warning(1800, 2100) != null || ConfigurationDoctor.Warning(1800, null) != null)
            throw new Exception("Incorrect client timeout warning");
        static bool Warn(double left, int pending, int completed = 0, double elapsed = 0) =>
            BridgeBatches.BudgetWarning(TimeSpan.FromSeconds(left), 300, pending, completed,
                TimeSpan.FromSeconds(elapsed)) != null;
        if (Warn(1799, 6) || Warn(1680, 5, 1, 60) || Warn(500, 2, 2, 400) || Warn(1, 0) ||
            !Warn(300, 1) || !Warn(299, 6) || !Warn(1000, 5, 1, 200) || !Warn(450, 2, 2, 500))
            throw new Exception("Incorrect bridge forecast or native deadline warning");
        var clock = new Clock();
        var remaining = await StaExecutor.WithDeadlineAsync(() =>
        {
            for (int i = 1; i <= 4; i++)
            {
                var start = clock.GetTimestamp();
                clock.Advance(200);
                BridgeBatches.CheckBatchDeadline(i, clock.GetElapsedTime(start), 300);
                StaExecutor.Token.ThrowIfCancellationRequested();
            }
            return Task.FromResult(StaExecutor.Deadline!.Remaining.TotalSeconds);
        }, TimeSpan.FromSeconds(1800), clock: clock);
        if (remaining != 1000) throw new Exception("Wrong remaining gateway budget");

        try
        {
            await StaExecutor.WithDeadlineAsync(() =>
            {
                for (int i = 1; i <= 10; i++)
                {
                    var start = clock.GetTimestamp();
                    clock.Advance(200);
                    BridgeBatches.CheckBatchDeadline(i, clock.GetElapsedTime(start), 300);
                    StaExecutor.Token.ThrowIfCancellationRequested();
                }
                return Task.FromResult(true);
            }, TimeSpan.FromSeconds(1800), clock: clock);
            throw new Exception("Gateway budget was reset between batches");
        }
        catch (TimeoutException ex) when (ex.Message.StartsWith("Deadline")) { }

        foreach (var gateway in new[] { 300, 1800 })
        {
            try
            {
                await StaExecutor.WithDeadlineAsync(() =>
                {
                    var start = clock.GetTimestamp();
                    clock.Advance(301);
                    StaExecutor.Token.ThrowIfCancellationRequested();
                    BridgeBatches.CheckBatchDeadline(1, clock.GetElapsedTime(start), 300);
                    return Task.FromResult(true);
                }, TimeSpan.FromSeconds(gateway), clock: clock);
                throw new Exception("Missed deadline");
            }
            catch (TimeoutException ex) when (ex.Message.StartsWith(gateway == 300 ? "Deadline" : "Batch")) { }
        }
        Console.WriteLine("Gateway and native batch budget checks passed.");
    }
}
