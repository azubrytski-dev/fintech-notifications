namespace Fintech.Notifications.Api.Models;

public enum SmsStatus { Pending, Accepted, Failed, Unknown }

public sealed class SmsMessage
{
    public Guid Id { get; set; }
    public int CustomerId { get; set; }
    public int TemplateId { get; set; }
    public string Recipient { get; set; } = "";
    public string Body { get; set; } = "";
    public SmsStatus Status { get; set; }
    public string? ProviderMessageId { get; set; }
    public string? ProviderResponse { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ProcessedAt { get; set; }
}
