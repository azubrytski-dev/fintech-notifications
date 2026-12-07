using System.Text.Json;
using Fintech.Notifications.Api.Integrations.MessageBird;
using Fintech.Notifications.Api.Models;
using Microsoft.Extensions.Options;
using Xunit;

namespace Fintech.Notifications.UnitTests;

public sealed class MessageBirdClientTests
{
    internal static MessageBirdOptions TestOptions() => new() { ApiKey = "test_" + Guid.NewGuid().ToString("N"), Originator = "MessageBird" };

    [Fact]
    public async Task SendsExistingJsonContractWithAccessKeyAndPreservesResponse()
    {
        var options = TestOptions();
        var handler = new TestHttpHandler(async (request, ct) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://rest.messagebird.com/messages", request.RequestUri!.AbsoluteUri);
            Assert.Equal("AccessKey", request.Headers.Authorization!.Scheme);
            Assert.Equal(options.ApiKey, request.Headers.Authorization.Parameter);
            Assert.Contains(request.Headers.Accept, x => x.MediaType == "application/json");
            Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);
            using var payload = JsonDocument.Parse(await request.Content.ReadAsStringAsync(ct));
            Assert.Equal(3, payload.RootElement.EnumerateObject().Count());
            Assert.Equal(12025550101L, payload.RootElement.GetProperty("recipients").GetInt64());
            Assert.Equal("MessageBird", payload.RootElement.GetProperty("originator").GetString());
            Assert.Equal("Hello Alex & Co", payload.RootElement.GetProperty("body").GetString());
            return TestHttpHandler.Response(201, "{\"id\":\"bird-123\"}");
        });
        using var http = new HttpClient(handler);
        var result = await new MessageBirdClient(http, Options.Create(options)).SendAsync("+12025550101", "Hello Alex & Co", CancellationToken.None);
        Assert.Equal(SmsStatus.Accepted, result.Status);
        Assert.Equal("bird-123", result.MessageId);
        using var response = JsonDocument.Parse(result.ProviderResponse);
        Assert.Equal(201, response.RootElement.GetProperty("httpStatus").GetInt32());
        Assert.Equal("{\"id\":\"bird-123\"}", response.RootElement.GetProperty("body").GetString());
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(401, "{\"errors\":[{\"code\":2}]}", SmsStatus.Failed)]
    [InlineData(422, "{}", SmsStatus.Failed)]
    [InlineData(429, "{}", SmsStatus.Failed)]
    [InlineData(408, "{}", SmsStatus.Unknown)]
    [InlineData(500, "{}", SmsStatus.Unknown)]
    [InlineData(302, "{}", SmsStatus.Unknown)]
    [InlineData(201, "{}", SmsStatus.Unknown)]
    [InlineData(201, "not-json", SmsStatus.Unknown)]
    [InlineData(201, "[]", SmsStatus.Unknown)]
    [InlineData(201, "{\"id\":\"bird-123\",\"errors\":[{}]}", SmsStatus.Unknown)]
    [InlineData(400, "{\"id\":\"bird-123\"}", SmsStatus.Unknown)]
    public async Task ClassifiesResponsesAndNeverRetries(int status, string body, SmsStatus expected)
    {
        var handler = new TestHttpHandler((_, _) => Task.FromResult(TestHttpHandler.Response(status, body)));
        using var http = new HttpClient(handler);
        var result = await new MessageBirdClient(http, Options.Create(TestOptions())).SendAsync("+12025550101", "test", CancellationToken.None);
        Assert.Equal(expected, result.Status);
        Assert.Equal(1, handler.Calls);
        using var response = JsonDocument.Parse(result.ProviderResponse);
        Assert.Equal(body, response.RootElement.GetProperty("body").GetString());
    }

    [Fact]
    public async Task NetworkFailureIsUnknownWithoutExposingException()
    {
        var handler = new TestHttpHandler((_, _) => throw new HttpRequestException("private transport information"));
        using var http = new HttpClient(handler);
        var result = await new MessageBirdClient(http, Options.Create(TestOptions())).SendAsync("+12025550101", "test", CancellationToken.None);
        Assert.Equal(SmsStatus.Unknown, result.Status);
        Assert.Contains("MessageBirdTransportError", result.ProviderResponse);
        Assert.DoesNotContain("private", result.ProviderResponse);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task TimeoutIsUnknownAndNotRetried()
    {
        var handler = new TestHttpHandler(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return TestHttpHandler.Response(201, "{}");
        });
        using var http = new HttpClient(handler);
        http.Timeout = TimeSpan.FromMilliseconds(50);
        var result = await new MessageBirdClient(http, Options.Create(TestOptions())).SendAsync("+12025550101", "test", CancellationToken.None);
        Assert.Equal(SmsStatus.Unknown, result.Status);
        Assert.Contains("MessageBirdTimeout", result.ProviderResponse);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData("+12025550101")]
    [InlineData("12025550101")]
    public void RecipientSupportsInternationalNumbers(string recipient) => Assert.Equal(12025550101L, MessageBirdRecipient.Parse(recipient));

    [Theory]
    [InlineData("")]
    [InlineData("012345")]
    [InlineData("+123 456")]
    public void InvalidRecipientFailsBeforeSending(string recipient) => Assert.Throws<ArgumentException>(() => MessageBirdRecipient.Parse(recipient));

    [Fact]
    public void OnlyPrivateTestKeysAreAllowed()
    {
        var options = TestOptions();
        options.Validate();
        options.ApiKey = Guid.NewGuid().ToString("N");
        Assert.Throws<InvalidOperationException>(options.Validate);
        options.ApiKey = "";
        Assert.Throws<InvalidOperationException>(options.Validate);
    }
}
