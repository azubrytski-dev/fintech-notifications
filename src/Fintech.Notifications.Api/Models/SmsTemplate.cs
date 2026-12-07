namespace Fintech.Notifications.Api.Models;

public enum TemplateType { Reminder, PaymentNotice, Termination }

public sealed class SmsTemplate
{
    public int Id { get; set; }
    public TemplateType Type { get; set; }
    public string Body { get; set; } = "";
}
