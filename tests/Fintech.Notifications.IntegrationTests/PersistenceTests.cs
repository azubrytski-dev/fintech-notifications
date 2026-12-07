using Dapper;
using Fintech.Notifications.Application.Persistence;
using Fintech.Notifications.Infrastructure;
using Fintech.Notifications.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Fintech.Notifications.IntegrationTests;

public sealed class PersistenceTests : IAsyncLifetime
{
    private readonly string databaseName = $"test_notifications_{Guid.NewGuid():N}";
    private NpgsqlDataSource admin = null!;
    private ServiceProvider services = null!;
    private NpgsqlDataSource database = null!;
    private INotificationStore store = null!;
    private DatabaseMigrator migrator = null!;

    public async Task InitializeAsync()
    {
        var connectionString = Environment.GetEnvironmentVariable("TEST_DATABASE_CONNECTION_STRING")
            ?? throw new InvalidOperationException("Set TEST_DATABASE_CONNECTION_STRING to a local PostgreSQL connection with CREATE DATABASE permission.");
        admin = NpgsqlDataSource.Create(connectionString);
        await using var connection = await admin.OpenConnectionAsync();
        await connection.ExecuteAsync($"CREATE DATABASE {databaseName}");
        var settings = new NpgsqlConnectionStringBuilder(connectionString) { Database = databaseName };
        services = new ServiceCollection().AddPersistence(settings.ConnectionString).BuildServiceProvider();
        database = services.GetRequiredService<NpgsqlDataSource>();
        store = services.GetRequiredService<INotificationStore>();
        migrator = new DatabaseMigrator(database);
        await migrator.MigrateAsync();
        await migrator.SeedDevelopmentAsync();
    }

    public async Task DisposeAsync()
    {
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
    public async Task ConcurrentMigrationsAndRepeatedSeedingAreSafe()
    {
        await using var connection = await database.OpenConnectionAsync();
        await connection.ExecuteAsync("DROP SCHEMA public CASCADE; CREATE SCHEMA public");
        await Task.WhenAll(migrator.MigrateAsync(), migrator.MigrateAsync());
        await migrator.SeedDevelopmentAsync();
        await migrator.SeedDevelopmentAsync();
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM schema_migrations"));
        Assert.Equal(3, (await store.ListActiveTemplatesAsync()).Count);
        var credit = Assert.IsType<CustomerCredit>(await store.FindActiveCreditAsync("CR-10001"));
        Assert.Equal(new DateOnly(2030, 1, 15), credit.DueDate);
        await connection.ExecuteAsync("UPDATE schema_migrations SET checksum = 'changed'");
        await Assert.ThrowsAsync<InvalidOperationException>(() => migrator.MigrateAsync());
    }

    [Fact]
    public async Task ConcurrentSameKeyCreatesExactlyOneNotificationAndOutboxEntry()
    {
        var draft = Draft();
        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => store.EnqueueAsync(draft)));
        Assert.Single(results.Select(result => result.Id).Distinct());
        await using var connection = await database.OpenConnectionAsync();
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM notifications"));
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM outbox_messages"));
        await Assert.ThrowsAsync<IdempotencyConflictException>(() =>
            store.EnqueueAsync(draft with { RequestFingerprint = new string('b', 64) }));
    }

    [Fact]
    public async Task OutboxFailureRollsBackNotificationInsert()
    {
        await using var connection = await database.OpenConnectionAsync();
        await connection.ExecuteAsync("""
            CREATE FUNCTION reject_outbox() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'Injected outbox failure'; END;
            $$;
            CREATE TRIGGER reject_outbox BEFORE INSERT ON outbox_messages
            FOR EACH ROW EXECUTE FUNCTION reject_outbox();
            """);
        await Assert.ThrowsAsync<PostgresException>(() => store.EnqueueAsync(Draft()));
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM notifications"));
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM outbox_messages"));
    }

    [Fact]
    public async Task SoftDeleteClearsUuidCancelsPendingWorkAndRetainsHistory()
    {
        var credit = Assert.IsType<CustomerCredit>(await store.FindActiveCreditAsync("CR-10001"));
        var draft = Draft();
        var notification = await store.EnqueueAsync(draft);
        Assert.True(await store.SoftDeleteClientAsync(credit.SystemId));
        Assert.False(await store.SoftDeleteClientAsync(credit.SystemId));
        Assert.Null(await store.FindActiveCreditAsync("CR-10001"));
        Assert.Equal("Cancelled", (await store.FindNotificationAsync(notification.Id))!.Status);
        Assert.Equal(notification.Id, (await store.EnqueueAsync(draft)).Id);
        await Assert.ThrowsAsync<ActiveClientNotFoundException>(() =>
            store.EnqueueAsync(draft with { IdempotencyKey = "new-after-delete" }));
        await migrator.SeedDevelopmentAsync();
        await using var connection = await database.OpenConnectionAsync();
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>(
            "SELECT count(*) FROM clients WHERE id = -1 AND system_id IS NULL AND deleted_at IS NOT NULL"));
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM credits WHERE client_id = -1"));
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>(
            "SELECT count(*) FROM outbox_messages WHERE completed_at IS NOT NULL AND terminal_error = 'ClientDeleted'"));
    }

    [Fact]
    public async Task SoftDeleteDoesNotCancelAnAlreadyStartedDispatch()
    {
        var credit = Assert.IsType<CustomerCredit>(await store.FindActiveCreditAsync("CR-10001"));
        var notification = await store.EnqueueAsync(Draft());
        await using var connection = await database.OpenConnectionAsync();
        await connection.ExecuteAsync("""
            UPDATE notifications SET status = 'Processing' WHERE id = @Id;
            UPDATE outbox_messages SET lease_token = @Token, lease_owner = 'test-worker',
                lease_expires_at = now() + interval '1 minute', dispatch_started_at = now()
            WHERE notification_id = @Id;
            """, new { notification.Id, Token = Guid.NewGuid() });
        Assert.True(await store.SoftDeleteClientAsync(credit.SystemId));
        Assert.Equal("Processing", (await store.FindNotificationAsync(notification.Id))!.Status);
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>(
            "SELECT count(*) FROM outbox_messages WHERE completed_at IS NULL AND dispatch_started_at IS NOT NULL"));
    }

    [Fact]
    public async Task ConcurrentDeletionAndEnqueueCannotLeavePendingWorkForDeletedClient()
    {
        var credit = Assert.IsType<CustomerCredit>(await store.FindActiveCreditAsync("CR-10001"));
        var enqueue = EnqueueOrObserveDeletionAsync();
        await Task.WhenAll(enqueue, store.SoftDeleteClientAsync(credit.SystemId));
        await using var connection = await database.OpenConnectionAsync();
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>(
            "SELECT count(*) FROM outbox_messages WHERE completed_at IS NULL"));
        Assert.Null(await store.FindActiveCreditAsync("CR-10001"));

        async Task EnqueueOrObserveDeletionAsync()
        {
            try
            {
                await store.EnqueueAsync(Draft());
            }
            catch (ActiveClientNotFoundException)
            {
            }
        }
    }

    private static NotificationDraft Draft() => new(-1, "Reminder", 1, "Example reminder", "+12025550101",
        new string('a', 64), "test-request", "Fake");
}
