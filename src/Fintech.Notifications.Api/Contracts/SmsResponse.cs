using Fintech.Notifications.Api.Models;

namespace Fintech.Notifications.Api.Contracts;

public sealed record SmsResponse(Guid Id, int CustomerId, int TemplateId, SmsStatus Status,
    string? ProviderMessageId, string? ProviderResponse, DateTime CreatedAt, DateTime? ProcessedAt)
{
    public static SmsResponse From(SmsMessage message) => new(message.Id, message.CustomerId, message.TemplateId,
        message.Status, message.ProviderMessageId, message.ProviderResponse, message.CreatedAt, message.ProcessedAt);
}
