using System.Net;
using System.Net.Http.Json;
using Fintech.Notifications.Api.Data;
using Fintech.Notifications.Api.Integrations.MessageBird;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Fintech.Notifications.UnitTests;

public sealed class SmsApiTests
{
    [Fact]
    public async Task SendAndBothResultEndpointsReturnPersistedOutcome()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/sms", new { creditNumber = "CR-001", templateType = "Reminder" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(response.Headers.Location);
        var result = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.Equal("Accepted", result.GetProperty("status").GetString());
        Assert.Equal("bird-api-test", result.GetProperty("providerMessageId").GetString());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(response.Headers.Location)).StatusCode);
        var history = await client.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/customers/CR-001/sms");
        Assert.Equal(1, history.GetArrayLength());
        Assert.Equal(result.GetProperty("id").GetString(), history[0].GetProperty("id").GetString());
        Assert.Equal(1, factory.Handler.Calls);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"creditNumber\":\"CR-001\"}")]
    [InlineData("{\"creditNumber\":\"  \",\"templateType\":\"Reminder\"}")]
    [InlineData("{\"creditNumber\":\"CR-001\",\"templateType\":\"Unsupported\"}")]
    [InlineData("{\"creditNumber\":\"CR-001\",\"templateType\":123}")]
    public async Task InvalidRequestReturns400WithoutSending(string json)
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var response = await client.PostAsync("/api/sms", new StringContent(json, System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, factory.Handler.Calls);
    }

    [Fact]
    public async Task MissingResourcesReturn404()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/api/sms", new { creditNumber = "missing", templateType = "Reminder" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/sms/" + Guid.NewGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/customers/missing/sms")).StatusCode);
        Assert.Equal(0, factory.Handler.Calls);
    }

    [Theory]
    [InlineData(false, HttpStatusCode.NotFound)]
    [InlineData(true, HttpStatusCode.UnprocessableEntity)]
    public async Task MissingOrMalformedTemplateReturnsProblemWithoutSending(bool malformed, HttpStatusCode expected)
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var template = await db.SmsTemplates.FindAsync(1);
            if (malformed)
            {
                template!.Body = "{Unsupported}";
            }
            else
            {
                db.SmsTemplates.Remove(template!);
            }

            await db.SaveChangesAsync();
        }
        var response = await client.PostAsJsonAsync("/api/sms", new { creditNumber = "CR-001", templateType = "Reminder" });
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(0, factory.Handler.Calls);
    }

    private sealed class ApiFactory : WebApplicationFactory<Program>
    {
        private readonly SqliteConnection _connection = new("Data Source=:memory:");
        public TestHttpHandler Handler { get; } = new((_, _) => Task.FromResult(TestHttpHandler.Response(201, "{\"id\":\"bird-api-test\"}")));

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            _connection.Open();
            builder.UseEnvironment("Testing");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
                services.AddDbContext<AppDbContext>(options => options.UseSqlite(_connection));
                services.PostConfigure<MessageBirdOptions>(options =>
                {
                    options.ApiKey = MessageBirdClientTests.TestOptions().ApiKey;
                    options.Originator = "MessageBird";
                });
                services.AddHttpClient<MessageBirdClient>().ConfigurePrimaryHttpMessageHandler(() => Handler);
                using var provider = services.BuildServiceProvider();
                using var scope = provider.CreateScope();
                scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
            });
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }
}
