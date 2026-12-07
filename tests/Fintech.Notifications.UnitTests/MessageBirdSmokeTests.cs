using System.Globalization;
using Fintech.Notifications.Application.Dispatching;
using Fintech.Notifications.Infrastructure;
using Fintech.Notifications.Infrastructure.Sms;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace Fintech.Notifications.UnitTests;

public sealed class MessageBirdSmokeTests(ITestOutputHelper output)
{
    [MessageBirdSmokeFact]
    [Trait("Category", "MessageBirdSmoke")]
    public async Task FreeTestKeyVerifiesApiAcceptanceOnly()
    {
        var key = Environment.GetEnvironmentVariable("MESSAGEBIRD_API_KEY");
        if (string.IsNullOrWhiteSpace(key) || !key.StartsWith("test_", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Smoke test refused: MESSAGEBIRD_API_KEY must start with test_. No request was made.");
        }

        var options = new MessageBirdOptions
        {
            ApiKey = key,
            Originator = Environment.GetEnvironmentVariable("MESSAGEBIRD_ORIGINATOR") ?? ""
        };
        options.Validate();
        var recipient = Environment.GetEnvironmentVariable("MESSAGEBIRD_TEST_RECIPIENT");
        MessageBirdRecipient.Parse(recipient);

        await using var services = new ServiceCollection()
            .AddMessageBird(options, TimeSpan.FromSeconds(10)).BuildServiceProvider();
        var gateway = services.GetRequiredService<ISmsGateway>();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var result = await gateway.SendAsync(new SmsMessage(Guid.NewGuid(), 1, recipient!,
            "MessageBird Connectivity Platform test-key smoke check."), cancellation.Token);

        var httpStatus = result.HttpStatus?.ToString(CultureInfo.InvariantCulture) ?? "not received";
        output.WriteLine($"Provider mode: {gateway.ProviderMode}; HTTP: {httpStatus}; API outcome: {result.Outcome}; normalized error: {result.ErrorCode ?? "none"}");
        Assert.True(result.Outcome == SmsOutcome.Accepted,
            $"Test API did not confirm acceptance. HTTP: {httpStatus}; normalized error: {result.ErrorCode}. No handset delivery is asserted.");
        Assert.False(string.IsNullOrWhiteSpace(result.MessageId));
        output.WriteLine($"Provider message ID: {result.MessageId}. API acceptance only; no handset delivery is asserted in test mode.");
    }
}

public sealed class MessageBirdSmokeFactAttribute : FactAttribute
{
    public MessageBirdSmokeFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("RUN_MESSAGEBIRD_SMOKE") != "1")
        {
            Skip = "Opt-in only: set RUN_MESSAGEBIRD_SMOKE=1 and filter Category=MessageBirdSmoke. Requires a private test_ key.";
        }
    }
}
