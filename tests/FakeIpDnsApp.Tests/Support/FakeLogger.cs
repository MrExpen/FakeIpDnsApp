using System.Collections.Generic;
using FakeIpDnsApp.Services;

namespace FakeIpDnsApp.Tests.Support;

/// <summary>
/// Фейковый <see cref="ILogger"/>: собирает строки, которые приложение написало в лог DNS-сервера.
/// </summary>
public sealed class FakeLogger : ILogger
{
    private readonly List<string> MessageList = [];

    public IReadOnlyList<string> Messages => MessageList;

    public void WriteLog(string message)
    {
        MessageList.Add(message);
    }
}
