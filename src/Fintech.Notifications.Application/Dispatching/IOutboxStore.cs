using Fintech.Notifications.Domain;

namespace Fintech.Notifications.Application.Dispatching;

public interface IOutboxStore
{
    Task<OutboxLease?> ClaimAsync(string owner, string providerMode, TimeSpan leaseDuration, CancellationToken cancellationToken);
    Task<DispatchWork?> StartAsync(OutboxLease lease, CancellationToken cancellationToken);
    Task<bool> CompleteAsync(OutboxLease lease, DispatchCompletion completion, CancellationToken cancellationToken);
    Task<int> RecoverExpiredAsync(string providerMode, CancellationToken cancellationToken);
}

public sealed record OutboxLease(Guid Id, Guid NotificationId, Guid Token, int AttemptNumber, double LeaseSeconds);
public sealed record DispatchWork(OutboxLease Lease, Notification Notification);
public sealed record DispatchCompletion(NotificationStatus Status, SmsResult Result, TimeSpan? RetryDelay = null);
public sealed record DispatchRunResult(bool Claimed, Guid? NotificationId = null, string? Status = null, bool Persisted = false);
