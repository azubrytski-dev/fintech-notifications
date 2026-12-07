using System.Text.Json;
using Dapper;
using Fintech.Notifications.Application.Dispatching;
using Fintech.Notifications.Domain;
using Npgsql;

namespace Fintech.Notifications.Infrastructure.Persistence;

public sealed class PostgresOutboxStore(NpgsqlDataSource dataSource) : IOutboxStore
{
    public async Task<OutboxLease?> ClaimAsync(string owner, string providerMode, TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await connection.QuerySingleOrDefaultAsync<OutboxLease>(new CommandDefinition("""
            WITH candidate AS (
                SELECT o.id FROM outbox_messages o
                JOIN notifications n ON n.id = o.notification_id
                JOIN credits cr ON cr.id = n.credit_id JOIN clients c ON c.id = cr.client_id
                WHERE o.completed_at IS NULL AND o.dispatch_started_at IS NULL
                    AND o.available_at <= clock_timestamp()
                    AND (o.lease_token IS NULL OR o.lease_expires_at <= clock_timestamp())
                    AND n.provider_mode = @ProviderMode AND n.status IN ('Queued', 'RetryScheduled', 'Processing')
                    AND c.deleted_at IS NULL AND c.system_id IS NOT NULL
                ORDER BY o.available_at, o.created_at, o.id
                LIMIT 1 FOR UPDATE OF o SKIP LOCKED
            )
            UPDATE outbox_messages o
            SET lease_token = @Token, lease_owner = @Owner,
                lease_expires_at = clock_timestamp() + @LeaseSeconds * interval '1 second'
            FROM candidate WHERE o.id = candidate.id
            RETURNING o.id AS "Id", o.notification_id AS "NotificationId",
                o.lease_token AS "Token", o.attempt_number AS "AttemptNumber", @LeaseSeconds AS "LeaseSeconds"
            """, new { Owner = owner, ProviderMode = providerMode, Token = Guid.NewGuid(), LeaseSeconds = leaseDuration.TotalSeconds },
            cancellationToken: cancellationToken));
    }

    public async Task<DispatchWork?> StartAsync(OutboxLease lease, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var clientId = await connection.QuerySingleOrDefaultAsync<long?>(new CommandDefinition("""
            SELECT c.id FROM clients c JOIN credits cr ON cr.client_id = c.id
            JOIN notifications n ON n.credit_id = cr.id
            WHERE n.id = @NotificationId AND c.deleted_at IS NULL AND c.system_id IS NOT NULL
            FOR UPDATE OF c
            """, lease, transaction, cancellationToken: cancellationToken));
        if (clientId is null)
        {
            return null;
        }

        var target = await connection.QuerySingleOrDefaultAsync<StartTarget>(new CommandDefinition("""
            SELECT n.template_code AS "TemplateCode", n.template_version AS "TemplateVersion",
                   n.recipient AS "Recipient", n.rendered_body AS "Body", n.status AS "Status"
            FROM outbox_messages o JOIN notifications n ON n.id = o.notification_id
            WHERE o.id = @Id AND o.notification_id = @NotificationId AND o.lease_token = @Token
                AND o.attempt_number = @AttemptNumber AND o.completed_at IS NULL
                AND o.dispatch_started_at IS NULL AND o.lease_expires_at > clock_timestamp()
                AND n.status IN ('Queued', 'RetryScheduled', 'Processing')
            FOR UPDATE OF o
            """, lease, transaction, cancellationToken: cancellationToken));
        if (target is null)
        {
            return null;
        }

        var snapshot = new NotificationSnapshot(NotificationTemplate.ParseCode(target.TemplateCode), target.TemplateVersion,
            target.Recipient, target.Body);
        var notification = Notification.Restore(lease.NotificationId, snapshot, Enum.Parse<NotificationStatus>(target.Status), false);
        if (notification.Status != NotificationStatus.Processing)
        {
            notification.BeginProcessing();
        }

        notification.StartDispatch();
        var started = await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE outbox_messages SET dispatch_started_at = clock_timestamp(),
                lease_expires_at = clock_timestamp() + @LeaseSeconds * interval '1 second'
            WHERE id = @Id AND notification_id = @NotificationId AND lease_token = @Token
                AND attempt_number = @AttemptNumber AND completed_at IS NULL
                AND dispatch_started_at IS NULL AND lease_expires_at > clock_timestamp()
            """, lease, transaction, cancellationToken: cancellationToken));
        if (started != 1)
        {
            return null;
        }

        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO notification_attempts(notification_id, attempt_number, started_at)
            SELECT notification_id, attempt_number, dispatch_started_at FROM outbox_messages WHERE id = @Id;
            UPDATE notifications SET status = 'Processing', updated_at = clock_timestamp() WHERE id = @NotificationId;
            """, lease, transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return new DispatchWork(lease, notification);
    }

