using Dapper;
using Fintech.Notifications.Application.Persistence;
using Npgsql;

namespace Fintech.Notifications.Infrastructure.Persistence;

public sealed class NotificationStore(NpgsqlDataSource dataSource) : INotificationStore
{
    private const string NotificationColumns = """
        id AS "Id", credit_id AS "CreditId", idempotency_key AS "IdempotencyKey",
        request_fingerprint AS "RequestFingerprint", status AS "Status",
        provider_mode AS "ProviderMode", created_at AS "CreatedAt"
        """;

    public async Task<CustomerCredit?> FindActiveCreditAsync(string creditNumber, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await connection.QuerySingleOrDefaultAsync<CustomerCredit>(new CommandDefinition("""
            SELECT cr.id AS "CreditId", c.system_id AS "SystemId", c.name AS "Name",
                   c.phone_number AS "PhoneNumber", cr.credit_number AS "CreditNumber",
                   cr.amount AS "Amount", cr.due_date AS "DueDate"
            FROM credits cr JOIN clients c ON c.id = cr.client_id
            WHERE cr.credit_number = @CreditNumber AND c.deleted_at IS NULL AND c.system_id IS NOT NULL
            """, new { CreditNumber = creditNumber }, cancellationToken: cancellationToken));
    }

    public async Task<IReadOnlyList<StoredTemplate>> ListActiveTemplatesAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var templates = await connection.QueryAsync<StoredTemplate>(new CommandDefinition("""
            SELECT code AS "Code", version AS "Version", body AS "Body"
            FROM notification_templates WHERE is_active ORDER BY code
            """, cancellationToken: cancellationToken));
        return templates.AsList();
    }

    public async Task<StoredNotification?> FindNotificationAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await connection.QuerySingleOrDefaultAsync<StoredNotification>(new CommandDefinition(
            $"SELECT {NotificationColumns} FROM notifications WHERE id = @Id", new { Id = id },
            cancellationToken: cancellationToken));
    }

    public async Task<StoredNotification?> FindNotificationByKeyAsync(string idempotencyKey, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await connection.QuerySingleOrDefaultAsync<StoredNotification>(new CommandDefinition(
            $"SELECT {NotificationColumns} FROM notifications WHERE idempotency_key = @IdempotencyKey",
            new { IdempotencyKey = idempotencyKey }, cancellationToken: cancellationToken));
    }

    public async Task<StoredNotificationDetails?> GetNotificationDetailsAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await connection.QuerySingleOrDefaultAsync<StoredNotificationDetails>(new CommandDefinition("""
            SELECT n.id AS "Id", n.status AS "Status", n.provider_mode AS "ProviderMode",
                   n.created_at AS "CreatedAt", n.updated_at AS "UpdatedAt",
                   (SELECT count(*)::integer FROM notification_attempts a WHERE a.notification_id = n.id) AS "AttemptCount",
                   n.provider_message_id AS "ProviderMessageId",
                   (SELECT a.provider_error FROM notification_attempts a WHERE a.notification_id = n.id
                    ORDER BY a.attempt_number DESC LIMIT 1) AS "ErrorCode"
            FROM notifications n WHERE n.id = @Id
            """, new { Id = id }, cancellationToken: cancellationToken));
    }

    public async Task<StoredNotification> EnqueueAsync(NotificationDraft draft, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        async Task<StoredNotification?> FindExistingAsync() =>
            await connection.QuerySingleOrDefaultAsync<StoredNotification>(new CommandDefinition(
                $"SELECT {NotificationColumns} FROM notifications WHERE idempotency_key = @IdempotencyKey",
                new { draft.IdempotencyKey }, transaction, cancellationToken: cancellationToken));

        var existing = await FindExistingAsync();
        if (existing is not null)
        {
            return Replay(existing, draft.RequestFingerprint);
        }

        var clientId = await connection.QuerySingleOrDefaultAsync<long?>(new CommandDefinition("""
            SELECT c.id FROM clients c JOIN credits cr ON cr.client_id = c.id
            WHERE cr.id = @CreditId AND c.deleted_at IS NULL AND c.system_id IS NOT NULL
            FOR UPDATE OF c
            """, new { draft.CreditId }, transaction, cancellationToken: cancellationToken));
        if (clientId is null)
        {
            existing = await FindExistingAsync();
            if (existing is not null)
            {
                return Replay(existing, draft.RequestFingerprint);
            }

            throw new ActiveClientNotFoundException();
        }

        var parameters = new
        {
            draft.Id, draft.CreditId, draft.TemplateCode, draft.TemplateVersion,
            draft.RenderedBody, draft.Recipient, draft.RequestFingerprint, draft.IdempotencyKey, draft.ProviderMode
        };
        var notification = await connection.QuerySingleOrDefaultAsync<StoredNotification>(new CommandDefinition($"""
            INSERT INTO notifications(id, credit_id, template_code, template_version, rendered_body,
                recipient, request_fingerprint, idempotency_key, provider_mode)
            VALUES (@Id, @CreditId, @TemplateCode, @TemplateVersion, @RenderedBody,
                @Recipient, @RequestFingerprint, @IdempotencyKey, @ProviderMode)
            ON CONFLICT (idempotency_key) DO NOTHING
            RETURNING {NotificationColumns}
            """, parameters, transaction, cancellationToken: cancellationToken));

        if (notification is null)
        {
            existing = await FindExistingAsync()
                ?? throw new InvalidOperationException("The winning notification could not be loaded.");
            return Replay(existing, draft.RequestFingerprint);
        }

        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO outbox_messages(id, notification_id) VALUES (@Id, @NotificationId)
            """, new { Id = Guid.NewGuid(), NotificationId = notification.Id }, transaction,
            cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return notification;
    }

    public async Task<bool> SoftDeleteClientAsync(Guid systemId, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var clientId = await connection.QuerySingleOrDefaultAsync<long?>(new CommandDefinition("""
            SELECT id FROM clients WHERE system_id = @SystemId AND deleted_at IS NULL FOR UPDATE
            """, new { SystemId = systemId }, transaction, cancellationToken: cancellationToken));
        if (clientId is null)
        {
            return false;
        }

        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE clients SET system_id = NULL, deleted_at = now() WHERE id = @ClientId;
            WITH cancelled AS (
                UPDATE outbox_messages o
                SET completed_at = now(), terminal_error = 'ClientDeleted',
                    lease_token = NULL, lease_owner = NULL, lease_expires_at = NULL
                FROM notifications n JOIN credits cr ON cr.id = n.credit_id
                WHERE o.notification_id = n.id AND cr.client_id = @ClientId
                    AND o.completed_at IS NULL AND o.dispatch_started_at IS NULL
                    AND n.status IN ('Queued', 'RetryScheduled', 'Processing')
                RETURNING o.notification_id
            )
            UPDATE notifications SET status = 'Cancelled', updated_at = now()
            WHERE id IN (SELECT notification_id FROM cancelled);
            """, new { ClientId = clientId.Value }, transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private static StoredNotification Replay(StoredNotification existing, string fingerprint) =>
        existing.RequestFingerprint == fingerprint ? existing : throw new IdempotencyConflictException();
}
