using System.Globalization;
using System.Text.RegularExpressions;
using Fintech.Notifications.Api.Models;

namespace Fintech.Notifications.Api.Services;

public sealed class TemplateRenderer
{
    private static readonly Regex Placeholder = new(@"\{([^{}]*)\}", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public string Render(string template, Customer customer)
    {
        if (string.IsNullOrWhiteSpace(template))
        {
            throw new FormatException("The SMS template is empty.");
        }

        var values = new Dictionary<string, string>
        {
            ["CreditNumber"] = customer.CreditNumber,
            ["Name"] = customer.Name,
            ["Amount"] = customer.Amount.ToString("F2", CultureInfo.InvariantCulture),
            ["DueDate"] = customer.DueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        };
        // Validate the source before replacing, so replacement values are never reinterpreted.
        var remainder = Placeholder.Replace(template, match =>
            values.ContainsKey(match.Groups[1].Value) ? "" : throw new FormatException("Unsupported SMS template placeholder."));
        if (remainder.Contains('{') || remainder.Contains('}'))
        {
            throw new FormatException("Malformed SMS template placeholder.");
        }

        var body = Placeholder.Replace(template, match => values[match.Groups[1].Value]);
        if (body.Contains('{') || body.Contains('}') || body.Length > 1600)
        {
            throw new FormatException("The rendered SMS contains unresolved placeholders or exceeds 1600 characters.");
        }

        return body;
    }
}
