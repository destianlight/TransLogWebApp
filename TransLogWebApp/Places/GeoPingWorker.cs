using System.Diagnostics;
using Microsoft.Extensions.Options;

namespace TransLogWebApp.Places;

/// **Summary:**

/// Keeps TransLog Geo from going idle. First call is 20 seconds after this app starts, then every 5 minutes.
/// Calls Address:GeoUrl only (no path added, no API key). A failure is logged and the next ping still runs.
/// 
public sealed class GeoPingWorker(IHttpClientFactory http, IOptionsMonitor<AddressOptions> options, ILogger<GeoPingWorker> log)
    : BackgroundService
{
    private int pings;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var first = TimeSpan.FromSeconds(Math.Clamp(options.CurrentValue.PingAfterSeconds, 0, 300));
        if (first > TimeSpan.Zero)
            await Task.Delay(first, stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            await PingAsync(stoppingToken);
            var minutes = Math.Clamp(options.CurrentValue.PingIntervalMinutes, 1, 60);
            await Task.Delay(TimeSpan.FromMinutes(minutes), stoppingToken);
        }
    }

    private async Task PingAsync(CancellationToken ct)
    {
        var o = options.CurrentValue;
        var url = o.GeoUrl?.Trim();
        if (string.IsNullOrWhiteSpace(url))
            return;

        var watch = Stopwatch.StartNew();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(o.TimeoutSeconds, 1, 30)));
            using var client = http.CreateClient(AddressOptions.HttpName);
            using var response = await client.GetAsync(url, cts.Token);
            var ms = watch.ElapsedMilliseconds;
            if (!response.IsSuccessStatusCode)
            {
                log.LogWarning("TransLog Geo ping HTTP {Status} in {Ms} ms.", (int)response.StatusCode, ms);
                return;
            }
            if (Interlocked.Increment(ref pings) == 1)
                log.LogInformation("TransLog Geo answered HTTP {Status} in {Ms} ms.", (int)response.StatusCode, ms);
            else
                log.LogDebug("TransLog Geo ping HTTP {Status} in {Ms} ms.", (int)response.StatusCode, ms);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            log.LogWarning(ex, "TransLog Geo ping failed after {Ms} ms.", watch.ElapsedMilliseconds);
        }
    }
}
