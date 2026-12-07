namespace Fintech.Notifications.Api.Integrations.MessageBird;

public sealed class MessageBirdOptions
{
    public string ApiKey { get; set; } = "";
    public string Originator { get; set; } = "";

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
