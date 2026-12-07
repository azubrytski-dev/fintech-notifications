using Microsoft.Extensions.Configuration;

namespace Fintech.Notifications.Infrastructure.Sms;

public sealed class MessageBirdOptions
{
    public string ApiKey { get; set; } = "";
    public string Originator { get; set; } = "";

    public static MessageBirdOptions FromConfiguration(IConfiguration configuration)
    {
        var options = configuration.GetSection("Sms").Get<MessageBirdOptions>() ?? new MessageBirdOptions();
        if (!string.IsNullOrWhiteSpace(configuration["MESSAGEBIRD_API_KEY"]))
        {
            options.ApiKey = configuration["MESSAGEBIRD_API_KEY"]!;
        }

        if (!string.IsNullOrWhiteSpace(configuration["MESSAGEBIRD_ORIGINATOR"]))
        {
            options.Originator = configuration["MESSAGEBIRD_ORIGINATOR"]!;
        }

        return options;
    }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(ApiKey) || !ApiKey.StartsWith("test_", StringComparison.Ordinal)
            || ApiKey.Length <= 5 || ApiKey.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)))
        {
            throw new InvalidOperationException("Sms:ApiKey must be a privately supplied MessageBird test key with the test_ prefix. Live keys are not supported.");
        }

        if (string.IsNullOrWhiteSpace(Originator))
        {
            throw new InvalidOperationException("Sms:Originator is required.");
        }

        var number = Originator.StartsWith('+') ? Originator[1..] : Originator;
        var numeric = number.Length is >= 1 and <= 15 && number[0] is >= '1' and <= '9'
            && number.All(char.IsAsciiDigit);
        var alphanumeric = Originator.Length is >= 1 and <= 11 && Originator.All(char.IsAsciiLetterOrDigit)
            && Originator.Any(char.IsAsciiLetter);
        if (!numeric && !alphanumeric)
        {
            throw new InvalidOperationException("Sms:Originator must be an alphanumeric sender of at most 11 characters or an international phone number.");
        }
    }
}
