using System;

namespace FakeIpDnsApp.Tests.Support;

/// <summary>
/// Часы тестов: время стоит на месте, пока тест сам его не сдвигает. Нужно, чтобы проверить
/// истечение записи хранилища маппинга без пауз и без зависимости от того, сколько реально шла проверка.
/// </summary>
public sealed class TestTimeProvider : TimeProvider
{
    private DateTimeOffset Now;

    public TestTimeProvider(DateTimeOffset start)
    {
        Now = start;
    }

    /// <summary>Старт тестов: фиксированная дата с «круглым» unix- временем.</summary>
    public static TestTimeProvider Utc()
    {
        return new TestTimeProvider(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
    }

    public override DateTimeOffset GetUtcNow()
    {
        return Now;
    }

    /// <summary>Перематывает время вперёд наN секунд.</summary>
    public void AdvanceSeconds(long seconds)
    {
        Now = Now.AddSeconds(seconds);
    }
}
