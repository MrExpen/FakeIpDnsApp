using System.Linq;
using FakeIpDnsApp.DomainSources;
using FakeIpDnsApp.Tests.Support;
using Xunit;

namespace FakeIpDnsApp.Tests.DomainSources;

/// <summary>
/// Разбор содержимого источника: формат определяется по содержимому, мусорные строки считаются и не
/// роняют обновление, потолок maxDomains обрезает список.
///
/// Источник - образец из SampleData: тот же формат, что у реальных «сырых» списков
/// (itdoginfo/allow-domains, Russia/inside-raw.lst). Сеть тестам не нужна.
/// </summary>
public class DomainListParserTests
{
    [Fact]
    public void ParseRawSample_AcceptsZonesWildcardsAndPunycode()
    {
        var parsed = DomainListParser.Parse(DomainSourceTestKit.ReadRawSample(), maxDomains: 10_000, lowerCase: true);

        Assert.False(parsed.IsJson);

        Assert.Equal(
            [
                "ua", // .ua - зона целиком
                "example.com", // *.example.com
                "sub.example.org",
                "xn--e1aybc.xn--p1ai",
                "xn--80ak6aa92e.com",
                "psi.ua",
                "localhost"
            ],
            parsed.Domains);
    }

    [Fact]
    public void ParseRawSample_CountsJunkDuplicatesAndComments()
    {
        var parsed = DomainListParser.Parse(DomainSourceTestKit.ReadRawSample(), maxDomains: 10_000, lowerCase: true);

        // IPv4-литерал, подчёркивание, дефис по краю метки, пустая метка, не-ASCII, метка длиннее 63,
        // имя длиннее 253
        Assert.Equal(8, parsed.InvalidCount);

        // example.com, EXAMPLE.COM, .example.com. и " sub.example.org " repeats
        Assert.Equal(4, parsed.DuplicateCount);

        // комментарии и пустые строки в счётчики не попадают: их в списке никто не считал мусором
        Assert.DoesNotContain(parsed.InvalidSample, x => x.StartsWith('#'));

        // пример мусора идёт в журнал, чтобы «почему список короче» не было загадкой
        Assert.NotEmpty(parsed.InvalidSample);
        Assert.Contains("192.168.0.1", parsed.InvalidSample);
    }

    [Fact]
    public void ParseText_IgnoresCommentsAndBlankLines()
    {
        var body = """
            # comment
                   
            example.com

            # another comment
            example.org
            """;

        var parsed = DomainListParser.Parse(body, maxDomains: 100, lowerCase: true);

        Assert.Equal(["example.com", "example.org"], parsed.Domains);
        Assert.Equal(0, parsed.InvalidCount);
    }

    [Fact]
    public void ParseText_TrimsLineEndsAndStripsBom()
    {
        var body = "\ufeff   example.com   \r\n\texample.org\t";

        var parsed = DomainListParser.Parse(body, maxDomains: 100, lowerCase: true);

        Assert.Equal(["example.com", "example.org"], parsed.Domains);
    }

    [Fact]
    public void ParseJson_ArrayOfObjectsWithDomainField()
    {
        var parsed = DomainListParser.Parse(DomainSourceTestKit.ReadJsonSample(), maxDomains: 100, lowerCase: true);

        Assert.True(parsed.IsJson);
        Assert.Equal(["json.example.com", "zone.example.com", "xn--80ak6aa92e.com"], parsed.Domains);

        // 10.0.0.1 - IPv4-литерал, объект без поля domain - не запись о домене
        Assert.Equal(2, parsed.InvalidCount);
        Assert.Equal(1, parsed.DuplicateCount);
    }

    [Fact]
    public void ParseJson_ArrayOfStrings()
    {
        var parsed = DomainListParser.Parse("""["example.com", "*.example.org", "ua"]""", maxDomains: 100, lowerCase: true);

        Assert.True(parsed.IsJson);
        Assert.Equal(["example.com", "example.org", "ua"], parsed.Domains);
    }

    [Fact]
    public void ParseJson_ObjectWithDomainsArray()
    {
        var body = """
            {
              "updatedAt": "2026-01-01T00:00:00Z",
              "domains": ["example.com", "example.org"]
            }
            """;

        var parsed = DomainListParser.Parse(body, maxDomains: 100, lowerCase: true);

        Assert.True(parsed.IsJson);
        Assert.Equal(["example.com", "example.org"], parsed.Domains);
    }

    [Fact]
    public void ParseJson_BrokenContentFailsWholeSource()
    {
        // неразбираемый JSON - источник в этом цикле считается неудачным: прежний список сохраняется
        Assert.Throws<DomainListParseException>(() => DomainListParser.Parse("""{"domains": [""", 100, true));
    }

    [Fact]
    public void ParseJson_DnsmasqAndMikrotikFormatsAreNotParsed()
    {
        // dnsmasq (ipset=/.example.com/vpn) и MikroTik (/ip dns static add name=...) не разбираются:
        // для них в источнике должен быть «сырой» файл
        var parsed = DomainListParser.Parse("ipset=/.example.com/vpn\n/ip dns static add name=example.org address=11.0.0.1", 100, true);

        Assert.False(parsed.IsJson);
        Assert.Empty(parsed.Domains);
        Assert.Equal(2, parsed.InvalidCount);
    }

    [Fact]
    public void Parse_TruncatesSourceAtMaxDomains()
    {
        var body = """
            a.example.com
            b.example.com
            c.example.com
            d.example.com
            """;

        var parsed = DomainListParser.Parse(body, maxDomains: 2, lowerCase: true);

        Assert.Equal(["a.example.com", "b.example.com"], parsed.Domains);
        Assert.Equal(2, parsed.TruncatedCount);
        Assert.Contains("maxDomains", parsed.Describe("https://lists.example.org/list.lst"));
    }

    [Fact]
    public void Parse_DoesNotCountTruncatedJunkAsInvalid()
    {
        // после потолка записи только считаются: мусор за потолком не должен выглядеть как ошибка разбора
        var parsed = DomainListParser.Parse("example.com\njunk line here\nalso junk", maxDomains: 1, lowerCase: true);

        Assert.Equal(["example.com"], parsed.Domains);
        Assert.Equal(0, parsed.InvalidCount);
        Assert.Equal(2, parsed.TruncatedCount);
    }

    [Fact]
    public void Parse_LowerCaseFollowsIgnoreCase()
    {
        var parsed = DomainListParser.Parse("EXAMPLE.com", maxDomains: 100, lowerCase: false);

        Assert.Equal(["EXAMPLE.com"], parsed.Domains);
    }

    [Fact]
    public void Parse_EmptyBodyGivesEmptyList()
    {
        var parsed = DomainListParser.Parse("", maxDomains: 100, lowerCase: true);

        Assert.Empty(parsed.Domains);
        Assert.Equal(0, parsed.InvalidCount);
        Assert.False(parsed.IsJson);
    }
}
