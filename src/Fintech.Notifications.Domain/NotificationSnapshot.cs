namespace Fintech.Notifications.Domain;

public sealed record NotificationSnapshot
{
    public NotificationSnapshot(TemplateCode templateCode, int templateVersion, string recipient, string body)
    {
        if (!Enum.IsDefined(templateCode) || templateVersion < 1 || string.IsNullOrWhiteSpace(body))
        {
            throw new DomainValidationException(nameof(body), "Notification snapshot is invalid.");
        }

        CreditDetails.ValidatePhoneNumber(recipient);
        TemplateCode = templateCode;
        TemplateVersion = templateVersion;
        Recipient = recipient;
        Body = body;
    }

    public TemplateCode TemplateCode { get; }
    public int TemplateVersion { get; }
    public string Recipient { get; }
    public string Body { get; }
}
