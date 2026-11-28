using Xunit;
using FakeIpDnsApp.DomainSources;

namespace FakeIpDnsApp.Tests.DomainSources;

/// <summary>
/// Нормализация и валидация одной записи списка источника.
///
/// Главное здесь - зона: <c>.ua</c> и <c>*.ua</c> обязаны становиться ключом <c>ua</c>, потому что поиск
/// приложения идёт по уровням домена (<c>example.com.ua → com.ua → ua</c>). Без нормализации запись
/// <c>.ua</c> не совпала бы ни с одним запросом.
/// </summary>
public class DomainNameTests
{
    [Theory]
    // зона целиком: ведущая точка и wildcard - два способа сказать одно и то же
    [InlineData(".ua", "ua")]
    [InlineData("*.ua", "ua")]
    [InlineData(".example.com", "example.com")]
    [InlineData("*.example.com", "example.com")]
    // FQDN с конечной точкой матуется так же, как без неё
    [InlineData("example.com.", "example.com")]
    [InlineData("example.com..", "example.com")]
    // punycode - обычный вид IDN в DNS, его принимать обязан любой список
    [InlineData("xn--e1aybc.xn--p1ai", "xn--e1aybc.xn--p1ai")]
    [InlineData("xn--80ak6aa92e.com", "xn--80ak6aa92e.com")]
    // метка из одних цифр допустима, когда имя в целом не IPv4-литерал
    [InlineData("1.example.com", "1.example.com")]
    [InlineData("2024.example.org", "2024.example.org")]
    // одно меточное имя - тоже имя: одиночные зоны и внутренние хосты
    [InlineData("localhost", "localhost")]
    public void Normalize_ReturnsKeyUsedForLookup(string value, string expected)
    {
        // регистр нижний: так работает ignoreCase: true
        Assert.True(DomainName.TryNormalize(value, true, out var domain));
        Assert.Equal(expected, domain);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(".")]
    [InlineData("*")]
    [InlineData("*.")]
    [InlineData("**.ua")]
    [InlineData("*example.com")]
    // IPv4-литерал: каждая метка числовая - это адрес, а не домен
    [InlineData("192.168.0.1")]
    [InlineData("123.45")]
    [InlineData("10.0.0.1")]
    // IPv6-литерал и всё, что похоже на URL
    [InlineData("2001:db8::1")]
    [InlineData("http://example.com")]
    [InlineData("example.com:443")]
    // список через запятую и пробелы внутри имени
    [InlineData("example.com,example.org")]
    [InlineData("exa mple.com")]
    // пустая метка
    [InlineData("a..b.com")]
    [InlineData(".a..b.com")]
    // дефис по краям метки
    [InlineData("-lead.example.com")]
    [InlineData("trail-.example.com")]
    [InlineData("a.-b.com")]
    // символ, которого в метке нет: подчёркивание (часто встречается в чужих списках)
    [InlineData("under_score.example.com")]
    [InlineData("a_b")]
    // не-ASCII: в DNS такие имена приходят уже punycode, raw-список с ними читают как мусор
    [InlineData("пример.рф")]
    [InlineData("exämple.com")]
    // символы, которые в метке не встречаются
    [InlineData("example.com$")]
    [InlineData("example!com")]
    public void Rejects_JunkDoesNotBreakTheList(string value)
    {
        Assert.False(DomainName.TryNormalize(value, true, out var domain));
        Assert.Equal("", domain);
    }

    [Fact]
    public void Rejects_NameLongerThanDnsLimit()
    {
        // 253 символа проходят, 254 - нет (RFC 1035, имя целиком)
        var ok = string.Concat(System.Linq.Enumerable.Repeat("a.", 125)) + "com"; // 125 * 2 + 3 = 253
        var tooLong = string.Concat(System.Linq.Enumerable.Repeat("a.", 126)) + "com"; // 255

        Assert.Equal(DomainName.MaxNameLength, ok.Length);
        Assert.True(DomainName.TryNormalize(ok, true, out _));
        Assert.True(tooLong.Length > DomainName.MaxNameLength);
        Assert.False(DomainName.TryNormalize(tooLong, true, out _));
    }

    [Fact]
    public void Rejects_LabelLongerThan63Characters()
    {
        var ok = new string('a', DomainName.MaxLabelLength) + ".example.com";
        var tooLong = new string('a', DomainName.MaxLabelLength + 1) + ".example.com";

        Assert.True(DomainName.TryNormalize(ok, true, out _));
        Assert.False(DomainName.TryNormalize(tooLong, true, out _));
    }

    [Fact]
    public void LowerCase_FollowsIgnoreCaseSetting()
    {
        Assert.True(DomainName.TryNormalize("EXAMPLE.COM", true, out var lower));
        Assert.Equal("example.com", lower);

        // ignoreCase: false - регистр сохраняется, как и в словаре приложения по ключу Ordinal
        Assert.True(DomainName.TryNormalize("EXAMPLE.COM", false, out var kept));
        Assert.Equal("EXAMPLE.COM", kept);
    }

    [Fact]
    public void Normalize_TrimsSpacesAroundEntry()
    {
        Assert.True(DomainName.TryNormalize("  *.Example.COM  ", true, out var domain));
        Assert.Equal("example.com", domain);
    }
}
