using System;
using FakeIpDnsApp.MappingFailure;
using FakeIpDnsApp.Tests.Support;
using Xunit;

namespace FakeIpDnsApp.Tests.MappingFailure;

/// <summary>
/// Защита от спама в журнале неудачного маппинга.
///
/// Режим <c>passthrough</c> отдаёт клиенту реальный адрес и обязан быть виден оператору, отказ тоже обязан
/// быть виден. При этом неудача — событие на каждом запросе, поэтому журнал ограничивается: сначала
/// пишется первая неудача группы, дальше неудачи той же группы только считаются.
/// </summary>
public class MappingFailureReporterTests
{
    private const string Group = "198.18.0.0-198.18.1.255";

    [Fact]
    public void FirstFailureOfAGroupIsLoggedAtOnce()
    {
        var logger = new FakeLogger();
        var reporter = new MappingFailureReporter(logger, TestTimeProvider.Utc());

        reporter.Report(Group, "example.com", MappingFailurePolicy.KillSwitch, MappingFailureReason.IpMapFailed, "nft is unavailable");

        Assert.Single(logger.Messages);
        Assert.Contains("example.com", logger.Messages[0]);
        Assert.Contains(Group, logger.Messages[0]);
        Assert.Contains("mapping backend failed", logger.Messages[0]);
        Assert.Contains("nft is unavailable", logger.Messages[0]);
        Assert.Contains("SERVFAIL", logger.Messages[0]);
    }

    [Fact]
    public void PassthroughFailureSaysTheClientGotTheRealAddress()
    {
        var logger = new FakeLogger();
        var reporter = new MappingFailureReporter(logger, TestTimeProvider.Utc());

        reporter.Report(Group, "example.com", MappingFailurePolicy.Passthrough, MappingFailureReason.IpMapFailed, null);

        Assert.Single(logger.Messages);
        Assert.Contains("passthrough", logger.Messages[0]);
        Assert.Contains("the client got the real address", logger.Messages[0]);
    }

    [Fact]
    public void FailuresOfTheSameGroupAndReasonAreCountedInsteadOfLogged()
    {
        var logger = new FakeLogger();
        var time = TestTimeProvider.Utc();
        var reporter = new MappingFailureReporter(logger, time);

        for (var i = 0; i < MappingFailureReporter.MaxSuppressedBetweenLogs; i++)
        {
            reporter.Report(Group, "example.com", MappingFailurePolicy.KillSwitch, MappingFailureReason.IpMapFailed, "nft is unavailable");
        }

        Assert.Single(logger.Messages);
        Assert.Equal(MappingFailureReporter.MaxSuppressedBetweenLogs, reporter.ReportedFailures);
    }

    [Fact]
    public void SuppressedFailuresAreReportedWhenTheyAddUp()
    {
        var logger = new FakeLogger();
        var reporter = new MappingFailureReporter(logger, TestTimeProvider.Utc());

        for (var i = 0; i < MappingFailureReporter.MaxSuppressedBetweenLogs + 1; i++)
        {
            reporter.Report(Group, "example.com", MappingFailurePolicy.KillSwitch, MappingFailureReason.IpMapFailed, "nft is unavailable");
        }

        Assert.Equal(2, logger.Messages.Count);
        Assert.Contains(
            $"{MappingFailureReporter.MaxSuppressedBetweenLogs} similar failures of this group suppressed",
            logger.Messages[1]);
    }

    [Fact]
    public void SameGroupReportsAgainAfterTheLogInterval()
    {
        var logger = new FakeLogger();
        var time = TestTimeProvider.Utc();
        var reporter = new MappingFailureReporter(logger, time);

        reporter.Report(Group, "example.com", MappingFailurePolicy.KillSwitch, MappingFailureReason.IpMapFailed, "nft is unavailable");
        reporter.Report(Group, "example.com", MappingFailurePolicy.KillSwitch, MappingFailureReason.IpMapFailed, "nft is unavailable");

        Assert.Single(logger.Messages);

        time.AdvanceSeconds(MappingFailureReporter.LogIntervalSeconds);

        reporter.Report(Group, "example.com", MappingFailurePolicy.KillSwitch, MappingFailureReason.IpMapFailed, "nft is unavailable");

        Assert.Equal(2, logger.Messages.Count);
    }

    [Fact]
    public void EveryGroupAndEveryReasonHasItsOwnThrottle()
    {
        var logger = new FakeLogger();
        var reporter = new MappingFailureReporter(logger, TestTimeProvider.Utc());

        // та же группа, но другая причина, и другая группа: обе сообщают сразу, иначе оператор увидел бы
        // только первую причину отказа
        reporter.Report(Group, "example.com", MappingFailurePolicy.KillSwitch, MappingFailureReason.IpMapFailed, "nft is unavailable");
        reporter.Report(Group, "example.com", MappingFailurePolicy.KillSwitch, MappingFailureReason.MappingStoreFull, "store of 1024 entries");
        reporter.Report("fc00::-fc00::ff", "example.com", MappingFailurePolicy.KillSwitch, MappingFailureReason.IpMapFailed, "nft is unavailable");

        Assert.Equal(3, logger.Messages.Count);
    }
}
