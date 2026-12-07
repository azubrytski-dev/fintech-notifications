using System.Globalization;

namespace Fintech.Notifications.Api.Integrations.MessageBird;

public static class MessageBirdRecipient
{
    public static long Parse(string? recipient)
    {
        var digits = recipient?.Trim();
        if (digits?.StartsWith('+') == true)
        {
            digits = digits[1..];
        }

        if (digits is not { Length: >= 2 and <= 15 } || digits[0] is < '1' or > '9'
            || !digits.All(char.IsAsciiDigit))
        {
            throw new ArgumentException("Recipient must include its country code and 2 to 15 digits, with an optional leading +.", nameof(recipient));
        }

        return long.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture);
    }
}
