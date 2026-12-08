using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TransLogWebApp.Data;

namespace TransLogWebApp.Places;

/// <summary>Resolves only media GPS fixes (Capture and EXIF). Polled tracking fixes are deliberately excluded.</summary>
public sealed class AddressFiller(AppDbContext db, AddressResolver resolver)
{
    public const int MaxTries = 5;
    private static readonly TimeSpan[] RetryWaits = [TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2), TimeSpan.FromHours(12)];

    public async Task<int> RetryAllAsync(CancellationToken ct = default)
    {
        var rows = await db.GpsFixAddresses
            .Where(a => a.Status == GpsAddressStatus.Failed || a.Tries >= MaxTries)
            .ToListAsync(ct);
        foreach (var row in rows)
        {
            row.Status = GpsAddressStatus.Pending;
            row.Tries = 0;
            row.NextAttemptAt = null;
            row.LastError = null;
        }
        await db.SaveChangesAsync(ct);
        return rows.Count;
    }

    public async Task<int> FillAsync(int max, CancellationToken ct)
    {
        if (!resolver.AnyOn) return 0;
        var now = DateTime.UtcNow;
        var fixes = await db.GpsFixes.AsNoTracking()
            .Where(g => (g.Source == GpsSource.Capture || g.Source == GpsSource.Exif) && g.MediaId != null
                && !db.GpsFixAddresses.Any(a => a.GpsFixId == g.Id &&
                    (a.Status == GpsAddressStatus.Found || a.Status == GpsAddressStatus.NothingHere || a.Tries >= MaxTries ||
                     (a.Status == GpsAddressStatus.Failed && a.NextAttemptAt > now))))
            .OrderBy(g => g.Id).Take(Math.Clamp(max, 1, 100)).ToListAsync(ct);

        var done = 0;
        foreach (var fix in fixes)
        {
            ct.ThrowIfCancellationRequested();
            // A row already marked as a terminal result is never looked up again. Failed rows are eligible only when due.
            var existing = await db.GpsFixAddresses.SingleOrDefaultAsync(a => a.GpsFixId == fix.Id, ct);
            if (existing is not null && (existing.Status is GpsAddressStatus.Found or GpsAddressStatus.NothingHere || existing.Tries >= MaxTries || existing.NextAttemptAt > now))
                continue;

            var tries = (existing?.Tries ?? 0) + 1;
            var result = await resolver.ResolveAsync((decimal)fix.Lat, (decimal)fix.Lng, ct);
            var at = DateTime.UtcNow;
            if (existing is null)
            {
                existing = new GpsFixAddress { GpsFixId = fix.Id };
                db.GpsFixAddresses.Add(existing);
            }
            existing.Tries = tries;
            existing.LastAttemptAt = at;
            existing.Address = result.Status == LookupStatus.Found ? result.Address : null;
            existing.Source = result.Status == LookupStatus.Found ? result.Source : AddressSource.None;
            existing.Approximate = result.Approximate;
            existing.LastError = result.Status == LookupStatus.Failed ? result.Trail : null;
            existing.Status = result.Status switch
            {
                LookupStatus.Found => GpsAddressStatus.Found,
                LookupStatus.NothingHere => GpsAddressStatus.NothingHere,
                _ => GpsAddressStatus.Failed
            };
            existing.NextAttemptAt = result.Status == LookupStatus.Failed && tries < MaxTries
                ? at + RetryWaits[Math.Clamp(tries - 1, 0, RetryWaits.Length - 1)] : null;
            await db.SaveChangesAsync(ct);
            if (result.Outcome is AddressOutcome outcome)
            {
                var audit = new AddressLookupLog { At = at, GpsFixId = fix.Id, CompanyId = fix.CompanyId, Latitude = (decimal)fix.Lat, Longitude = (decimal)fix.Lng, Outcome = outcome, Address = result.Address, Trail = result.Trail, Ms = result.Ms, Attempt = tries };
                db.AddressLookupLogs.Add(audit);
                await db.SaveChangesAsync(ct);
                // Keep a rolling history of the newest 1,000 attempts, as in the original SysAdmin tool.
                if (audit.Id % 100 == 0)
                    await db.AddressLookupLogs.Where(x => x.Id < db.AddressLookupLogs.OrderByDescending(y => y.Id).Skip(999).Select(y => y.Id).FirstOrDefault()).ExecuteDeleteAsync(ct);
            }
            done++;
        }
        return done;
    }
}

/// <summary>Background worker; uploads never wait for reverse geocoding.</summary>
public sealed class AddressWorker(IServiceScopeFactory scopes, IConfiguration config, ILogger<AddressWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Clamp(config.GetValue("Address:WorkerIntervalSeconds", 60), 15, 3600));
        await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var filler = scope.ServiceProvider.GetRequiredService<AddressFiller>();
                var count = await filler.FillAsync(config.GetValue("Address:BatchSize", 20), stoppingToken);
                if (count > 0) log.LogInformation("Resolved addresses for {Count} media GPS fixes.", count);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogError(ex, "Media GPS address worker failed."); }
            await Task.Delay(interval, stoppingToken);
        }
    }
}