    public Task<bool> CompleteAsync(OutboxLease lease, DispatchCompletion completion, CancellationToken cancellationToken) =>
        FinalizeAsync(lease, completion, false, cancellationToken);

    public async Task<int> RecoverExpiredAsync(string providerMode, CancellationToken cancellationToken)
    {
        IReadOnlyList<OutboxLease> expired;
        await using (var connection = await dataSource.OpenConnectionAsync(cancellationToken))
        {
            expired = (await connection.QueryAsync<OutboxLease>(new CommandDefinition("""
                SELECT o.id AS "Id", o.notification_id AS "NotificationId", o.lease_token AS "Token",
                       o.attempt_number AS "AttemptNumber", 0::double precision AS "LeaseSeconds"
                FROM outbox_messages o JOIN notifications n ON n.id = o.notification_id
                WHERE o.completed_at IS NULL AND o.dispatch_started_at IS NOT NULL
                    AND o.lease_expires_at <= clock_timestamp() AND n.provider_mode = @ProviderMode
                ORDER BY o.lease_expires_at LIMIT 20
                """, new { ProviderMode = providerMode }, cancellationToken: cancellationToken))).AsList();
        }

        var recovered = 0;
        foreach (var lease in expired)
        {
            if (await FinalizeAsync(lease, new DispatchCompletion(NotificationStatus.OutcomeUnknown,
                SmsResult.Unknown("LeaseExpired")), true, cancellationToken))
            {
                recovered++;
            }
        }

        return recovered;
    }

