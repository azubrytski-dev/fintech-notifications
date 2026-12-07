using System.Globalization;
using Fintech.Notifications.Api.Models;
using Fintech.Notifications.Api.Services;
using Xunit;

namespace Fintech.Notifications.UnitTests;

public sealed class TemplateRenderingTests
{
    [Theory]
    [InlineData("fr-FR")]
    [InlineData("ar-SA")]
    [InlineData("tr-TR")]
    public void RenderingIsCultureIndependent(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            var customer = new Customer { CreditNumber = "CR-001", Name = "Alex", Amount = 1234.5m, DueDate = new DateOnly(2030, 1, 15) };
            Assert.Equal("Alex: CR-001, 1234.50, 2030-01-15. Again 1234.50", new TemplateRenderer().Render(
                "{Name}: {CreditNumber}, {Amount}, {DueDate}. Again {Amount}", customer));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Theory]
    [InlineData("Hello {Name")]
    [InlineData("Hello Name}")]
    [InlineData("Hello {Unsupported}")]
    [InlineData("Hello {{Name}}")]
    [InlineData("Hello {}")]
    [InlineData("{amount}")]
    [InlineData("")]
    public void MalformedOrUnsupportedPlaceholdersFail(string body) =>
        Assert.Throws<FormatException>(() => new TemplateRenderer().Render(body, new Customer()));

    [Fact]
    public void UnresolvedPlaceholdersInCustomerValuesAreRejected() =>
        Assert.Throws<FormatException>(() => new TemplateRenderer().Render("{Name}", new Customer { Name = "{Amount}" }));

    [Fact]
    public void OversizeMessageIsRejected() =>
        Assert.Throws<FormatException>(() => new TemplateRenderer().Render(new string('x', 1601), new Customer()));
}
