using Pontuei.Api.Commons;
using Pontuei.Api.Interfaces.Jobs;
using Pontuei.Api.Interfaces.Services;

namespace Pontuei.Api.Jobs;

public class OverdueTransactionHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<OverdueTransactionHostedService> _logger;

    private static readonly TimeOnly DefaultTargetTime = new TimeOnly(12, 0);

    public OverdueTransactionHostedService(
        IServiceScopeFactory scopeFactory,
        ILogger<OverdueTransactionHostedService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("[OverdueHostedService] Started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            TimeOnly targetTime = await ReadTargetTimeFromDbAsync();

            TimeSpan delay = CalculateDelayUntilNextRun(targetTime);

            _logger.LogInformation(
                "[OverdueHostedService] Next run at {TargetTime} (Brasília). Waiting {Delay:hh\\:mm\\:ss}.",
                targetTime, delay);

            await Task.Delay(delay, stoppingToken);

            if (stoppingToken.IsCancellationRequested) break;

            await RunJobAsync(stoppingToken);
        }
    }

    private async Task<TimeOnly> ReadTargetTimeFromDbAsync()
    {
        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            IConfigurationService configurationService = scope.ServiceProvider.GetRequiredService<IConfigurationService>();

            TimeOnly time = await configurationService.GetNotificationTimeAsync();

            return time;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[OverdueHostedService] Failed to read notification_time from DB. Using default {Default}.", DefaultTargetTime);
        }

        return DefaultTargetTime;
    }

    private async Task RunJobAsync(CancellationToken stoppingToken)
    {
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        IOverdueTransactionJob job = scope.ServiceProvider.GetRequiredService<IOverdueTransactionJob>();

        try
        {
            await job.ExecuteAsync(stoppingToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[OverdueHostedService] Unhandled exception during job execution.");
        }

        // Receipt retention runs on the same daily schedule; its failure never affects the overdue check.
        await using AsyncServiceScope retentionScope = _scopeFactory.CreateAsyncScope();
        IMediaRetentionJob retentionJob = retentionScope.ServiceProvider.GetRequiredService<IMediaRetentionJob>();

        try
        {
            await retentionJob.ExecuteAsync(stoppingToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[OverdueHostedService] Unhandled exception during the receipt retention job.");
        }
    }

    private static TimeSpan CalculateDelayUntilNextRun(TimeOnly targetTime)
    {
        TimeZoneInfo tz = BrazilTime.TimeZone;

        DateTime nowBrazil = BrazilTime.Now;
        DateTime nextRunBrazil = nowBrazil.Date.Add(targetTime.ToTimeSpan());

        if (nowBrazil >= nextRunBrazil)
            nextRunBrazil = nextRunBrazil.AddDays(1);

        DateTime nextRunUtc = TimeZoneInfo.ConvertTimeToUtc(nextRunBrazil, tz);
        return nextRunUtc - DateTime.UtcNow;
    }
}