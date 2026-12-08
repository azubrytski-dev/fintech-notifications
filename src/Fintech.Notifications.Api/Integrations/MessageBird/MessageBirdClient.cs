using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Fintech.Notifications.Api.Models;
using Microsoft.Extensions.Options;

namespace Fintech.Notifications.Api.Integrations.MessageBird;

public sealed record MessageBirdResponse(SmsStatus Status, string? MessageId, string ProviderResponse);

public sealed class MessageBirdClient(HttpClient client, IOptions<MessageBirdOptions> options)
{
    public async Task<MessageBirdResponse> SendAsync(string recipient, string body, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://rest.messagebird.com/messages");
        request.Headers.Authorization = new AuthenticationHeaderValue("AccessKey", options.Value.ApiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Content = JsonContent.Create(new
        {
            recipients = MessageBirdRecipient.Parse(recipient),
            originator = options.Value.Originator,
            body
        });

        try
        {
            using var response = await client.SendAsync(request, cancellationToken);
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            var statusCode = (int)response.StatusCode;
            string? messageId = null;
            var hasErrors = false;
            try
            {
                using var json = JsonDocument.Parse(responseBody);
                var root = json.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (root.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
                        && id.GetString() is { Length: > 0 and <= 128 } value
                        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
                    {
                        messageId = value;
                    }

                    if (root.TryGetProperty("errors", out var errors))
                    {
                        hasErrors = errors.ValueKind != JsonValueKind.Array || errors.GetArrayLength() > 0;
                    }
                }
            }
            catch (JsonException) { /* Keep the response; an unparseable success is ambiguous. */ }

            var status = response.IsSuccessStatusCode && messageId is not null && !hasErrors
                ? SmsStatus.Accepted
                : messageId is null && statusCode is 400 or 401 or 402 or 403 or 404 or 405 or 413 or 414 or 415 or 422 or 429
                    ? SmsStatus.Failed
                    : SmsStatus.Unknown;
            return new MessageBirdResponse(status, messageId, JsonSerializer.Serialize(new { httpStatus = statusCode, body = responseBody }));
        }
        catch (OperationCanceledException)
        {
            // Once sending has begun, either timeout or cancellation can hide an accepted request.
            return new MessageBirdResponse(SmsStatus.Unknown, null, JsonSerializer.Serialize(new
            {
                error = cancellationToken.IsCancellationRequested ? "RequestCancelled" : "MessageBirdTimeout"
            }));
        }
        catch (HttpRequestException)
        {
            return new MessageBirdResponse(SmsStatus.Unknown, null, "{\"error\":\"MessageBirdTransportError\"}");
        }
    }
}
