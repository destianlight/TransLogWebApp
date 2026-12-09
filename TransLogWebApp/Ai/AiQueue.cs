using System.Globalization;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;

namespace TransLogWebApp.Ai;

/// <summary>
/// Part 7a3: what the AI worker is doing, kept in memory (a restart simply starts fresh). A provider failure pauses the
/// whole queue (1, 5, 15, 60 minutes, then every hour) instead of failing photo after photo; the first good answer
/// clears the pause. An upload wakes the worker at once.
/// </summary>
public sealed class AiQueueState
{
    public static readonly TimeSpan[] PauseSteps =
        [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(60)];

    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly object _lock = new();

    /// <summary>UTC. While in the future, no photo is sent to the AI.</summary>
    public DateTime? PausedUntil { get; private set; }

    public string? PauseReason { get; private set; }

    /// <summary>How many pauses in a row (picks the next wait).</summary>
    public int PauseCount { get; private set; }

    /// <summary>The media item being analysed right now.</summary>
    public long? BusyMediaId { get; set; }

    /// <summary>UTC, when the worker last looked at the queue.</summary>
    public DateTime? LastLookAt { get; set; }

    public bool IsPaused => PausedUntil is DateTime until && until > DateTime.UtcNow;

    /// <summary>Wakes the worker now (after an upload, "Run again", "Resume").</summary>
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

    /// <summary>Waits until woken or the time is up.</summary>
    public async Task WaitAsync(TimeSpan max, CancellationToken ct) => await _wake.WaitAsync(max, ct);

    public void Pause(string? reason)
    {
        lock (_lock)
        {
            var wait = PauseSteps[Math.Min(PauseCount, PauseSteps.Length - 1)];
            PauseCount++;
            PausedUntil = DateTime.UtcNow + wait;
            PauseReason = reason ?? "The AI provider did not answer.";
        }
    }

    /// <summary>The provider answered: no pause.</summary>
    public void ProviderOk()
    {
        lock (_lock)
        {
            PauseCount = 0;
            PausedUntil = null;
            PauseReason = null;
        }
    }

    /// <summary>"Resume now" on the queue page.</summary>
    public void Resume()
    {
        lock (_lock)
        {
            PausedUntil = null;
        }
        Wake();
    }
}

/// <summary>
/// Part 7a3: the AI queue. Photos uploaded while the AI is on get a MediaJob; the worker takes them one at a time,
/// oldest capture first. A failure that is the photo's own fault (bad answer, error) is tried again later, up to
/// MaxTries; a refused photo fails at once; a provider failure pauses the queue and costs the photo nothing.
/// </summary>
public class AiQueue(AppDbContext db, PhotoJob photos, AiQueueState state, TransLogWebApp.Timeline.TimelineState timeline, ILogger<AiQueue> log)
{
    /// <summary>"true" = the AI looks at new photos.</summary>
    public const string EnabledKey = "Ai.Enabled";

    /// <summary>UTC, when the AI was last switched on: only photos uploaded from then are queued by themselves.</summary>
    public const string StartAtKey = "Ai.StartAt";

    /// <summary>Tries that fail for the photo's own reasons before it is given up.</summary>
    public const int MaxTries = 5;

    /// <summary>A Running job older than this was cut off (site restart) and goes back to Waiting.</summary>
    public static readonly TimeSpan StuckAfter = TimeSpan.FromMinutes(15);

    /// <summary>Most photos queued by one "Queue older photos".</summary>
    public const int MaxQueueOlder = 5000;

