using System.Buffers.Text;
using System.Text;
using DRN.Framework.Hosting.Consent;

namespace DRN.Test.Unit.Tests.Framework.Hosting;

public class ConsentCookieTests
{
    [Theory]
    [DataInlineUnit("{")]
    [DataInlineUnit("null")]
    [DataInlineUnit("""{"AnalyticsConsent":true,}""")]
    [DataInlineUnit("""{"AnalyticsConsent":false,"AnalyticsConsent":true}""")]
    [DataInlineUnit("""{"analyticsConsent":true,"marketingConsent":true}""")]
    [DataInlineUnit("""{"AnalyticsConsent":true,"Unknown":true}""")]
    [DataInlineUnit("""{"AnalyticsConsent":"false","MarketingConsent":"false"}""")]
    public void Invalid_Preferences_Should_Leave_Both_Categories_Unanswered(string json)
    {
        var consent = new ConsentCookie("Preferences", Base64Url.EncodeToString(Encoding.UTF8.GetBytes(json)));

        consent.ConsentString.Should().BeEmpty();
        consent.UserResponded.Should().BeFalse();
        consent.Values.AnalyticsConsent.Should().BeNull();
        consent.Values.MarketingConsent.Should().BeNull();
    }

    [Theory]
    [DataInlineUnit("""{"AnalyticsConsent":true}""", true, null)]
    [DataInlineUnit("""{"MarketingConsent":false}""", null, false)]
    [DataInlineUnit("""{"AnalyticsConsent":false,"MarketingConsent":true}""", false, true)]
    public void Partial_Preferences_Should_Preserve_The_Submitted_Categories(string json, bool? analytics, bool? marketing)
    {
        var consent = new ConsentCookie("Preferences", Base64Url.EncodeToString(Encoding.UTF8.GetBytes(json)));

        consent.ConsentString.Should().Be(json);
        consent.UserResponded.Should().BeTrue();
        consent.Values.AnalyticsConsent.Should().Be(analytics);
        consent.Values.MarketingConsent.Should().Be(marketing);
    }
}
