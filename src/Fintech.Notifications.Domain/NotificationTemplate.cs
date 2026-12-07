namespace Fintech.Notifications.Domain;

public enum TemplateCode
{
    Reminder,
    PaymentNotice,
    Termination
}

public sealed class NotificationTemplate
{
    public NotificationTemplate(TemplateCode code, int version, string body, bool isActive = true)
    {
        if (!Enum.IsDefined(code))
        {
            throw new DomainValidationException(nameof(code), "Template code is unsupported.");
        }

        if (version <= 0)
        {
            throw new DomainValidationException(nameof(version), "Template version must be positive.");
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            throw new DomainValidationException(nameof(body), "Template body is required.");
        }

        Code = code;
        Version = version;
        Body = body;
        IsActive = isActive;
        Parts = ParseBody(body);
    }

    public TemplateCode Code { get; }
    public int Version { get; }
    public string Body { get; }
    public bool IsActive { get; }
    internal IReadOnlyList<TemplatePart> Parts { get; }

    public static TemplateCode ParseCode(string? code) => code switch
    {
        "Reminder" => TemplateCode.Reminder,
        "PaymentNotice" => TemplateCode.PaymentNotice,
        "Termination" => TemplateCode.Termination,
        _ => throw new DomainValidationException(nameof(code), "Template code is unsupported.")
    };

    private static TemplatePart[] ParseBody(string body)
    {
        var parts = new List<TemplatePart>();
        var literalStart = 0;

        for (var index = 0; index < body.Length; index++)
        {
            if (body[index] == '}')
            {
                throw new DomainValidationException(nameof(body), "Template contains an unmatched closing brace.");
            }

            if (body[index] != '{')
            {
                continue;
            }

            if (index > literalStart)
            {
                parts.Add(new TemplatePart(body[literalStart..index], false));
            }

            var end = body.IndexOf('}', index + 1);
            if (end < 0)
            {
                throw new DomainValidationException(nameof(body), "Template contains an unmatched opening brace.");
            }

            var placeholder = body[(index + 1)..end];
            if (placeholder is not ("Creditnumber" or "Name" or "amount" or "dueDate"))
            {
                throw new DomainValidationException(nameof(body), "Template contains an unsupported placeholder.");
            }

            parts.Add(new TemplatePart(placeholder, true));
            index = end;
            literalStart = end + 1;
        }

        if (literalStart < body.Length)
        {
            parts.Add(new TemplatePart(body[literalStart..], false));
        }

        return parts.ToArray();
    }
}

internal readonly record struct TemplatePart(string Value, bool IsPlaceholder);