    public async Task<bool> IsOnAsync() =>
        string.Equals(await db.GetSettingAsync(EnabledKey), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>UTC, or null when the AI was never switched on.</summary>
    public async Task<DateTime?> StartAtAsync() =>
        DateTime.TryParse(await db.GetSettingAsync(StartAtKey), CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t) ? t : null;

    /// <summary>Switches the AI on or off. Switching on starts the clock: photos uploaded from now are queued.</summary>
    public async Task SetOnAsync(bool on)
    {
        var wasOn = await IsOnAsync();
        await db.SetSettingAsync(EnabledKey, on ? "true" : "false", "The AI looks at new photos (AI queue page).");
        if (on && !wasOn)
            await db.SetSettingAsync(StartAtKey, DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                "When the AI was last switched on (UTC); photos uploaded from then are queued.");
        await db.SaveChangesAsync();
        if (on)
            state.Wake();
    }

    /// <summary>Adds a job for every photo uploaded since the AI was switched on that has none yet.</summary>
    public async Task<int> FeedAsync(CancellationToken ct)
    {
        if (await StartAtAsync() is not DateTime start)
            return 0;
        return await AddJobsAsync(start, null, 200, ct);
    }

    /// <summary>"Queue older photos": a job for every photo uploaded since that time (one company or all) that has none.</summary>
    public async Task<int> QueueOlderAsync(DateTime fromUtc, int? companyId, CancellationToken ct)
    {
        var count = await AddJobsAsync(fromUtc, companyId, MaxQueueOlder, ct);
        if (count > 0)
            state.Wake();
        return count;
    }

    private async Task<int> AddJobsAsync(DateTime fromUtc, int? companyId, int max, CancellationToken ct)
    {
        var q = db.Media.AsNoTracking()
            .Where(m => m.Kind == MediaKind.Photo && m.FilePath != null && m.UploadedAt >= fromUtc &&
                        !db.MediaJobs.Any(j => j.MediaId == m.Id && j.JobType == MediaJobType.Analyse));
        if (companyId is int cid)
            q = q.Where(m => m.CompanyId == cid);
        var items = await q.OrderBy(m => m.Id).Take(max)
            .Select(m => new { m.Id, m.CompanyId, m.CapturedAt })
            .ToListAsync(ct);
        if (items.Count == 0)
            return 0;

        var now = DateTime.UtcNow;
        foreach (var m in items)
        {
            db.MediaJobs.Add(new MediaJob
            {
                MediaId = m.Id,
                JobType = MediaJobType.Analyse,
                State = MediaJobState.Waiting,
                CompanyId = m.CompanyId,
                CapturedAt = m.CapturedAt,
                CreatedAt = now,
            });
        }
        try
        {
            await db.SaveChangesAsync(ct);
            return items.Count;
        }
        catch (DbUpdateException)
        {
            // Another request queued some of them at the same moment; the next look picks up the rest.
            db.ChangeTracker.Clear();
            return 0;
        }
    }

    /// <summary>Jobs left Running by a restart go back to Waiting (without costing a try).</summary>
    public Task<int> UnstickAsync(TimeSpan olderThan, CancellationToken ct)
    {
        var before = DateTime.UtcNow - olderThan;
        return db.MediaJobs
            .Where(j => j.State == MediaJobState.Running && (j.StartedAt == null || j.StartedAt < before))
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.State, MediaJobState.Waiting), ct);
    }

    /// <summary>
    /// Does the next due job. False when there was none or the queue had to pause (the worker then waits).
    /// </summary>
    public async Task<bool> RunNextAsync(CancellationToken ct)
    {
        if (state.IsPaused)
            return false;
        var now = DateTime.UtcNow;
        var job = await db.MediaJobs
            .Where(j => j.JobType == MediaJobType.Analyse && j.State == MediaJobState.Waiting &&
                        (j.NextTryAt == null || j.NextTryAt <= now))
            .OrderBy(j => j.CapturedAt).ThenBy(j => j.Id)
            .FirstOrDefaultAsync(ct);
        if (job is null)
            return false;

        var jobId = job.Id;
        job.State = MediaJobState.Running;
        job.StartedAt = now;
        await db.SaveChangesAsync(ct);

        JobOutcome outcome;
        state.BusyMediaId = job.MediaId;
        try
        {
            outcome = await photos.RunAsync(job.MediaId, job.ForceDocType, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The site is stopping: put it back, it was not the photo's fault.
            db.ChangeTracker.Clear();
            await db.MediaJobs.Where(j => j.Id == jobId)
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.State, MediaJobState.Waiting), CancellationToken.None);
            throw;
        }
        catch (Exception ex)
        {
            log.LogError(ex, "AI analysis of media {Media} failed.", job.MediaId);
            outcome = new JobOutcome(JobOutcomeKind.OwnFault, "Error: " + ex.Message);
        }
        finally
        {
            state.BusyMediaId = null;
        }

        // The photo's save may have failed half-way; start clean before writing the job's state.
        db.ChangeTracker.Clear();
        job = await db.MediaJobs.FirstAsync(j => j.Id == jobId, CancellationToken.None);
        now = DateTime.UtcNow;
        var keepGoing = true;
        switch (outcome.Kind)
        {
            case JobOutcomeKind.Done:
                job.State = MediaJobState.Done;
                job.ForceDocType = null; // part 10b: the forced type was used once
                job.FinishedAt = now;
                job.NextTryAt = null;
                job.LastError = null;
                state.ProviderOk();
                break;

            case JobOutcomeKind.Later:
                // Waiting for something else first (the address): no try used.
                job.State = MediaJobState.Waiting;
                job.NextTryAt = now + (outcome.Wait ?? TimeSpan.FromMinutes(1));
                break;

            case JobOutcomeKind.Provider:
                job.State = MediaJobState.Waiting;
                job.NextTryAt = null;
                job.LastError = Cut(outcome.Error);
                state.Pause(outcome.Error);
                keepGoing = false;
                log.LogWarning("AI queue paused until {Until}: {Reason}", state.PausedUntil, outcome.Error);
                break;

            case JobOutcomeKind.Refused:
                job.Tries++;
                job.State = MediaJobState.Failed;
                job.FinishedAt = now;
                job.LastError = Cut(outcome.Error);
                state.ProviderOk();
                break;

            case JobOutcomeKind.Gone:
                job.State = MediaJobState.Skipped;
                job.FinishedAt = now;
                job.LastError = Cut(outcome.Error);
                break;

            default: // OwnFault: try again later, give up after MaxTries
                job.Tries++;
                job.LastError = Cut(outcome.Error);
                if (job.Tries >= MaxTries)
                {
                    job.State = MediaJobState.Failed;
                    job.FinishedAt = now;
                }
                else
                {
                    job.State = MediaJobState.Waiting;
                    job.NextTryAt = now + TimeSpan.FromMinutes(10 * job.Tries);
                }
                break;
        }
        await db.SaveChangesAsync(CancellationToken.None);

        // Part 8a: a finished photo (done, failed or skipped) may let the timeline place this vehicle's next items.
        if (job.State != MediaJobState.Waiting)
            timeline.Wake();

        if (job.State == MediaJobState.Failed)
            await db.Media.Where(m => m.Id == job.MediaId && m.Status == MediaStatus.New)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, MediaStatus.Failed), CancellationToken.None);
        return keepGoing;
    }

    /// <summary>"Run again": back in the queue with all its tries (also for a done photo: a new analysis replaces the current one).</summary>
    public async Task<int> RunAgainAsync(IEnumerable<long> jobIds)
    {
        var ids = jobIds.ToList();
        var count = await db.MediaJobs.Where(j => ids.Contains(j.Id) && j.State != MediaJobState.Running)
            .ExecuteUpdateAsync(s => s
                .SetProperty(j => j.State, MediaJobState.Waiting)
                .SetProperty(j => j.Tries, 0)
                .SetProperty(j => j.NextTryAt, (DateTime?)null)
                .SetProperty(j => j.FinishedAt, (DateTime?)null)
                .SetProperty(j => j.LastError, (string?)null));
        if (count > 0)
            state.Wake();
        return count;
    }

    private static string? Cut(string? text) => text is null || text.Length <= MediaJob.MaxError ? text : text[..MediaJob.MaxError];
}

