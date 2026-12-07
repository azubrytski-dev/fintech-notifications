using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Fintech.Notifications.Application.Dispatching;

namespace Fintech.Notifications.Infrastructure.Sms;

public sealed class MessageBirdSmsGateway : ISmsGateway, IDisposable
{
    private readonly HttpClient client;
    private readonly string apiKey;
    private readonly string originator;

    public MessageBirdSmsGateway(HttpClient client, MessageBirdOptions options)
    {
        options.Validate();
        this.client = client;
        client.MaxResponseContentBufferSize = 65536;
        apiKey = options.ApiKey;
        originator = options.Originator;
    }

    public string ProviderMode => "MessageBirdTest";

    public async Task<SmsResult> SendAsync(SmsMessage message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://rest.messagebird.com/messages");
        request.Headers.Authorization = new AuthenticationHeaderValue("AccessKey", apiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Content = JsonContent.Create(new
        {
            recipients = MessageBirdRecipient.Parse(message.Recipient),
            originator,
            body = message.Body
        }, mediaType: new MediaTypeHeaderValue("application/json"));

        try
        {
            using var response = await client.SendAsync(request, cancellationToken);
            var status = (int)response.StatusCode;
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var retry = response.Headers.RetryAfter;
                var retryAfter = retry?.Delta ?? (retry?.Date - DateTimeOffset.UtcNow);
                return SmsResult.Retryable("MessageBirdRateLimited", status,
                    retryAfter > TimeSpan.Zero ? retryAfter : null);
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            using var document = ParseResponse(body);
            var root = document?.RootElement;
            var messageId = ReadMessageId(root);
            var hasErrors = root is { ValueKind: JsonValueKind.Object }
                && root.Value.TryGetProperty("errors", out var errors)
                && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0;

            if (response.IsSuccessStatusCode)
            {
                return messageId is not null && !hasErrors
                    ? SmsResult.Accepted(messageId, status)
                    : SmsResult.Unknown("MessageBirdInvalidResponse", status, messageId);
            }

            if (messageId is not null)
            {
                return SmsResult.Unknown("MessageBirdConflictingResponse", status, messageId);
            }

            if (status is 400 or 401 or 402 or 403 or 404 or 405 or 413 or 414 or 415 or 422)
            {
                return SmsResult.Failed(ReadErrorCode(root) ?? $"MessageBirdHttp{status}", status);
            }

            return SmsResult.Unknown($"MessageBirdHttp{status}", status, messageId);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return SmsResult.Unknown("MessageBirdTimeout");
        }
        catch (HttpRequestException)
        {
            return SmsResult.Unknown("MessageBirdTransportError");
        }
    }

    public void Dispose() => client.Dispose();

    private static JsonDocument? ParseResponse(string body)
    {
        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? ReadMessageId(JsonElement? root)
    {
        if (root is not { ValueKind: JsonValueKind.Object }
            || !root.Value.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var value = id.GetString();
        return value is { Length: > 0 and <= 128 }
            && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_') ? value : null;
    }

    private static string? ReadErrorCode(JsonElement? root)
    {
        if (root is not { ValueKind: JsonValueKind.Object }
            || !root.Value.TryGetProperty("errors", out var errors) || errors.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var error in errors.EnumerateArray())
        {
            if (error.ValueKind == JsonValueKind.Object && error.TryGetProperty("code", out var code)
                && code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out var number) && number is > 0 and <= 99999)
            {
                return "MessageBirdError" + number.ToString(CultureInfo.InvariantCulture);
            }
        }

        return null;
    }
}
