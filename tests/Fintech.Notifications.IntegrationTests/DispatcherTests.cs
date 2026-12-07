using Dapper;
using Fintech.Notifications.Application.Dispatching;
using Fintech.Notifications.Application.Notifications;
using Fintech.Notifications.Application.Persistence;
using Fintech.Notifications.Domain;
using Fintech.Notifications.Infrastructure;
using Fintech.Notifications.Infrastructure.Persistence;
using Fintech.Notifications.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Fintech.Notifications.IntegrationTests;

public sealed class DispatcherTests : IAsyncLifetime
{
    private readonly string databaseName = $"test_dispatch_{Guid.NewGuid():N}";
    private NpgsqlDataSource admin = null!;
    private NpgsqlDataSource database = null!;
    private NpgsqlDataSource secondDatabase = null!;
    private ServiceProvider services = null!;
    private INotificationStore notifications = null!;
    private IOutboxStore first = null!;
    private IOutboxStore second = null!;

    public async Task InitializeAsync()
    {
        var connectionString = Environment.GetEnvironmentVariable("TEST_DATABASE_CONNECTION_STRING")
            ?? throw new InvalidOperationException("Set TEST_DATABASE_CONNECTION_STRING for PostgreSQL integration tests.");
        admin = NpgsqlDataSource.Create(connectionString);
        await using var connection = await admin.OpenConnectionAsync();
        await connection.ExecuteAsync($"CREATE DATABASE {databaseName}");
        var settings = new NpgsqlConnectionStringBuilder(connectionString) { Database = databaseName };
        services = new ServiceCollection().AddPersistence(settings.ConnectionString).BuildServiceProvider();
        database = services.GetRequiredService<NpgsqlDataSource>();
        secondDatabase = NpgsqlDataSource.Create(settings.ConnectionString);
        notifications = services.GetRequiredService<INotificationStore>();
        first = services.GetRequiredService<IOutboxStore>();
        second = new PostgresOutboxStore(secondDatabase);
        var migrator = new DatabaseMigrator(database);
        await migrator.MigrateAsync();
        await migrator.SeedDevelopmentAsync();
    }

    public async Task DisposeAsync()
    {
        if (secondDatabase is not null)
        {
            await secondDatabase.DisposeAsync();
        }

        if (services is not null)
        {
            await services.DisposeAsync();
        }

        if (admin is not null)
        {
            await using var connection = await admin.OpenConnectionAsync();
            await connection.ExecuteAsync($"DROP DATABASE IF EXISTS {databaseName} WITH (FORCE)");
            await admin.DisposeAsync();
        }
    }

