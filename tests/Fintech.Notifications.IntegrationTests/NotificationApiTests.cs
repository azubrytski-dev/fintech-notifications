using System.Net;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Text.Json;
using Dapper;
using Fintech.Notifications.Api.Endpoints;
using Fintech.Notifications.Application.Dispatching;
using Fintech.Notifications.Infrastructure.Sms;
using Fintech.Notifications.Migrations;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Fintech.Notifications.IntegrationTests;

public sealed class NotificationApiTests : IAsyncLifetime
{
    private readonly string databaseName = $"test_api_{Guid.NewGuid():N}";
    private NpgsqlDataSource admin = null!;
    private NpgsqlDataSource database = null!;
    private WebApplicationFactory<Program> factory = null!;
    private HttpClient client = null!;
    private string applicationConnectionString = "";

    public async Task InitializeAsync()
    {
        var connectionString = Environment.GetEnvironmentVariable("TEST_DATABASE_CONNECTION_STRING")
            ?? throw new InvalidOperationException("Set TEST_DATABASE_CONNECTION_STRING for PostgreSQL integration tests.");
        admin = NpgsqlDataSource.Create(connectionString);
        await using var connection = await admin.OpenConnectionAsync();
        await connection.ExecuteAsync($"CREATE DATABASE {databaseName}");
        var settings = new NpgsqlConnectionStringBuilder(connectionString) { Database = databaseName };
        applicationConnectionString = settings.ConnectionString;
        database = NpgsqlDataSource.Create(settings.ConnectionString);
        var migrator = new DatabaseMigrator(database);
        await migrator.MigrateAsync();
        await migrator.SeedDevelopmentAsync();
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("ConnectionStrings:Notifications", settings.ConnectionString);
            builder.UseSetting("Sms:Provider", "Fake");
            builder.UseSetting("Sms:Mode", "Test");
            builder.UseSetting("Dispatcher:Enabled", "false");
        });
        client = factory.CreateClient();
    }

    public async Task DisposeAsync()
    {
        client?.Dispose();
        if (factory is not null)
        {
            await factory.DisposeAsync();
        }

        if (database is not null)
        {
            await database.DisposeAsync();
        }

        if (admin is not null)
        {
            await using var connection = await admin.OpenConnectionAsync();
            await connection.ExecuteAsync($"DROP DATABASE IF EXISTS {databaseName} WITH (FORCE)");
            await admin.DisposeAsync();
        }
    }

    [Fact]
    public async Task ConcurrentCanonicalRequestsCreateOneSnapshotAndOneWorkItem()
    {
        var responses = await Task.WhenAll(Enumerable.Range(0, 12).Select(index =>
            SendAsync("same-key", index % 2 == 0 ? "CR-10001" : " CR-10001 ", "Reminder")));
        try
        {
            var accepted = new List<NotificationAcceptedResponse>();
            foreach (var response in responses)
            {
                Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
                var body = (await response.Content.ReadFromJsonAsync<NotificationAcceptedResponse>())!;
                Assert.Equal(body.StatusUrl, response.Headers.Location!.OriginalString);
                Assert.Equal("Fake", body.ProviderMode);
                accepted.Add(body);
            }

            var id = Assert.Single(accepted.Select(result => result.Id).Distinct());
            await using var connection = await database.OpenConnectionAsync();
            Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM notifications"));
            Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM outbox_messages"));
            Assert.Equal("Hello Example Customer, payment of 1250.00 for credit CR-10001 is due on 2030-01-15.",
                await connection.ExecuteScalarAsync<string>("SELECT rendered_body FROM notifications WHERE id = @Id", new { Id = id }));
            using var status = await client.GetAsync($"/api/notifications/{id}");
            Assert.Equal(HttpStatusCode.OK, status.StatusCode);
            var json = await status.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("Queued", json.GetProperty("status").GetString());
            Assert.Equal(0, json.GetProperty("attemptCount").GetInt32());
            Assert.False(json.TryGetProperty("recipient", out _));
            Assert.False(json.TryGetProperty("body", out _));
            Assert.False(json.TryGetProperty("idempotencyKey", out _));
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
    }

    [Fact]
    public async Task ReplaySurvivesTemplateChangesAndClientDeletionWithoutRenderingAgain()
    {
        using var first = await SendAsync("original-key", "CR-10001", "Reminder");
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        var original = (await first.Content.ReadFromJsonAsync<NotificationAcceptedResponse>())!;
        await using var connection = await database.OpenConnectionAsync();
        await connection.ExecuteAsync("UPDATE notification_templates SET body = '{unsupported}', is_active = false WHERE code = 'Reminder'");
        using var deletion = await client.DeleteAsync("/api/clients/a0000000-0000-4000-8000-000000000001");
        Assert.Equal(HttpStatusCode.NoContent, deletion.StatusCode);

        using var replay = await SendAsync("original-key", "CR-10001", "Reminder");
        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        var body = (await replay.Content.ReadFromJsonAsync<NotificationAcceptedResponse>())!;
        Assert.Equal(original.Id, body.Id);
        Assert.Equal("Cancelled", body.Status);
        using var newSend = await SendAsync("new-key", "CR-10001", "Termination");
        Assert.Equal(HttpStatusCode.NotFound, newSend.StatusCode);
        using var conflict = await SendAsync("original-key", "CR-10001", "Termination");
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("application/problem+json", conflict.Content.Headers.ContentType!.MediaType);
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM notifications"));
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM clients WHERE system_id IS NULL AND deleted_at IS NOT NULL"));
    }

    [Fact]
    public async Task ConcurrentConflictingPayloadsHaveOneWinner()
    {
        var responses = await Task.WhenAll(SendAsync("racing-key", "CR-10001", "Reminder"),
            SendAsync("racing-key", "CR-10001", "PaymentNotice"));
        try
        {
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Accepted);
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
            await using var connection = await database.OpenConnectionAsync();
            Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM notifications"));
            Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM outbox_messages"));
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
    }

    [Fact]
    public async Task MessageBirdAdapterRetriesOnlyRejectedWorkAndPersistsOnlyAllowlistedResults()
    {
        var key = "test_" + Guid.NewGuid().ToString("N");
        using var handler = new MessageBirdStubHandler(key);
        await using var providerFactory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("ConnectionStrings:Notifications", applicationConnectionString);
            builder.UseSetting("Sms:Provider", "MessageBird");
            builder.UseSetting("Sms:Mode", "Test");
            builder.UseSetting("Sms:ApiKey", key);
            builder.UseSetting("Sms:Originator", "MessageBird");
            builder.UseSetting("MESSAGEBIRD_API_KEY", key);
            builder.UseSetting("MESSAGEBIRD_ORIGINATOR", "MessageBird");
            builder.UseSetting("Dispatcher:Enabled", "true");
            builder.UseSetting("Dispatcher:PollDelayMilliseconds", "50");
            builder.ConfigureServices(services => services.AddHttpClient<ISmsGateway, MessageBirdSmsGateway>()
                .ConfigurePrimaryHttpMessageHandler(() => handler).RemoveAllLoggers());
        });
        using var providerClient = providerFactory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/notifications")
        {
            Content = JsonContent.Create(new RequestNotificationRequest("CR-10001", "Reminder"))
        };
        request.Headers.Add("Idempotency-Key", "provider-flow");
        using var accepted = await providerClient.SendAsync(request);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var acceptance = (await accepted.Content.ReadFromJsonAsync<NotificationAcceptedResponse>())!;
        Assert.Equal("MessageBirdTest", acceptance.ProviderMode);
        await WaitForStatusAsync("RetryScheduled");
        Assert.Equal(1, handler.Calls);
        await using var connection = await database.OpenConnectionAsync();
        await connection.ExecuteAsync("UPDATE outbox_messages SET available_at = clock_timestamp() - interval '1 second'");
        var submitted = await WaitForStatusAsync("Submitted");
        Assert.Equal(2, handler.Calls);
        Assert.Equal(2, submitted.AttemptCount);
        Assert.Equal("stub-provider-message", submitted.ProviderMessageId);
        var response = await connection.ExecuteScalarAsync<string>("SELECT latest_provider_response::text FROM credits");
        Assert.DoesNotContain(key, response!);
        Assert.DoesNotContain("private-provider-data", response!);
        Assert.DoesNotContain("12025550101", response!);
        Assert.DoesNotContain("Example Customer", response!);
        using var result = JsonDocument.Parse(response!);
        Assert.Equal("MessageBirdTest", result.RootElement.GetProperty("providerMode").GetString());
        Assert.True(result.RootElement.GetProperty("testMode").GetBoolean());
        Assert.False(result.RootElement.GetProperty("simulated").GetBoolean());
        Assert.Equal(201, result.RootElement.GetProperty("httpStatus").GetInt32());
        Assert.Equal(2, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM notification_attempts WHERE finished_at IS NOT NULL"));

        async Task<NotificationStatusResponse> WaitForStatusAsync(string expected)
        {
            for (var attempt = 0; attempt < 200; attempt++)
            {
                var status = (await providerClient.GetFromJsonAsync<NotificationStatusResponse>(acceptance.StatusUrl))!;
                if (status.Status == expected)
                {
                    return status;
                }

                await Task.Delay(25);
            }

            throw new TimeoutException($"Notification did not reach {expected}.");
        }
    }

    private sealed class MessageBirdStubHandler(string key) : HttpMessageHandler
    {
        private int calls;
        public int Calls => Volatile.Read(ref calls);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("https://rest.messagebird.com/messages", request.RequestUri!.AbsoluteUri);
            Assert.Equal(key, request.Headers.Authorization!.Parameter);
            var call = Interlocked.Increment(ref calls);
            var response = new HttpResponseMessage(call == 1 ? HttpStatusCode.TooManyRequests : HttpStatusCode.Created)
            {
                Content = JsonContent.Create(new
                {
                    id = "stub-provider-message", body = "private-provider-data Example Customer",
                    recipient = "12025550101", access_key = key
                })
            };
            if (call == 1)
            {
                response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(60));
            }

            return Task.FromResult(response);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(string key, string creditNumber, string templateCode)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/notifications")
        {
            Content = JsonContent.Create(new RequestNotificationRequest(creditNumber, templateCode))
        };
        request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }
}
