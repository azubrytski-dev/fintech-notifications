using Fintech.Notifications.Application.Dispatching;

namespace Fintech.Notifications.Api.Dispatching;

public sealed class DispatcherWorker(DispatchService dispatcher, DispatcherOptions options, ILogger<DispatcherWorker> logger) : BackgroundService
{
    private readonly string owner = $"{Environment.MachineName}:{Guid.NewGuid():N}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var result = await dispatcher.RunOnceAsync(owner, stoppingToken);
                if (result.NotificationId.HasValue && result.Status is not null)
                {
                    logger.LogInformation("Notification {NotificationId} reached {Status}; persisted {Persisted}; worker {Owner}",
                        result.NotificationId, result.Status, result.Persisted, owner);
                }

                if (result.Claimed)
                {
                    continue;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError("Dispatcher iteration failed with {ErrorType}; worker {Owner}", exception.GetType().Name, owner);
            }

            try
            {
                await Task.Delay(options.PollDelayMilliseconds, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
