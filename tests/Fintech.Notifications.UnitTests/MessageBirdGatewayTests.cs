using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Fintech.Notifications.Application.Dispatching;
using Fintech.Notifications.Infrastructure.Sms;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Fintech.Notifications.UnitTests;

public sealed class MessageBirdGatewayTests
{
    [Fact]
    public async Task SendsSingleRecipientJsonWithAuthenticationWithoutRetainingResponseSecrets()
    {
        var options = Options();
        var message = Message();
        var handler = new StubHandler(async (request, token) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://rest.messagebird.com/messages", request.RequestUri!.AbsoluteUri);
            Assert.Equal("AccessKey", request.Headers.Authorization!.Scheme);
            Assert.Equal(options.ApiKey, request.Headers.Authorization.Parameter);
            Assert.Contains(request.Headers.Accept, item => item.MediaType == "application/json");
            Assert.Equal("application/json", request.Content!.Headers.ContentType!.ToString());
            using var payload = JsonDocument.Parse(await request.Content.ReadAsStringAsync(token));
            var json = payload.RootElement;
            Assert.Equal(3, json.EnumerateObject().Count());
            Assert.Equal(JsonValueKind.Number, json.GetProperty("recipients").ValueKind);
            Assert.Equal(12025550101L, json.GetProperty("recipients").GetInt64());
            Assert.Equal(message.Body, json.GetProperty("body").GetString());
            Assert.Equal("MessageBird", json.GetProperty("originator").GetString());
            return Response(201, JsonSerializer.Serialize(new
            {
                id = "provider-message-id", body = message.Body, access_key = options.ApiKey,
                recipients = new[] { message.Recipient }
            }));
        });
        using var gateway = new MessageBirdSmsGateway(new HttpClient(handler), options);
        var result = await gateway.SendAsync(message, default);

        Assert.Equal(SmsOutcome.Accepted, result.Outcome);
        Assert.Equal("provider-message-id", result.MessageId);
        Assert.Equal(201, result.HttpStatus);
        Assert.Equal("MessageBirdTest", gateway.ProviderMode);
        Assert.Equal(1, handler.Calls);
        var serialized = JsonSerializer.Serialize(result);
        Assert.DoesNotContain(options.ApiKey, serialized);
        Assert.DoesNotContain(message.Body, serialized);
        Assert.DoesNotContain(message.Recipient, serialized);
    }

    [Theory]
    [InlineData(401, SmsOutcome.PermanentFailure)]
    [InlineData(422, SmsOutcome.PermanentFailure)]
    [InlineData(408, SmsOutcome.Unknown)]
    [InlineData(409, SmsOutcome.Unknown)]
    [InlineData(500, SmsOutcome.Unknown)]
    [InlineData(503, SmsOutcome.Unknown)]
    public async Task ClassifiesResponsesWithoutImplicitPostRetriesOrRawErrorDescriptions(int status, SmsOutcome expected)
    {
        var handler = new StubHandler((_, _) => Task.FromResult(Response(status,
            """{"errors":[{"code":10,"description":"private-provider-diagnostic","parameter":"private-value"}]}""")));
        using var gateway = new MessageBirdSmsGateway(new HttpClient(handler), Options());
        var result = await gateway.SendAsync(Message(), default);

        Assert.Equal(expected, result.Outcome);
        Assert.Equal(status, result.HttpStatus);
        Assert.DoesNotContain("private", result.ErrorCode!);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("<html>unexpected response</html>")]
    [InlineData("{\"id\":\"provider-id\",\"errors\":[{\"code\":99}]}")]
    public async Task AmbiguousSuccessResponsesAreUnknown(string body)
    {
        var handler = new StubHandler((_, _) => Task.FromResult(Response(201, body)));
        using var gateway = new MessageBirdSmsGateway(new HttpClient(handler), Options());
        var result = await gateway.SendAsync(Message(), default);

        Assert.Equal(SmsOutcome.Unknown, result.Outcome);
        Assert.Equal(201, result.HttpStatus);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyRateLimitRejectionsAreRetryableAndBothRetryAfterFormatsAreSupported(bool dateHeader)
    {
        var handler = new StubHandler((_, _) =>
        {
            var response = Response(429, "ignored response body");
            response.Headers.RetryAfter = dateHeader
                ? new RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddSeconds(30))
                : new RetryConditionHeaderValue(TimeSpan.FromSeconds(30));
            return Task.FromResult(response);
        });
        using var gateway = new MessageBirdSmsGateway(new HttpClient(handler), Options());
        var result = await gateway.SendAsync(Message(), default);

        Assert.Equal(SmsOutcome.RetryableFailure, result.Outcome);
        Assert.InRange(result.RetryAfter!.Value.TotalSeconds, 20, 31);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task TransportErrorsAreUnknownAndDoNotExposeExceptionMessages()
    {
        var handler = new StubHandler((_, _) => throw new HttpRequestException("private transport diagnostic"));
        using var gateway = new MessageBirdSmsGateway(new HttpClient(handler), Options());
        var result = await gateway.SendAsync(Message(), default);
        Assert.Equal(SmsOutcome.Unknown, result.Outcome);
        Assert.Equal("MessageBirdTransportError", result.ErrorCode);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task TimeoutIsUnknownWhileCallerCancellationPropagates()
    {
        var handler = new StubHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return Response(201, "{}");
        });
        using var gateway = new MessageBirdSmsGateway(new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(50) }, Options());
        var result = await gateway.SendAsync(Message(), default);
        Assert.Equal(SmsOutcome.Unknown, result.Outcome);
        Assert.Equal("MessageBirdTimeout", result.ErrorCode);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gateway.SendAsync(Message(), cancellation.Token));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public void ServerConfigurationSupportsMessageBirdEnvironmentNamesAndExistingSmsSettings()
    {
        var key = "test_" + Guid.NewGuid().ToString("N");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Sms:ApiKey"] = "test_" + Guid.NewGuid().ToString("N"),
            ["Sms:Originator"] = "Legacy",
            ["MESSAGEBIRD_API_KEY"] = key,
            ["MESSAGEBIRD_ORIGINATOR"] = "MessageBird"
        }).Build();
        var options = MessageBirdOptions.FromConfiguration(configuration);
        options.Validate();
        Assert.Equal(key, options.ApiKey);
        Assert.Equal("MessageBird", options.Originator);
    }

    [Theory]
    [InlineData("+12025550101")]
    [InlineData("12025550101")]
    public void InternationalRecipientsAreSerializedAsNumericMsisdns(string recipient)
    {
        Assert.Equal(12025550101L, MessageBirdRecipient.Parse(recipient));
    }

    [Fact]
    public void LiveOrMissingKeysAreRejectedWithoutEchoingThem()
    {
        var options = Options();
        options.ApiKey = Guid.NewGuid().ToString("N");
        var error = Assert.Throws<InvalidOperationException>(options.Validate);
        Assert.DoesNotContain(options.ApiKey, error.Message);
        options.ApiKey = "";
        Assert.Throws<InvalidOperationException>(options.Validate);
    }

    private static MessageBirdOptions Options() => new() { ApiKey = "test_" + Guid.NewGuid().ToString("N"), Originator = "MessageBird" };
    private static SmsMessage Message() => new(Guid.NewGuid(), 1, "+12025550101", "Hello Alex & Co, amount 12.50 — due 2030-01-15.");
    private static HttpResponseMessage Response(int status, string body) => new((HttpStatusCode)status) { Content = new StringContent(body) };

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        private int calls;
        public int Calls => Volatile.Read(ref calls);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref calls);
            return send(request, cancellationToken);
        }
    }
}
