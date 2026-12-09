namespace TransLogWebApp.Timeline;

/// <summary>Part 8a: what the timeline worker is doing, kept in memory. The AI worker wakes it after each photo.</summary>
public sealed class TimelineState
{
    private readonly SemaphoreSlim _wake = new(0, 1);

    /// <summary>UTC, when the worker last looked.</summary>
    public DateTime? LastLookAt { get; set; }

    /// <summary>Items put on the timeline in the last look.</summary>
    public int LastLookItems { get; set; }

    /// <summary>The last error, cleared by a good look.</summary>
    public string? LastError { get; set; }

    /// <summary>Part 8b: what the timeline is waiting for (the AI off, paused or failing), or null.</summary>
    public string? Waiting { get; set; }

    /// <summary>Part 8b: failed event.match tries per media item (in memory; a restart starts again from 0).</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<long, int> MatchTries { get; } = new();

    public void Wake()
    {
        try
        {
            if (_wake.CurrentCount == 0)
                _wake.Release();
        }
        catch (SemaphoreFullException)
        {
        }
    }

    public async Task WaitAsync(TimeSpan max, CancellationToken ct) => await _wake.WaitAsync(max, ct);
}

/// <summary>
/// Part 8a: the timeline worker. Looks every 30 seconds, or at once when woken, and puts analysed items on their
/// vehicle's timeline. Server setting Timeline:Worker = false stops it.
/// </summary>
public sealed class TimelineWorker(IServiceScopeFactory scopes, TimelineState state, IConfiguration config, ILogger<TimelineWorker> log) : BackgroundService
{
    public static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!config.GetValue("Timeline:Worker", true))
            return;

        // Let the site finish starting (migrations, seed) first.
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(60), stop);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!stop.IsCancellationRequested)
        {
            var more = false;
            try
            {
                state.LastLookAt = DateTime.UtcNow;
                using var scope = scopes.CreateScope();
                var builder = scope.ServiceProvider.GetRequiredService<TimelineBuilder>();
                var done = await builder.RunAsync(stop);
                state.LastLookItems = done;
                state.LastError = builder.LastError;
                state.Waiting = builder.Waiting;
                more = done >= TimelineBuilder.PerLook;

                // Part 9a: company checks on the events that changed.
                var checker = scope.ServiceProvider.GetRequiredService<EventChecker>();
                if (await checker.RunAsync(stop) >= EventChecker.PerLook)
                    more = true;
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                state.LastError = ex.Message;
                log.LogError(ex, "The timeline worker failed; it tries again shortly.");
            }

            if (more)
                continue;
            try
            {
                await state.WaitAsync(LookEvery, stop);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