/// <summary>Part 7a3: the background worker. Looks every 30 seconds, or at once when woken; one photo at a time.</summary>
public sealed class AiWorker(IServiceScopeFactory scopes, AiQueueState state, IConfiguration config, ILogger<AiWorker> log) : BackgroundService
{
    public static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(30);

    /// <summary>Photos done in one look before the queue is fed again.</summary>
    private const int PerLook = 20;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        // Server setting Ai:Worker = false stops the worker completely (for example on a test copy of the site).
        if (!config.GetValue("Ai:Worker", true))
            return;

        // Let the site finish starting (migrations, seed) first.
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(45), stop);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        var first = true;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await LookAsync(first, stop);
                first = false;
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                log.LogError(ex, "The AI worker failed; it tries again shortly.");
            }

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

    private async Task LookAsync(bool first, CancellationToken stop)
    {
        state.LastLookAt = DateTime.UtcNow;
        using (var scope = scopes.CreateScope())
        {
            var queue = scope.ServiceProvider.GetRequiredService<AiQueue>();
            // After a restart nothing is really running: everything marked Running goes back.
            await queue.UnstickAsync(first ? TimeSpan.Zero : AiQueue.StuckAfter, stop);
            if (!await queue.IsOnAsync())
                return;
            await queue.FeedAsync(stop);
        }

        var done = 0;
        while (done < PerLook && !stop.IsCancellationRequested)
        {
            // A fresh scope (and database context) per photo.
            using var scope = scopes.CreateScope();
            var queue = scope.ServiceProvider.GetRequiredService<AiQueue>();
            if (!await queue.IsOnAsync() || !await queue.RunNextAsync(stop))
                break;
            done++;
        }

        // A full look means there is probably more: look again at once instead of waiting.
        if (done == PerLook)
            state.Wake();
    }
}
