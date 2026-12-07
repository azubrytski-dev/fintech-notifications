using System.Text.Json;
using Fintech.Notifications.Api.Data;
using Fintech.Notifications.Api.Integrations.MessageBird;
using Fintech.Notifications.Api.Models;
using Fintech.Notifications.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Fintech.Notifications.UnitTests;

public sealed class SmsServiceTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private DbContextOptions<AppDbContext> _options = null!;
    private AppDbContext db = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;
        db = new AppDbContext(_options);
        await db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync() { await db.DisposeAsync(); await _connection.DisposeAsync(); }

    [Theory]
    [InlineData(201, "{\"id\":\"bird-123\"}", SmsStatus.Accepted)]
    [InlineData(422, "{\"errors\":[{\"code\":9}]}", SmsStatus.Failed)]
    [InlineData(503, "upstream error", SmsStatus.Unknown)]
    [InlineData(201, "{}", SmsStatus.Unknown)]
    public async Task PendingIsCommittedBeforeHttpAndFinalResponseIsPersisted(int status, string response, SmsStatus expected)
    {
        var handler = new TestHttpHandler(async (_, _) =>
        {
            await using var observer = new AppDbContext(_options);
            var pending = await observer.SmsMessages.SingleAsync();
            Assert.Equal(SmsStatus.Pending, pending.Status);
            Assert.Null(pending.ProcessedAt);
            Assert.Null(db.Database.CurrentTransaction);
            return TestHttpHandler.Response(status, response);
        });
        using var http = new HttpClient(handler);
        var message = await Service(http).SendAsync(" CR-001 ", TemplateType.Reminder, CancellationToken.None);
        db.ChangeTracker.Clear();
        var stored = await db.SmsMessages.SingleAsync();
        Assert.Equal(message.Id, stored.Id);
        Assert.Equal(expected, stored.Status);
        Assert.NotNull(stored.ProcessedAt);
        Assert.Equal("+12025550101", stored.Recipient);
        Assert.Contains("125.50", stored.Body);
        using var json = JsonDocument.Parse(stored.ProviderResponse!);
        Assert.Equal(status, json.RootElement.GetProperty("httpStatus").GetInt32());
        Assert.Equal(response, json.RootElement.GetProperty("body").GetString());
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task UnknownCustomerDoesNotCreateMessageOrCallProvider()
    {
        var handler = new TestHttpHandler((_, _) => throw new Exception("Must not send"));
        using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => Service(http).SendAsync("missing", TemplateType.Reminder, CancellationToken.None));
        Assert.Empty(await db.SmsMessages.ToListAsync());
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task MissingTemplateDoesNotCreateMessageOrCallProvider()
    {
        db.SmsTemplates.Remove(await db.SmsTemplates.SingleAsync(x => x.Type == TemplateType.Reminder));
        await db.SaveChangesAsync();
        var handler = new TestHttpHandler((_, _) => throw new Exception("Must not send"));
        using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => Service(http).SendAsync("CR-001", TemplateType.Reminder, CancellationToken.None));
        Assert.Empty(await db.SmsMessages.ToListAsync());
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task InvalidTemplateDoesNotCreateMessageOrCallProvider()
    {
        (await db.SmsTemplates.SingleAsync(x => x.Type == TemplateType.Reminder)).Body = "{Unsupported}";
        await db.SaveChangesAsync();
        var handler = new TestHttpHandler((_, _) => throw new Exception("Must not send"));
        using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<FormatException>(() => Service(http).SendAsync("CR-001", TemplateType.Reminder, CancellationToken.None));
        Assert.Empty(await db.SmsMessages.ToListAsync());
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task HistoryRetainsRecipientAndBodyAfterCustomerAndTemplateChanges()
    {
        var handler = new TestHttpHandler((_, _) => Task.FromResult(TestHttpHandler.Response(201, "{\"id\":\"bird-123\"}")));
        using var http = new HttpClient(handler);
        var service = Service(http);
        var sent = await service.SendAsync("CR-001", TemplateType.Reminder, CancellationToken.None);
        var body = sent.Body;
        var customer = await db.Customers.FindAsync(1);
        customer!.Name = "Changed";
        customer.PhoneNumber = "+12025550999";
        (await db.SmsTemplates.FindAsync(1))!.Body = "Changed";
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var history = await service.GetForCustomerAsync("CR-001", CancellationToken.None);
        Assert.Single(history);
        Assert.Equal(body, history[0].Body);
        Assert.Equal("+12025550101", history[0].Recipient);
        Assert.Equal(sent.Id, (await service.GetAsync(sent.Id, CancellationToken.None))!.Id);
        Assert.Empty(await service.GetForCustomerAsync("CR-002", CancellationToken.None));
    }

    [Fact]
    public async Task CancellationDuringSendPersistsUnknownDespiteCancelledCaller()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = new TestHttpHandler((_, ct) =>
        {
            cancellation.Cancel();
            ct.ThrowIfCancellationRequested();
            throw new Exception("Unreachable");
        });
        using var http = new HttpClient(handler);
        var message = await Service(http).SendAsync("CR-001", TemplateType.Reminder, cancellation.Token);
        db.ChangeTracker.Clear();
        var stored = await db.SmsMessages.SingleAsync(CancellationToken.None);
        Assert.Equal(SmsStatus.Unknown, stored.Status);
        Assert.Contains("RequestCancelled", stored.ProviderResponse!);
        Assert.NotNull(stored.ProcessedAt);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task NetworkFailurePersistsUnknown()
    {
        var handler = new TestHttpHandler((_, _) => throw new HttpRequestException());
        using var http = new HttpClient(handler);
        await Service(http).SendAsync("CR-001", TemplateType.Reminder, CancellationToken.None);
        db.ChangeTracker.Clear();
        var stored = await db.SmsMessages.SingleAsync();
        Assert.Equal(SmsStatus.Unknown, stored.Status);
        Assert.Contains("MessageBirdTransportError", stored.ProviderResponse!);
    }

    [Fact]
    public async Task DatabaseRejectsDuplicateCreditNumbersAndTemplateTypes()
    {
        db.Customers.Add(new Customer { CreditNumber = "CR-001", Name = "Duplicate", PhoneNumber = "+12025550103", DueDate = new DateOnly(2030, 1, 1) });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        db.SmsTemplates.Add(new SmsTemplate { Type = TemplateType.Reminder, Body = "Duplicate" });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task DatabasePreservesReferencesForHistoricalMessages()
    {
        var handler = new TestHttpHandler((_, _) => Task.FromResult(TestHttpHandler.Response(201, "{\"id\":\"bird-123\"}")));
        using var http = new HttpClient(handler);
        await Service(http).SendAsync("CR-001", TemplateType.Reminder, CancellationToken.None);
        db.ChangeTracker.Clear();
        db.Customers.Remove((await db.Customers.FindAsync(1))!);
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    private SmsService Service(HttpClient http) => new(db, new TemplateRenderer(),
        new MessageBirdClient(http, Options.Create(MessageBirdClientTests.TestOptions())), NullLogger<SmsService>.Instance);
}
