namespace TransLogWebApp.Ai;

/// <summary>
/// Part 7a1: keeps the rand per US dollar rate current. Looks every 6 hours while the site is awake; ExchangeRates.DailyAsync
/// only saves once a day, when the switch "Update the rate every day" is on. Server setting Ai:DailyRate = false turns
/// this off completely. Never stops the site: errors are logged and it tries again next time.
/// </summary>
public sealed class RateUpdater(IServiceScopeFactory scopes, IConfiguration config, ILogger<RateUpdater> log) : BackgroundService
{
    public static readonly TimeSpan LookEvery = TimeSpan.FromHours(6);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!config.GetValue("Ai:DailyRate", true))
            return;

        // Let the site finish starting (migrations, seed) first.
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), stop);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var rates = scope.ServiceProvider.GetRequiredService<ExchangeRates>();
                var result = await rates.DailyAsync(stop);
                log.LogInformation("Daily exchange rate: {Result}", result);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Daily exchange rate update failed.");
            }

            try
            {
                await Task.Delay(LookEvery, stop);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