    [Fact]
    public async Task TwoWorkersSendEachInitialAndRetryAttemptOnlyOnce()
    {
        await QueueAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateway = new CountingGateway(async (message, token) =>
        {
            if (message.AttemptNumber == 1)
            {
                return SmsResult.Retryable("RateLimited", 429, TimeSpan.FromSeconds(60));
            }

            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            return SmsResult.Accepted("fake-success");
        });
        var worker1 = new DispatchService(first, gateway, new DispatcherOptions());
        var worker2 = new DispatchService(second, gateway, new DispatcherOptions());
        await Task.WhenAll(worker1.RunOnceAsync("pod-1"), worker2.RunOnceAsync("pod-2"));
        Assert.Equal(1, gateway.Calls);
        await using var connection = await database.OpenConnectionAsync();
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("""
            SELECT count(*) FROM outbox_messages WHERE attempt_number = 2 AND dispatch_started_at IS NULL
                AND lease_token IS NULL AND available_at > clock_timestamp() + interval '55 seconds'
            """));
        await connection.ExecuteAsync("UPDATE outbox_messages SET available_at = clock_timestamp() - interval '1 second'");
        var retry = worker1.RunOnceAsync("pod-1");
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            Assert.False((await worker2.RunOnceAsync("pod-2")).Claimed);
        }
        finally
        {
            release.TrySetResult();
        }

        Assert.True((await retry).Persisted);
        Assert.Equal(2, gateway.Calls);
        Assert.Equal(new[] { "RetryScheduled", "Submitted" },
            (await connection.QueryAsync<string>("SELECT outcome FROM notification_attempts ORDER BY attempt_number")).ToArray());
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("""
            SELECT count(*) FROM credits WHERE latest_attempt_number = 2 AND latest_submission_status = 'Submitted'
                AND latest_provider_response->>'simulated' = 'true'
            """));
    }

    [Fact]
    public async Task ExpiredUnstartedLeaseIsReclaimedAndStaleWorkerCannotStartOrFinish()
    {
        await QueueAsync();
        var oldLease = (await ClaimAsync(first))!;
        await ExpireAsync();
        Assert.Null(await first.StartAsync(oldLease, default));
        var newLease = (await ClaimAsync(second))!;
        Assert.NotEqual(oldLease.Token, newLease.Token);
        Assert.Null(await first.StartAsync(oldLease, default));
        Assert.NotNull(await second.StartAsync(newLease, default));
        Assert.False(await first.CompleteAsync(oldLease, Submitted(), default));
        Assert.True(await second.CompleteAsync(newLease, Submitted(), default));
        await using var connection = await database.OpenConnectionAsync();
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM notification_attempts"));
    }

    [Fact]
    public async Task ExpiredStartedLeaseBecomesUnknownAndCannotBeResentOrOverwritten()
    {
        var notification = await QueueAsync();
        var lease = (await ClaimAsync(first))!;
        Assert.NotNull(await first.StartAsync(lease, default));
        await ExpireAsync();
        Assert.False(await first.CompleteAsync(lease, Submitted(), default));
        var recovered = await Task.WhenAll(first.RecoverExpiredAsync("Fake", default), second.RecoverExpiredAsync("Fake", default));
        Assert.Equal(1, recovered.Sum());
        Assert.False(await first.CompleteAsync(lease, Submitted(), default));
        var gateway = new CountingGateway();
        Assert.False((await new DispatchService(second, gateway, new DispatcherOptions()).RunOnceAsync("pod-2")).Claimed);
        Assert.Equal(0, gateway.Calls);
        Assert.Equal("OutcomeUnknown", (await notifications.FindNotificationAsync(notification.Id))!.Status);
        await using var connection = await database.OpenConnectionAsync();
        Assert.Equal("OutcomeUnknown", await connection.ExecuteScalarAsync<string>("SELECT outcome FROM notification_attempts"));
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM outbox_messages WHERE completed_at IS NOT NULL AND lease_token IS NULL"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PersistenceRetryNeverRepeatsTheGatewayCall(bool commitBeforeFailure)
    {
        var notification = await QueueAsync();
        var gateway = new CountingGateway();
        var store = new FailingCompletionStore(first, commitBeforeFailure);
        await new DispatchService(store, gateway, new DispatcherOptions()).RunOnceAsync("pod-1");
        Assert.Equal(1, gateway.Calls);
        Assert.Equal("Submitted", (await notifications.FindNotificationAsync(notification.Id))!.Status);
        await using var connection = await database.OpenConnectionAsync();
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM notification_attempts"));
        Assert.Equal(2, store.CompletionCalls);
    }

    [Fact]
    public async Task CompletionTransactionRollsBackAllWritesIfProjectionFails()
    {
        var notification = await QueueAsync();
        var lease = (await ClaimAsync(first))!;
        Assert.NotNull(await first.StartAsync(lease, default));
        await using var connection = await database.OpenConnectionAsync();
        await connection.ExecuteAsync("""
            CREATE FUNCTION reject_projection() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'Injected projection failure'; END;
            $$;
            CREATE TRIGGER reject_projection BEFORE UPDATE ON credits
            FOR EACH ROW EXECUTE FUNCTION reject_projection();
            """);
        await Assert.ThrowsAsync<PostgresException>(() => first.CompleteAsync(lease, Submitted(), default));
        Assert.Equal("Processing", (await notifications.FindNotificationAsync(notification.Id))!.Status);
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM notification_attempts WHERE finished_at IS NULL"));
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM outbox_messages WHERE completed_at IS NULL AND lease_token IS NOT NULL"));
        await connection.ExecuteAsync("DROP TRIGGER reject_projection ON credits; DROP FUNCTION reject_projection()");
        Assert.True(await first.CompleteAsync(lease, Submitted(), default));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeletionPreventsAnUnstartedSendButDoesNotRestoreUuidOnLateCompletion(bool started)
    {
        var credit = (await notifications.FindActiveCreditAsync("CR-10001"))!;
        var notification = await QueueAsync();
        var lease = (await ClaimAsync(first))!;
        if (started)
        {
            Assert.NotNull(await first.StartAsync(lease, default));
        }

        Assert.True(await notifications.SoftDeleteClientAsync(credit.SystemId));
        if (started)
        {
            Assert.True(await first.CompleteAsync(lease, Submitted(), default));
        }
        else
        {
            Assert.Null(await first.StartAsync(lease, default));
        }

        Assert.Equal(started ? "Submitted" : "Cancelled", (await notifications.FindNotificationAsync(notification.Id))!.Status);
        await using var connection = await database.OpenConnectionAsync();
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM clients WHERE system_id IS NULL AND deleted_at IS NOT NULL"));
    }

    [Fact]
    public async Task SlowOlderCompletionCannotOverwriteANewerCreditResult()
    {
        var older = await QueueAsync();
        var newer = await QueueAsync();
        var lease1 = (await ClaimAsync(first))!;
        var lease2 = (await ClaimAsync(second))!;
        Assert.NotNull(await first.StartAsync(lease1, default));
        Assert.NotNull(await second.StartAsync(lease2, default));
        var newerLease = lease1.NotificationId == newer.Id ? lease1 : lease2;
        var olderLease = lease1.NotificationId == older.Id ? lease1 : lease2;
        Assert.True(await first.CompleteAsync(newerLease, Submitted("new-result"), default));
        Assert.True(await second.CompleteAsync(olderLease, Submitted("old-result"), default));
        await using var connection = await database.OpenConnectionAsync();
        Assert.Equal(newer.Id, await connection.ExecuteScalarAsync<Guid>("SELECT latest_notification_id FROM credits"));
        Assert.Equal("new-result", await connection.ExecuteScalarAsync<string>("SELECT latest_provider_message_id FROM credits"));
    }

    [Theory]
    [InlineData("Permanent", "Failed")]
    [InlineData("Retryable", "Failed")]
    [InlineData("Unknown", "OutcomeUnknown")]
    [InlineData("Throw", "OutcomeUnknown")]
    [InlineData("Timeout", "OutcomeUnknown")]
    public async Task TerminalOutcomesAndRetryLimitStopAutomaticDispatch(string scenario, string expectedStatus)
    {
        var notification = await QueueAsync();
        var gateway = new CountingGateway(async (_, token) =>
        {
            if (scenario == "Timeout")
            {
                await Task.Delay(Timeout.Infinite, token);
            }

            return scenario switch
            {
                "Permanent" => SmsResult.Failed("InvalidRecipient", 400),
                "Retryable" => SmsResult.Retryable("RateLimited", 429),
                "Throw" => throw new HttpRequestException("Ambiguous transmission"),
                _ => SmsResult.Unknown("AmbiguousResponse")
            };
        });
        var worker = new DispatchService(first, gateway, new DispatcherOptions { MaxAttempts = 1, SendTimeoutSeconds = 1 });
        Assert.True((await worker.RunOnceAsync("pod-1")).Persisted);
        Assert.False((await worker.RunOnceAsync("pod-1")).Claimed);
        Assert.Equal(expectedStatus, (await notifications.FindNotificationAsync(notification.Id))!.Status);
        Assert.Equal(1, gateway.Calls);
    }

    [Fact]
    public async Task ShutdownDuringGatewayCallStillPersistsAnUnknownOutcome()
    {
        var notification = await QueueAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateway = new CountingGateway(async (_, token) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            return SmsResult.Accepted("unreachable");
        });
        using var cancellation = new CancellationTokenSource();
        var running = new DispatchService(first, gateway, new DispatcherOptions()).RunOnceAsync("pod-1", cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        Assert.True((await running).Persisted);
        Assert.Equal("OutcomeUnknown", (await notifications.FindNotificationAsync(notification.Id))!.Status);
        Assert.Equal(1, gateway.Calls);
        await using var connection = await database.OpenConnectionAsync();
        Assert.Equal("DispatchCancelled", await connection.ExecuteScalarAsync<string>("SELECT provider_error FROM notification_attempts"));
    }

    [Fact]
    public async Task FakeWorkerNeverClaimsMessageBirdNotifications()
    {
        var notification = await new NotificationService(notifications, "MessageBirdTest").RequestAsync("CR-10001", "Reminder", Guid.NewGuid().ToString());
        var gateway = new CountingGateway();
        Assert.False((await new DispatchService(first, gateway, new DispatcherOptions()).RunOnceAsync("pod-1")).Claimed);
        Assert.Equal("Queued", (await notifications.FindNotificationAsync(notification.Id))!.Status);
        Assert.Equal(0, gateway.Calls);
    }

    private Task<AcceptedNotification> QueueAsync() =>
        new NotificationService(notifications, "Fake").RequestAsync("CR-10001", "Reminder", Guid.NewGuid().ToString());

    private static Task<OutboxLease?> ClaimAsync(IOutboxStore store) =>
        store.ClaimAsync(Guid.NewGuid().ToString(), "Fake", TimeSpan.FromSeconds(60), default);

    private async Task ExpireAsync()
    {
        await using var connection = await database.OpenConnectionAsync();
        await connection.ExecuteAsync("UPDATE outbox_messages SET lease_expires_at = clock_timestamp() - interval '1 second'");
    }

    private static DispatchCompletion Submitted(string messageId = "fake-success") =>
        new(NotificationStatus.Submitted, SmsResult.Accepted(messageId));

    private sealed class CountingGateway(Func<SmsMessage, CancellationToken, Task<SmsResult>>? send = null) : ISmsGateway
    {
        private int calls;
        public string ProviderMode => "Fake";
        public int Calls => Volatile.Read(ref calls);

        public Task<SmsResult> SendAsync(SmsMessage message, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref calls);
            return send?.Invoke(message, cancellationToken) ?? Task.FromResult(SmsResult.Accepted("fake-success"));
        }
    }

    private sealed class FailingCompletionStore(IOutboxStore inner, bool commitBeforeFailure) : IOutboxStore
    {
        public int CompletionCalls { get; private set; }
        public Task<OutboxLease?> ClaimAsync(string owner, string providerMode, TimeSpan leaseDuration, CancellationToken cancellationToken) =>
            inner.ClaimAsync(owner, providerMode, leaseDuration, cancellationToken);
        public Task<DispatchWork?> StartAsync(OutboxLease lease, CancellationToken cancellationToken) => inner.StartAsync(lease, cancellationToken);
        public Task<int> RecoverExpiredAsync(string providerMode, CancellationToken cancellationToken) => inner.RecoverExpiredAsync(providerMode, cancellationToken);

        public async Task<bool> CompleteAsync(OutboxLease lease, DispatchCompletion completion, CancellationToken cancellationToken)
        {
            CompletionCalls++;
            if (CompletionCalls == 1)
            {
                if (commitBeforeFailure)
                {
                    await inner.CompleteAsync(lease, completion, cancellationToken);
                }

                throw new TimeoutException("Injected persistence failure");
            }

            return await inner.CompleteAsync(lease, completion, cancellationToken);
        }
    }
}
