using System.Linq;
using FakeIpDnsApp.MappingFailure;
using FakeIpDnsApp.Tests.Support;
using TechnitiumLibrary.Net.Dns;
using TechnitiumLibrary.Net.Dns.ResourceRecords;
using Xunit;

namespace FakeIpDnsApp.Tests.MappingFailure;

/// <summary>
/// Ответ <c>SERVFAIL</c>, которым приложение отказывает вместо подмены.
///
/// Он собирается тем же конструктором <see cref="DnsDatagram"/>, которым DNS Server собирает свои отказы
/// (DnsServer.ProcessQueryAsync, PrepareRecursiveResolveResponse), а не исключением из пост-процессора:
/// сервер перехватывает исключение и отправляет клиенту прежний ответ, то есть реальный адрес.
/// </summary>
public class ServerFailureResponseTests
{
    [Fact]
    public void CreateKeepsIdOpcodeQuestionAndFlagsOfTheRequest()
    {
        var request = DnsMessages.Request("example.com", DnsResourceRecordType.A, id: 42);
        var response = DnsMessages.Response(request, DnsResponseCode.NoError, [DnsMessages.A("example.com", "93.184.216.34")]);

        var failure = ServerFailureResponse.Create(response);

        Assert.Equal(42, failure.Identifier);
        Assert.True(failure.IsResponse);
        Assert.Equal(DnsOpcode.StandardQuery, failure.OPCODE);
        Assert.Equal(request.RecursionDesired, failure.RecursionDesired);
        Assert.Equal(response.RecursionAvailable, failure.RecursionAvailable);
        Assert.Equal(response.Question, failure.Question);
        Assert.Equal("example.com", Assert.Single(failure.Question).Name);
    }

    [Fact]
    public void CreateSetsServerFailureAndDropsTheAnswer()
    {
        var request = DnsMessages.Request("example.com", DnsResourceRecordType.A);
        var response = DnsMessages.Response(
            request,
            DnsResponseCode.NoError,
            [
                DnsMessages.A("example.com", "93.184.216.34"),
                DnsMessages.Cname("example.com", "cdn.example.com")
            ]);

        var failure = ServerFailureResponse.Create(response);

        Assert.Equal(DnsResponseCode.ServerFailure, failure.RCODE);
        Assert.Empty(failure.Answer);
        Assert.Empty(failure.Authority);
        Assert.Empty(failure.Additional);
    }

    [Fact]
    public void CreateKeepsEdnsOfTheOriginalResponse()
    {
        var request = DnsMessages.Request("example.com", DnsResourceRecordType.A);

        // ответ с OPT: udpPayloadSize >= 512 заставляет DnsDatagram добавить OPT-запись
        var response = new DnsDatagram(
            request.Identifier, true, request.OPCODE,
            false, false, request.RecursionDesired, true, false, false,
            DnsResponseCode.NoError,
            request.Question,
            [DnsMessages.A("example.com", "93.184.216.34")],
            [],
            [],
            udpPayloadSize: 1232);

        Assert.NotNull(response.EDNS);

        var failure = ServerFailureResponse.Create(response);

        Assert.NotNull(failure.EDNS);
        Assert.Equal(1232, failure.EDNS.UdpPayloadSize);
        Assert.Contains(failure.Additional, x => x.Type == DnsResourceRecordType.OPT);
    }

    [Fact]
    public void CreateWithoutEdnsOnTheOriginalResponseAddsNoOpt()
    {
        var request = DnsMessages.Request("example.com", DnsResourceRecordType.A);
        var response = DnsMessages.Response(request, DnsResponseCode.NoError, [DnsMessages.A("example.com", "93.184.216.34")]);

        var failure = ServerFailureResponse.Create(response);

        Assert.Null(failure.EDNS);
        Assert.DoesNotContain(failure.Additional, x => x.Type == DnsResourceRecordType.OPT);
    }

    [Fact]
    public void CreatedFailureCarriesNoAddressOfTheOriginalAnswer()
    {
        var request = DnsMessages.Request("example.com", DnsResourceRecordType.A);
        var response = DnsMessages.Response(request, DnsResponseCode.NoError, [DnsMessages.A("example.com", "93.184.216.34")]);

        var failure = ServerFailureResponse.Create(response);

        Assert.Empty(DnsMessages.AddressValues(failure));
    }
}
