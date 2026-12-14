using System.Net.Security;

using uSync.Portal.Sites.Status;

namespace uSync.Portal.Core.Tests;

public class CertificateStatusTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private static StatusFact Describe(double days, SslPolicyErrors errors = SslPolicyErrors.None)
        => CertificateStatus.Describe(new CertificateInfo(Now.AddDays(days), "example.com", errors), Now);

    [Fact]
    public void Far_off_is_positive()
    {
        var fact = Describe(90.5);
        Assert.Equal("positive", fact.Color);
        Assert.Equal("expires 2027-03-15 (in 90 days)", fact.Value);
    }

    [Theory]
    [InlineData(29.5, "warning")]
    [InlineData(7.5, "warning")]
    [InlineData(6.5, "danger")]
    [InlineData(0.5, "danger")]
    [InlineData(-1, "danger")]
    public void Colour_by_days_left(double days, string color) => Assert.Equal(color, Describe(days).Color);

    [Fact]
    public void Expired_and_today_read_as_such()
    {
        Assert.StartsWith("expired 2026-12-13", Describe(-1).Value);
        Assert.StartsWith("expires today", Describe(0.5).Value);
        Assert.Contains("(in 1 day)", Describe(1.5).Value);
    }

    [Fact]
    public void An_untrusted_certificate_warns_even_when_far_off()
    {
        var fact = Describe(200, SslPolicyErrors.RemoteCertificateChainErrors);
        Assert.Equal("warning", fact.Color);
        Assert.EndsWith(", not trusted here", fact.Value);
        Assert.EndsWith(", doesn't match the host", Describe(200, SslPolicyErrors.RemoteCertificateNameMismatch).Value);
    }

    [Fact]
    public async Task Http_sites_are_skipped()
    {
        var status = new CertificateStatus(TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<CertificateStatus>.Instance);
        Assert.Empty(await status.GetFactsAsync(new uSync.Portal.Sites.SiteConfig { Url = "http://localhost:8091" }, default));
    }
}
