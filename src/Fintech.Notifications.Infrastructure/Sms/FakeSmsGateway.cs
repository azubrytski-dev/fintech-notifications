using Fintech.Notifications.Application.Dispatching;

namespace Fintech.Notifications.Infrastructure.Sms;

public enum FakeSmsScenario
{
    Success,
    RetryOnce,
    PermanentFailure,
    Unknown
}

public sealed class FakeSmsGateway(FakeSmsScenario scenario = FakeSmsScenario.Success) : ISmsGateway
{
    public string ProviderMode => "Fake";

    public Task<SmsResult> SendAsync(SmsMessage message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = scenario switch
        {
            FakeSmsScenario.RetryOnce when message.AttemptNumber == 1 =>
                SmsResult.Retryable("FakeRateLimited", 429, TimeSpan.FromSeconds(1)),
            FakeSmsScenario.PermanentFailure => SmsResult.Failed("FakeInvalidRecipient", 400),
            FakeSmsScenario.Unknown => SmsResult.Unknown("FakeTimeout"),
            _ => SmsResult.Accepted($"fake-{message.NotificationId:N}")
        };
        return Task.FromResult(result);
    }
}