    private async Task<bool> FinalizeAsync(OutboxLease lease, DispatchCompletion completion, bool recovery, CancellationToken cancellationToken)
    {
        if (completion.Status is not (NotificationStatus.Submitted or NotificationStatus.RetryScheduled or NotificationStatus.Failed or NotificationStatus.OutcomeUnknown)
            || (completion.Status == NotificationStatus.RetryScheduled) != completion.RetryDelay.HasValue)
        {
            throw new InvalidOperationException("Dispatch completion is invalid.");
        }

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await connection.ExecuteScalarAsync<long?>(new CommandDefinition("""
            SELECT c.id FROM clients c JOIN credits cr ON cr.client_id = c.id
            JOIN notifications n ON n.credit_id = cr.id WHERE n.id = @NotificationId FOR UPDATE OF c
            """, lease, transaction, cancellationToken: cancellationToken));
        var target = await connection.QuerySingleOrDefaultAsync<CompletionTarget>(new CommandDefinition("""
            SELECT n.credit_id AS "CreditId", n.creation_sequence AS "CreationSequence", n.provider_mode AS "ProviderMode"
            FROM outbox_messages o JOIN notifications n ON n.id = o.notification_id
            WHERE o.id = @Id AND o.notification_id = @NotificationId AND o.lease_token = @Token
                AND o.attempt_number = @AttemptNumber AND o.completed_at IS NULL
                AND o.dispatch_started_at IS NOT NULL AND n.status = 'Processing'
                AND ((@Recovery AND o.lease_expires_at <= clock_timestamp())
                    OR (NOT @Recovery AND o.lease_expires_at > clock_timestamp()))
            FOR UPDATE OF o
            """, new { lease.Id, lease.NotificationId, lease.Token, lease.AttemptNumber, Recovery = recovery },
            transaction, cancellationToken: cancellationToken));
        if (target is null)
        {
            return false;
        }

        var retry = completion.Status == NotificationStatus.RetryScheduled;
        var terminalError = completion.Status switch
        {
            NotificationStatus.Failed when completion.Result.Outcome == SmsOutcome.RetryableFailure => "RetryLimitExceeded",
            NotificationStatus.Failed or NotificationStatus.OutcomeUnknown => completion.Result.ErrorCode,
            _ => null
        };
        var parameters = new
        {
            lease.Id, lease.NotificationId, lease.Token, lease.AttemptNumber,
            target.CreditId, target.CreationSequence,
            Status = completion.Status.ToString(), completion.Result.MessageId, completion.Result.ErrorCode,
            completion.Result.HttpStatus, Recovery = recovery, Retry = retry,
            RetrySeconds = completion.RetryDelay?.TotalSeconds ?? 0, TerminalError = terminalError,
            Response = JsonSerializer.Serialize(new
            {
                providerMode = target.ProviderMode,
                simulated = target.ProviderMode == "Fake",
                testMode = target.ProviderMode == "MessageBirdTest",
                outcome = completion.Result.Outcome.ToString(),
                messageId = completion.Result.MessageId,
                errorCode = completion.Result.ErrorCode,
                httpStatus = completion.Result.HttpStatus
            })
        };
        var finalized = await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE outbox_messages
            SET available_at = CASE WHEN @Retry THEN clock_timestamp() + @RetrySeconds * interval '1 second' ELSE available_at END,
                attempt_number = attempt_number + CASE WHEN @Retry THEN 1 ELSE 0 END,
                dispatch_started_at = CASE WHEN @Retry THEN NULL ELSE dispatch_started_at END,
                completed_at = CASE WHEN @Retry THEN NULL ELSE clock_timestamp() END,
                terminal_error = @TerminalError, lease_token = NULL, lease_owner = NULL, lease_expires_at = NULL
            WHERE id = @Id AND notification_id = @NotificationId AND lease_token = @Token
                AND attempt_number = @AttemptNumber AND completed_at IS NULL AND dispatch_started_at IS NOT NULL
                AND ((@Recovery AND lease_expires_at <= clock_timestamp())
                    OR (NOT @Recovery AND lease_expires_at > clock_timestamp()))
            """, parameters, transaction, cancellationToken: cancellationToken));
        if (finalized != 1)
        {
            return false;
        }

        var attemptUpdated = await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE notification_attempts SET finished_at = greatest(clock_timestamp(), started_at), outcome = @Status,
                http_status = @HttpStatus, provider_message_id = @MessageId, provider_error = @ErrorCode,
                provider_response = CAST(@Response AS jsonb)
            WHERE notification_id = @NotificationId AND attempt_number = @AttemptNumber AND finished_at IS NULL
            """, parameters, transaction, cancellationToken: cancellationToken));
        if (attemptUpdated != 1)
        {
            throw new InvalidOperationException("The current dispatch attempt could not be finalized.");
        }

        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE notifications SET status = @Status, provider_message_id = @MessageId, updated_at = clock_timestamp()
            WHERE id = @NotificationId;
            UPDATE credits SET latest_notification_id = @NotificationId, latest_attempt_number = @AttemptNumber,
                latest_provider_message_id = @MessageId, latest_submission_status = @Status,
                latest_provider_response = CAST(@Response AS jsonb), latest_response_at = clock_timestamp()
            WHERE id = @CreditId AND (
                latest_notification_id IS NULL
                OR (SELECT creation_sequence FROM notifications WHERE id = credits.latest_notification_id) < @CreationSequence
                OR (latest_notification_id = @NotificationId AND coalesce(latest_attempt_number, 0) <= @AttemptNumber)
            );
            """, parameters, transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private sealed record StartTarget(string TemplateCode, int TemplateVersion, string Recipient, string Body, string Status);
    private sealed record CompletionTarget(long CreditId, long CreationSequence, string ProviderMode);
}
