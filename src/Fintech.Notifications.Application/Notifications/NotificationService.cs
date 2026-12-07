using System.Security.Cryptography;
using System.Text.Json;
using Fintech.Notifications.Application.Persistence;
using Fintech.Notifications.Domain;

namespace Fintech.Notifications.Application.Notifications;

public sealed class NotificationService(INotificationStore store, string providerMode)
{
    public async Task<AcceptedNotification> RequestAsync(string? creditNumber, string? templateCode,
        string? idempotencyKey, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(creditNumber))
        {
            throw new DomainValidationException(nameof(creditNumber), "Credit number is required.");
        }

        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 200
            || idempotencyKey.Any(char.IsControl))
        {
            throw new DomainValidationException(nameof(idempotencyKey), "A single idempotency key of 1 to 200 characters without control characters is required.");
        }

        creditNumber = creditNumber.Trim();
        var code = NotificationTemplate.ParseCode(templateCode?.Trim());
        var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { creditNumber, templateCode = code.ToString() })));

        var replay = await FindReplayAsync(idempotencyKey, fingerprint, cancellationToken);
        if (replay is not null)
        {
            return replay;
        }

        var credit = await store.FindActiveCreditAsync(creditNumber, cancellationToken);
        if (credit is null)
        {
            return await FindReplayAsync(idempotencyKey, fingerprint, cancellationToken)
                ?? throw new ActiveClientNotFoundException();
        }

        var template = (await store.ListActiveTemplatesAsync(cancellationToken))
            .SingleOrDefault(candidate => candidate.Code == code.ToString());
        if (template is null)
        {
            return await FindReplayAsync(idempotencyKey, fingerprint, cancellationToken)
                ?? throw new ActiveTemplateNotFoundException();
        }

        var details = new CreditDetails(credit.CreditNumber, credit.Name, credit.PhoneNumber, credit.Amount, credit.DueDate);
        var snapshot = TemplateRenderer.Render(new NotificationTemplate(code, template.Version, template.Body), details);
        var notification = new Notification(snapshot);
        var draft = new NotificationDraft(credit.CreditId, snapshot.TemplateCode.ToString(), snapshot.TemplateVersion,
            snapshot.Body, snapshot.Recipient, fingerprint, idempotencyKey, providerMode) { Id = notification.Id };
        var stored = await store.EnqueueAsync(draft, cancellationToken);
        return Accept(stored);
    }

    public Task<StoredNotificationDetails?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        store.GetNotificationDetailsAsync(id, cancellationToken);

    public async Task<IReadOnlyList<AvailableTemplate>> ListTemplatesAsync(CancellationToken cancellationToken = default) =>
        (await store.ListActiveTemplatesAsync(cancellationToken))
            .Select(template => new AvailableTemplate(template.Code, template.Version)).ToArray();

    public Task<bool> DeleteClientAsync(Guid systemId, CancellationToken cancellationToken = default) =>
        store.SoftDeleteClientAsync(systemId, cancellationToken);

    private async Task<AcceptedNotification?> FindReplayAsync(string key, string fingerprint, CancellationToken cancellationToken)
    {
        var existing = await store.FindNotificationByKeyAsync(key, cancellationToken);
        if (existing is null)
        {
            return null;
        }

        return existing.RequestFingerprint == fingerprint ? Accept(existing) : throw new IdempotencyConflictException();
    }

    private static AcceptedNotification Accept(StoredNotification notification) =>
        new(notification.Id, notification.Status, notification.ProviderMode);
}

public sealed record AcceptedNotification(Guid Id, string Status, string ProviderMode);
public sealed record AvailableTemplate(string Code, int Version);
public sealed class ActiveTemplateNotFoundException() : Exception("An active stored template was not found.");
