using System.Globalization;
using Fintech.Notifications.Domain;
using Xunit;

namespace Fintech.Notifications.UnitTests;

public sealed class TemplateRenderingTests
{
    [Theory]
    [InlineData("fr-FR")]
    [InlineData("ar-SA")]
    [InlineData("tr-TR")]
    public void RenderingIsCultureIndependentAndDoesNotReinterpretCustomerText(string culture)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            var credit = new CreditDetails("000123{Name}", "Alex {amount}", "+12025550101",
                1234.5m, new DateOnly(2030, 1, 15));
            var template = new NotificationTemplate(TemplateCode.Reminder, 7,
                "{Name}: {Creditnumber}, {amount}, {dueDate}. Again {amount}; {Name}");

            var snapshot = TemplateRenderer.Render(template, credit);

            Assert.Equal("Alex {amount}: 000123{Name}, 1234.50, 2030-01-15. Again 1234.50; Alex {amount}", snapshot.Body);
            Assert.Equal("+12025550101", snapshot.Recipient);
            Assert.Equal(TemplateCode.Reminder, snapshot.TemplateCode);
            Assert.Equal(7, snapshot.TemplateVersion);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Theory]
    [InlineData("Hello {Name")]
    [InlineData("Hello Name}")]
    [InlineData("Hello {Name}, {Amount}")]
    [InlineData("Hello {{Name}}")]
    [InlineData("Hello {}")]
    public void MalformedOrUnsupportedPlaceholdersAreRejectedBeforeRendering(string body)
    {
        Assert.Throws<DomainValidationException>(() => new NotificationTemplate(TemplateCode.Reminder, 1, body));
    }

    [Fact]
    public void AmountValidationDoesNotSilentlyRoundOrOverflowDatabasePrecision()
    {
        var maximum = new CreditDetails("000123", "Example", "+12025550101",
            9999999999999999.99m, new DateOnly(2030, 1, 15));
        var template = new NotificationTemplate(TemplateCode.Reminder, 1, "{amount}");

        Assert.Equal("9999999999999999.99", TemplateRenderer.Render(template, maximum).Body);
        Assert.Throws<DomainValidationException>(() => CreditWithAmount(10000000000000000m));
        Assert.Throws<DomainValidationException>(() => CreditWithAmount(0.001m));
        Assert.Throws<DomainValidationException>(() => CreditWithAmount(-0.01m));
    }

    private static CreditDetails CreditWithAmount(decimal amount) =>
        new("000123", "Example", "+12025550101", amount, new DateOnly(2030, 1, 15));
}
