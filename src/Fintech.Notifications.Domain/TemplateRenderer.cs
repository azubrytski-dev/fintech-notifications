using System.Globalization;
using System.Text;

namespace Fintech.Notifications.Domain;

public static class TemplateRenderer
{
    public static NotificationSnapshot Render(NotificationTemplate template, CreditDetails credit)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(credit);
        if (!template.IsActive)
        {
            throw new DomainValidationException(nameof(template), "Template is inactive.");
        }

        var body = new StringBuilder(template.Body.Length);
        foreach (var part in template.Parts)
        {
            body.Append(part.IsPlaceholder ? part.Value switch
            {
                "Creditnumber" => credit.CreditNumber,
                "Name" => credit.Name,
                "amount" => credit.Amount.ToString("F2", CultureInfo.InvariantCulture),
                "dueDate" => credit.DueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                _ => throw new InvalidOperationException("Template was not validated.")
            } : part.Value);
        }

        return new NotificationSnapshot(template.Code, template.Version, credit.PhoneNumber, body.ToString());
    }
}
