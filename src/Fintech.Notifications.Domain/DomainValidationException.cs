namespace Fintech.Notifications.Domain;

public sealed class DomainValidationException(string field, string message) : ArgumentException(message, field)
{
    public string Field { get; } = field;
}
