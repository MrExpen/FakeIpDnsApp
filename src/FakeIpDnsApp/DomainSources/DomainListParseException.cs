using System;

namespace FakeIpDnsApp.DomainSources;

/// <summary>Содержимое источника нельзя разобрать целиком - прежний снапшот остаётся в работе.</summary>
public sealed class DomainListParseException : FormatException
{
    public DomainListParseException(string message)
        : base(message)
    {
    }
}
