namespace Fintech.Notifications.Application.Dispatching;

public interface ISmsGateway
{
    string ProviderMode { get; }
    Task<SmsResult> SendAsync(SmsMessage message, CancellationToken cancellationToken);
}

public sealed record SmsMessage(Guid NotificationId, int AttemptNumber, string Recipient, string Body);

public enum SmsOutcome
{
    Accepted,
    RetryableFailure,
    PermanentFailure,
    Unknown
}

public sealed record SmsResult
{
    private SmsResult(SmsOutcome outcome, string? messageId, string? errorCode, int? httpStatus, TimeSpan? retryAfter)
    {
        Outcome = outcome;
        MessageId = messageId;
        ErrorCode = errorCode;
        HttpStatus = httpStatus;
        RetryAfter = retryAfter;
    }

    public SmsOutcome Outcome { get; }
    public string? MessageId { get; }
    public string? ErrorCode { get; }
    public int? HttpStatus { get; }
    public TimeSpan? RetryAfter { get; }

    public static SmsResult Accepted(string messageId, int httpStatus = 202)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        return new SmsResult(SmsOutcome.Accepted, messageId, null, httpStatus, null);
    }

    public static SmsResult Retryable(string errorCode, int? httpStatus = null, TimeSpan? retryAfter = null) =>
        new(SmsOutcome.RetryableFailure, null, errorCode, httpStatus, retryAfter);

    public static SmsResult Failed(string errorCode, int? httpStatus = null) =>
        new(SmsOutcome.PermanentFailure, null, errorCode, httpStatus, null);

    public static SmsResult Unknown(string errorCode, int? httpStatus = null, string? messageId = null) =>
        new(SmsOutcome.Unknown, messageId, errorCode, httpStatus, null);
}
