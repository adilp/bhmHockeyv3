namespace BHMHockey.Api.Services.Background;

/// <summary>
/// Sends the personal game reminders that are due (IGameReminderService). Runs every
/// 5 minutes, so a reminder goes out within 5 minutes of the person's chosen time.
/// </summary>
public class GameReminderBackgroundService : BackgroundService
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(5);
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<GameReminderBackgroundService> _logger;

    public GameReminderBackgroundService(IServiceProvider serviceProvider, ILogger<GameReminderBackgroundService> logger)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Game reminder background service started. Checking every {Interval} minutes.", CheckInterval.TotalMinutes);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _serviceProvider.CreateScope();
                await scope.ServiceProvider.GetRequiredService<IGameReminderService>().SendDueAsync(DateTime.UtcNow);
            }
            catch (Exception ex)
            {
                // keep the service running
                _logger.LogError(ex, "Error sending game reminders");
            }

            try
            {
                await Task.Delay(CheckInterval, stoppingToken);
            }
            catch (TaskCanceledException)
            {
                break;
            }
        }
        _logger.LogInformation("Game reminder background service stopped");
    }
}
