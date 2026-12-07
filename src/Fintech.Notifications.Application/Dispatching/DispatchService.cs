using System.Data.Common;
using Fintech.Notifications.Domain;

namespace Fintech.Notifications.Application.Dispatching;

public sealed class DispatchService(IOutboxStore store, ISmsGateway gateway, DispatcherOptions options)
{
    public async Task<DispatchRunResult> RunOnceAsync(string owner, CancellationToken cancellationToken = default)
    {
        await store.RecoverExpiredAsync(gateway.ProviderMode, cancellationToken);
        var lease = await store.ClaimAsync(owner, gateway.ProviderMode, TimeSpan.FromSeconds(options.LeaseSeconds), cancellationToken);
        if (lease is null)
        {
            return new DispatchRunResult(false);
        }

        var work = await store.StartAsync(lease, cancellationToken);
        if (work is null)
        {
            return new DispatchRunResult(true, lease.NotificationId);
        }

        SmsResult result;
        using (var sendCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            sendCancellation.CancelAfter(TimeSpan.FromSeconds(options.SendTimeoutSeconds));
            try
            {
                sendCancellation.Token.ThrowIfCancellationRequested();
                var message = new SmsMessage(work.Notification.Id, lease.AttemptNumber,
                    work.Notification.Snapshot.Recipient, work.Notification.Snapshot.Body);
                result = await gateway.SendAsync(message, sendCancellation.Token).WaitAsync(sendCancellation.Token)
                    ?? SmsResult.Unknown("InvalidGatewayResponse");
            }
            catch (OperationCanceledException)
            {
                result = SmsResult.Unknown(cancellationToken.IsCancellationRequested ? "DispatchCancelled" : "GatewayTimeout");
            }
            catch (Exception)
            {
                result = SmsResult.Unknown("GatewayError");
            }
        }

        TimeSpan? retryDelay = null;
        switch (result.Outcome)
        {
            case SmsOutcome.Accepted:
                work.Notification.MarkSubmitted();
                break;
            case SmsOutcome.RetryableFailure when lease.AttemptNumber < options.MaxAttempts:
                work.Notification.ScheduleRetry();
                retryDelay = options.RetryDelay(lease.AttemptNumber, result.RetryAfter);
                break;
            case SmsOutcome.PermanentFailure or SmsOutcome.RetryableFailure:
                work.Notification.MarkFailed();
                break;
            default:
                work.Notification.MarkOutcomeUnknown();
                break;
        }

        var completion = new DispatchCompletion(work.Notification.Status, result, retryDelay);
        using var persistenceCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                var persisted = await store.CompleteAsync(lease, completion, persistenceCancellation.Token);
                return new DispatchRunResult(true, lease.NotificationId, completion.Status.ToString(), persisted);
            }
            catch (Exception exception) when (exception is DbException or TimeoutException or OperationCanceledException)
            {
                if (attempt == 2 || persistenceCancellation.IsCancellationRequested)
                {
                    break;
                }

                try
                {
                    await Task.Delay(250, persistenceCancellation.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        return new DispatchRunResult(true, lease.NotificationId, completion.Status.ToString());
    }
}
