namespace Fintech.Notifications.Application.Persistence;

public interface INotificationStore
{
    Task<CustomerCredit?> FindActiveCreditAsync(string creditNumber, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StoredTemplate>> ListActiveTemplatesAsync(CancellationToken cancellationToken = default);
    Task<StoredNotification?> FindNotificationAsync(Guid id, CancellationToken cancellationToken = default);
    Task<StoredNotification?> FindNotificationByKeyAsync(string idempotencyKey, CancellationToken cancellationToken = default);
    Task<StoredNotificationDetails?> GetNotificationDetailsAsync(Guid id, CancellationToken cancellationToken = default);
    Task<StoredNotification> EnqueueAsync(NotificationDraft draft, CancellationToken cancellationToken = default);
    Task<bool> SoftDeleteClientAsync(Guid systemId, CancellationToken cancellationToken = default);
}

public sealed record CustomerCredit(long CreditId, Guid SystemId, string Name, string PhoneNumber,
    string CreditNumber, decimal Amount, DateOnly DueDate);

public sealed record StoredTemplate(string Code, int Version, string Body);

public sealed record NotificationDraft(long CreditId, string TemplateCode, int TemplateVersion,
    string RenderedBody, string Recipient, string RequestFingerprint, string IdempotencyKey, string ProviderMode)
{
    public Guid Id { get; init; } = Guid.NewGuid();
}

public sealed record StoredNotification(Guid Id, long CreditId, string IdempotencyKey,
    string RequestFingerprint, string Status, string ProviderMode, DateTime CreatedAt);

public sealed record StoredNotificationDetails(Guid Id, string Status, string ProviderMode,
    DateTime CreatedAt, DateTime UpdatedAt, int AttemptCount, string? ProviderMessageId, string? ErrorCode);

public sealed class IdempotencyConflictException()
    : Exception("The idempotency key has already been used for a different request.");

public sealed class ActiveClientNotFoundException()
    : Exception("An active client for this credit was not found.");
