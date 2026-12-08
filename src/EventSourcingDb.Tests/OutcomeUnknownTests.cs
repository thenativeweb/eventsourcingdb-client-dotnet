using System;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace EventSourcingDb.Tests;

// A write is certainly not stored only if the connection could not be established at all, or if
// the server explicitly refused it. Every other failure of writing events or registering an event
// schema leaves open whether it was stored, and fails with an OutcomeUnknownException.
public sealed class OutcomeUnknownTests
{
    private static readonly TimeSpan _guardTimeout = TimeSpan.FromSeconds(10);

    private static readonly string[] _apiVersions = ["v1", "v2"];

    // The beginning of a refusal with the status 400, whose Content-Length announces more of its
    // text than follows.
    private const string BeginningOfARefusal =
        "HTTP/1.1 400 Bad Request\r\n" +
        "Server: EventSourcingDB/0.0.0\r\n" +
        "Content-Type: text/plain; charset=utf-8\r\n" +
        "Content-Length: 100\r\n" +
        "\r\n" +
        "refus";

    public static TheoryData<string, string> Writes => Cross(_apiVersions, TestRequests.Writes);

    public static TheoryData<string, string> WritesOfTheV2Api => Cross(["v2"], TestRequests.Writes);

    // The v1 API answers a registration without a body, so only these writes read their answer.
    public static TheoryData<string, string> WritesThatReadTheirAnswer => new()
    {
        { "v1", "write-events" },
        { "v2", "write-events" },
        { "v2", "register-event-schema" },
    };

    public static TheoryData<string, string, HttpStatusCode> RefusingStatuses => new()
    {
        // The v2 API refuses a write that it does not store with these statuses.
        { "v2", "write-events", HttpStatusCode.BadRequest },
        { "v2", "write-events", HttpStatusCode.Unauthorized },
        { "v2", "write-events", HttpStatusCode.RequestTimeout },
        { "v2", "write-events", HttpStatusCode.RequestEntityTooLarge },
        { "v2", "write-events", HttpStatusCode.TooManyRequests },
        { "v2", "write-events", HttpStatusCode.ServiceUnavailable },
        { "v2", "register-event-schema", HttpStatusCode.BadRequest },
        { "v2", "register-event-schema", HttpStatusCode.Unauthorized },
        { "v2", "register-event-schema", HttpStatusCode.RequestTimeout },
        { "v2", "register-event-schema", HttpStatusCode.RequestEntityTooLarge },
        { "v2", "register-event-schema", HttpStatusCode.TooManyRequests },
        { "v2", "register-event-schema", HttpStatusCode.ServiceUnavailable },
        // The v1 API refuses a write that it does not store with any status of 4xx, 503, or 507.
        { "v1", "write-events", HttpStatusCode.BadRequest },
        { "v1", "write-events", HttpStatusCode.Unauthorized },
        { "v1", "write-events", HttpStatusCode.NotFound },
        { "v1", "write-events", HttpStatusCode.Conflict },
        { "v1", "write-events", HttpStatusCode.RequestEntityTooLarge },
        { "v1", "write-events", HttpStatusCode.TooManyRequests },
        { "v1", "write-events", HttpStatusCode.ServiceUnavailable },
        { "v1", "write-events", HttpStatusCode.InsufficientStorage },
        { "v1", "register-event-schema", HttpStatusCode.BadRequest },
        { "v1", "register-event-schema", HttpStatusCode.Unauthorized },
        { "v1", "register-event-schema", HttpStatusCode.Conflict },
        { "v1", "register-event-schema", HttpStatusCode.ServiceUnavailable },
        { "v1", "register-event-schema", HttpStatusCode.InsufficientStorage },
    };

    public static TheoryData<string, string, HttpStatusCode> StatusesOfUnknownOutcome => new()
    {
        { "v2", "write-events", HttpStatusCode.InternalServerError },
        { "v2", "write-events", HttpStatusCode.BadGateway },
        { "v2", "write-events", HttpStatusCode.GatewayTimeout },
        { "v2", "write-events", HttpStatusCode.NotFound },
        { "v2", "write-events", HttpStatusCode.Conflict },
        { "v2", "write-events", HttpStatusCode.InsufficientStorage },
        { "v2", "register-event-schema", HttpStatusCode.InternalServerError },
        { "v2", "register-event-schema", HttpStatusCode.BadGateway },
        { "v2", "register-event-schema", HttpStatusCode.GatewayTimeout },
        { "v1", "write-events", HttpStatusCode.InternalServerError },
        { "v1", "write-events", HttpStatusCode.BadGateway },
        { "v1", "write-events", HttpStatusCode.GatewayTimeout },
        { "v1", "register-event-schema", HttpStatusCode.InternalServerError },
        { "v1", "register-event-schema", HttpStatusCode.BadGateway },
        { "v1", "register-event-schema", HttpStatusCode.GatewayTimeout },
    };

    public static TheoryData<string, string, string> RefusingDomainErrors => Cross(
        ["v2"],
        TestRequests.Writes,
        [
            ErrorCodes.PreconditionViolated,
            ErrorCodes.EventSchemaViolated,
            ErrorCodes.EventSchemaAlreadyRegistered,
            ErrorCodes.LicenseInvalid,
            ErrorCodes.StoreReadOnly,
            ErrorCodes.DiskFull,
            ErrorCodes.StoreFailed,
            ErrorCodes.IndexesRebuilding,
            ErrorCodes.ServerShuttingDown,
            ErrorCodes.SubjectMalformed,
        ]
    );

    public static TheoryData<string, string, HttpRequestError> ErrorsOfTheHttpClient => Cross(
        _apiVersions,
        TestRequests.Writes,
        [
            HttpRequestError.NameResolutionError,
            HttpRequestError.ConnectionError,
            HttpRequestError.SecureConnectionError,
            HttpRequestError.ProxyTunnelError,
            HttpRequestError.ResponseEnded,
            HttpRequestError.InvalidResponse,
            HttpRequestError.HttpProtocolError,
            HttpRequestError.Unknown,
        ]
    );

    [Theory]
    [MemberData(nameof(RefusingDomainErrors))]
    public async Task ReportsAWriteThatTheV2ApiRefusesWithinItsAnswerAsNotStored(string apiVersion, string request, string code)
    {
        var server = FakeServer.ForApi(apiVersion, _ => FakeServer.Ndjson(DomainError(code), TestRequests.End));

        var exception = await RunAsync(server, request);

        var dbApiException = Assert.IsType<DbApiException>(exception);
        Assert.Equal(code, dbApiException.Code);
        Assert.Equal(HttpStatusCode.OK, dbApiException.Status);
    }

    [Theory]
    [MemberData(nameof(WritesOfTheV2Api))]
    public async Task ReportsAWriteThatTheV2ApiRefusesAfterHeartbeatsAsNotStored(string apiVersion, string request)
    {
        var server = FakeServer.ForApi(apiVersion, _ => FakeServer.Ndjson(
            TestRequests.Heartbeat(apiVersion),
            TestRequests.Heartbeat(apiVersion),
            DomainError(ErrorCodes.PreconditionViolated),
            TestRequests.End
        ));

        var exception = await RunAsync(server, request);

        Assert.Equal(ErrorCodes.PreconditionViolated, Assert.IsType<DbApiException>(exception).Code);
    }

    [Theory]
    [MemberData(nameof(RefusingStatuses))]
    public async Task ReportsAWriteThatTheServerRefusesWithAStatusAsNotStored(string apiVersion, string request, HttpStatusCode status)
    {
        var server = FakeServer.ForApi(apiVersion, _ => FakeServer.Text(status, "refused\n"));

        var exception = await RunAsync(server, request);

        Assert.Equal(status, Assert.IsType<DbApiException>(exception).Status);
    }

    [Theory]
    [MemberData(nameof(StatusesOfUnknownOutcome))]
    public async Task ReportsAWriteThatFailsWithAnyOtherStatusAsOfUnknownOutcome(string apiVersion, string request, HttpStatusCode status)
    {
        var server = FakeServer.ForApi(apiVersion, _ => FakeServer.Text(status, "failed\n"));

        var exception = await RunAsync(server, request);

        var outcomeUnknownException = Assert.IsType<OutcomeUnknownException>(exception);
        Assert.Equal(status, Assert.IsType<DbApiException>(outcomeUnknownException.InnerException).Status);
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task ReportsAWriteWhoseAnswerIsNotFromEventSourcingDbAsOfUnknownOutcome(string apiVersion, string request)
    {
        var server = FakeServer.ForApi(apiVersion, _ => FakeServer.Respond(HttpStatusCode.BadRequest, "bad request", "text/plain", isFromEventSourcingDb: false));

        var exception = await RunAsync(server, request);

        var outcomeUnknownException = Assert.IsType<OutcomeUnknownException>(exception);
        Assert.IsType<InvalidOperationException>(outcomeUnknownException.InnerException);
    }

    [Theory]
    [MemberData(nameof(WritesThatReadTheirAnswer))]
    public async Task ReportsAWriteWhoseAnswerCannotBeReadAsOfUnknownOutcome(string apiVersion, string request)
    {
        var server = FakeServer.ForApi(apiVersion, _ => FakeServer.Json(HttpStatusCode.OK, "<html>"));

        var exception = await RunAsync(server, request);

        Assert.IsType<OutcomeUnknownException>(exception);
    }

    [Theory]
    [MemberData(nameof(WritesOfTheV2Api))]
    public async Task ReportsAWriteWhoseStreamEndsWithoutItsEndItemAsOfUnknownOutcome(string apiVersion, string request)
    {
        var server = FakeServer.ForApi(apiVersion, _ => FakeServer.Ndjson(
            TestRequests.Heartbeat(apiVersion),
            TestRequests.Event(apiVersion, "0")
        ));

        var exception = await RunAsync(server, request);

        var outcomeUnknownException = Assert.IsType<OutcomeUnknownException>(exception);
        var inner = Assert.IsType<HttpIOException>(outcomeUnknownException.InnerException);
        Assert.Equal(HttpRequestError.ResponseEnded, inner.HttpRequestError);
    }

    [Theory]
    [MemberData(nameof(ErrorsOfTheHttpClient))]
    public async Task ReportsAWriteThatFailsBeforeItsRequestIsSentAsNotStored(string apiVersion, string request, HttpRequestError error)
    {
        // The handler fails without sending anything of the request, as when the connection
        // cannot be established.
        var failure = new HttpRequestException(error, "failed before sending");
        var client = UnsentRequestHandler.CreateClient(apiVersion, () => failure);

        var exception = await RunAsync(client, request);

        Assert.Same(failure, exception);
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task ReportsAWriteThatAHandlerRefusesBeforeSendingItAsNotStored(string apiVersion, string request)
    {
        // Such as a circuit breaker that is open.
        var failure = new InvalidOperationException("The circuit is open.");
        var client = UnsentRequestHandler.CreateClient(apiVersion, () => failure);

        var exception = await RunAsync(client, request);

        Assert.Same(failure, exception);
    }

    [Theory]
    [MemberData(nameof(ErrorsOfTheHttpClient))]
    public async Task ReportsAWriteThatFailsAfterItsRequestWasSentAsOfUnknownOutcome(string apiVersion, string request, HttpRequestError error)
    {
        // The fake server takes the whole request before it fails. Even an error of connecting
        // leaves the outcome open then, as when the HttpClient sent the request on a connection
        // that broke, and failed to connect when it tried again.
        var server = FakeServer.ForApi(apiVersion, _ => throw new HttpRequestException(error, "failed after sending"));

        var exception = await RunAsync(server, request);

        var outcomeUnknownException = Assert.IsType<OutcomeUnknownException>(exception);
        Assert.Equal(error, Assert.IsType<HttpRequestException>(outcomeUnknownException.InnerException).HttpRequestError);
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task ReportsAWriteThatIsCancelledBeforeItIsSentAsNotStored(string apiVersion, string request)
    {
        var server = FakeServer.ForApi(apiVersion, sentRequest => sentRequest.Path switch
        {
            "/api/v1/ping" => FakeServer.Json(HttpStatusCode.OK, """{"type":"io.eventsourcingdb.api.ping-received"}"""),
            FakeServer.ProbePath => FakeServer.Json(HttpStatusCode.OK, """{"type":"event","data":{"type":"io.eventsourcingdb.api.ping-received"}}"""),
            _ => throw new InvalidOperationException("No write expected."),
        });
        var client = server.CreateClient();

        // The ping lets the client find out the API first, so that the write is the next request.
        await client.PingAsync(TestContext.Current.CancellationToken);
        var requestCount = server.Requests.Count;

        using var source = new CancellationTokenSource();
        await source.CancelAsync();

        var exception = await Record.ExceptionAsync(() => TestRequests.RunAsync(client, request, source.Token));

        Assert.Equal(source.Token, Assert.IsAssignableFrom<OperationCanceledException>(exception).CancellationToken);
        Assert.Equal(requestCount, server.Requests.Count);
    }

    [Theory]
    [InlineData("v1")]
    [InlineData("v2")]
    public async Task ReportsARegistrationWhoseBodyCannotBeBuiltAsNotStored(string apiVersion)
    {
        var server = FakeServer.ForApi(apiVersion, _ => throw new InvalidOperationException("No request expected."));
        var client = server.CreateClient();

        // A JsonElement that is not set cannot be serialized, so nothing can be sent.
        var exception = await Record.ExceptionAsync(() => client.RegisterEventSchemaAsync("io.eventsourcingdb.test", default, TestContext.Current.CancellationToken));

        Assert.IsType<InvalidOperationException>(exception);
        Assert.All(server.Requests, request => Assert.True(FakeServer.IsProbe(request)));
    }

    // The following cases run over real connections, to a server that answers the probe of the
    // client in the process and every other request over the network.

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task ReportsAWriteThatStallsAsOfUnknownOutcome(string apiVersion, string request)
    {
        await using var server = new StallingTestServer((_, _) => Task.CompletedTask);
        var client = ProbeAnsweringHandler.CreateClient(apiVersion, server.BaseUrl, TimeSpan.FromMilliseconds(200));

        var exception = await RunAsync(client, request);

        var outcomeUnknownException = Assert.IsType<OutcomeUnknownException>(exception);
        Assert.IsType<ConnectionStalledException>(outcomeUnknownException.InnerException);
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task ReportsAWriteWhoseConnectionBreaksAfterSendingAsOfUnknownOutcome(string apiVersion, string request)
    {
        await using var server = new StallingTestServer((_, _) => Task.CompletedTask, closeAfterResponding: true);
        var client = ProbeAnsweringHandler.CreateClient(apiVersion, server.BaseUrl, TimeSpan.FromSeconds(5));

        var exception = await RunAsync(client, request);

        Assert.IsType<OutcomeUnknownException>(exception);
        Assert.True(server.RequestReceived.IsCompletedSuccessfully);
    }

    [Theory]
    [MemberData(nameof(WritesOfTheV2Api))]
    public async Task ReportsAWriteWhoseConnectionBreaksWithinTheStreamAsOfUnknownOutcome(string apiVersion, string request)
    {
        await using var server = new StallingTestServer(async (write, _) =>
        {
            await write(
                "HTTP/1.1 200 OK\r\n" +
                "Server: EventSourcingDB/0.0.0\r\n" +
                "Content-Type: application/x-ndjson\r\n" +
                "Transfer-Encoding: chunked\r\n" +
                "\r\n" +
                NdjsonTestServer.Chunk(TestRequests.Heartbeat(apiVersion) + "\n")
            );
        }, closeAfterResponding: true);
        var client = ProbeAnsweringHandler.CreateClient(apiVersion, server.BaseUrl, TimeSpan.FromSeconds(5));

        var exception = await RunAsync(client, request);

        Assert.IsType<OutcomeUnknownException>(exception);
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task ReportsAWriteThatTheServerRefusesWithAStatusAsNotStoredEvenIfItsTextBreaksOff(string apiVersion, string request)
    {
        // The status alone tells that the server refused the write, so the text that describes
        // the refusal does not have to arrive.
        await using var server = new StallingTestServer((write, _) => write(BeginningOfARefusal), closeAfterResponding: true);
        var client = ProbeAnsweringHandler.CreateClient(apiVersion, server.BaseUrl, TimeSpan.FromSeconds(5));

        var exception = await RunAsync(client, request);

        var readFailure = AssertRefusalWithoutText(exception);
        Assert.Equal(HttpRequestError.ResponseEnded, Assert.IsType<HttpRequestException>(readFailure).HttpRequestError);
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task ReportsAWriteThatTheServerRefusesWithAStatusAsNotStoredEvenIfItsTextStalls(string apiVersion, string request)
    {
        await using var server = new StallingTestServer((write, _) => write(BeginningOfARefusal));
        var client = ProbeAnsweringHandler.CreateClient(apiVersion, server.BaseUrl, TimeSpan.FromMilliseconds(200));

        var exception = await RunAsync(client, request);

        Assert.IsType<ConnectionStalledException>(AssertRefusalWithoutText(exception));
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task ReportsAWriteThatTheCallerCancelsWhileTheTextOfARefusalIsReadAsOfUnknownOutcome(string apiVersion, string request)
    {
        // The text never arrives completely, so the cancellation meets the client while it reads
        // the text, or just before.
        await using var server = new StallingTestServer((write, _) => write(BeginningOfARefusal));
        var headersArrivedHandler = new HeadersArrivedHandler(new SocketsHttpHandler());
        using var httpClient = new HttpClient(new ProbeAnsweringHandler(apiVersion, headersArrivedHandler))
        {
            BaseAddress = server.BaseUrl,
            Timeout = Timeout.InfiniteTimeSpan,
        };
        var client = new Client(httpClient, new ClientOptions { StallTimeout = TimeSpan.FromSeconds(5) }, null, null);
        using var source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var running = TestRequests.RunAsync(client, request, source.Token);
        await headersArrivedHandler.HeadersArrived.WaitAsync(_guardTimeout, TestContext.Current.CancellationToken);
        await source.CancelAsync();

        var exception = await Record.ExceptionAsync(() => running);

        var outcomeUnknownException = Assert.IsType<OutcomeUnknownException>(exception);
        var canceledException = Assert.IsAssignableFrom<OperationCanceledException>(outcomeUnknownException.InnerException);
        Assert.Equal(source.Token, canceledException.CancellationToken);
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task ReportsAWriteThatTheCallerCancelsAfterSendingAsOfUnknownOutcome(string apiVersion, string request)
    {
        await using var server = new StallingTestServer((_, _) => Task.CompletedTask);
        var client = ProbeAnsweringHandler.CreateClient(apiVersion, server.BaseUrl, TimeSpan.FromSeconds(5));
        using var source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var running = TestRequests.RunAsync(client, request, source.Token);
        await server.RequestReceived.WaitAsync(_guardTimeout, TestContext.Current.CancellationToken);
        await source.CancelAsync();

        var exception = await Record.ExceptionAsync(() => running);

        var outcomeUnknownException = Assert.IsType<OutcomeUnknownException>(exception);
        var canceledException = Assert.IsAssignableFrom<OperationCanceledException>(outcomeUnknownException.InnerException);
        Assert.Equal(source.Token, canceledException.CancellationToken);
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task ReportsAWriteThatStallsWhileConnectingAsNotStored(string apiVersion, string request)
    {
        // The host no longer answers, as when its packets are dropped.
        using var connectingHandler = new SocketsHttpHandler
        {
            ConnectCallback = async (_, token) =>
            {
                await Task.Delay(Timeout.Infinite, token);
                throw new InvalidOperationException("Never connects.");
            },
        };
        using var httpClient = new HttpClient(new ProbeAnsweringHandler(apiVersion, connectingHandler))
        {
            BaseAddress = new Uri("http://127.0.0.1:1"),
            Timeout = Timeout.InfiniteTimeSpan,
        };
        var client = new Client(httpClient, new ClientOptions { StallTimeout = TimeSpan.FromMilliseconds(300) }, null, null);

        var exception = await RunAsync(client, request);

        Assert.IsType<ConnectionStalledException>(exception);
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task ReportsAWriteThatTheCallerCancelsWhileConnectingAsNotStored(string apiVersion, string request)
    {
        var connecting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var connectingHandler = new SocketsHttpHandler
        {
            ConnectCallback = async (_, token) =>
            {
                connecting.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
                throw new InvalidOperationException("Never connects.");
            },
        };
        using var httpClient = new HttpClient(new ProbeAnsweringHandler(apiVersion, connectingHandler))
        {
            BaseAddress = new Uri("http://127.0.0.1:1"),
            Timeout = Timeout.InfiniteTimeSpan,
        };
        var client = new Client(httpClient, new ClientOptions { StallTimeout = TimeSpan.FromSeconds(5) }, null, null);
        using var source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var running = TestRequests.RunAsync(client, request, source.Token);
        await connecting.Task.WaitAsync(_guardTimeout, TestContext.Current.CancellationToken);
        await source.CancelAsync();

        var exception = await Record.ExceptionAsync(() => running);

        Assert.Equal(source.Token, Assert.IsAssignableFrom<OperationCanceledException>(exception).CancellationToken);
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task ReportsAWriteWhoseConnectionIsRefusedAsNotStored(string apiVersion, string request)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var client = ProbeAnsweringHandler.CreateClient(apiVersion, new Uri($"http://127.0.0.1:{port}"), TimeSpan.FromSeconds(5));

        var exception = await RunAsync(client, request);

        Assert.Equal(HttpRequestError.ConnectionError, Assert.IsType<HttpRequestException>(exception).HttpRequestError);
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task ReportsAWriteWhoseHostCannotBeResolvedAsNotStored(string apiVersion, string request)
    {
        // The top-level domain .invalid never resolves, see RFC 2606.
        var client = ProbeAnsweringHandler.CreateClient(apiVersion, new Uri("http://eventsourcingdb.invalid"), TimeSpan.FromSeconds(5));

        var exception = await RunAsync(client, request);

        Assert.Equal(HttpRequestError.NameResolutionError, Assert.IsType<HttpRequestException>(exception).HttpRequestError);
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task ReportsAWriteWhoseTlsConnectionCannotBeEstablishedAsNotStored(string apiVersion, string request)
    {
        // The server answers the TLS handshake with plain HTTP, so the handshake fails before the
        // request is sent.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var serving = Task.Run(async () =>
        {
            using var tcpClient = await listener.AcceptTcpClientAsync(TestContext.Current.CancellationToken);
            await using var stream = tcpClient.GetStream();
            await stream.WriteAsync("HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\n\r\n"u8.ToArray(), TestContext.Current.CancellationToken);
            tcpClient.Client.Shutdown(SocketShutdown.Both);
        }, TestContext.Current.CancellationToken);

        var client = ProbeAnsweringHandler.CreateClient(apiVersion, new Uri($"https://127.0.0.1:{port}"), TimeSpan.FromSeconds(5));

        var exception = await RunAsync(client, request);
        await serving;

        Assert.Equal(HttpRequestError.SecureConnectionError, Assert.IsType<HttpRequestException>(exception).HttpRequestError);
    }

    private static string DomainError(string code)
    {
        return TestRequests.Item("v2", "error", """{"code":"CODE","description":"refused","details":{}}""".Replace("CODE", code, StringComparison.Ordinal));
    }

    // A refusal whose text cannot be read keeps its status, is described by the status alone, and
    // holds what kept its text from being read, which this returns.
    private static Exception? AssertRefusalWithoutText(Exception? exception)
    {
        var dbApiException = Assert.IsType<DbApiException>(exception);
        Assert.Equal(HttpStatusCode.BadRequest, dbApiException.Status);
        Assert.Equal(string.Empty, dbApiException.Description);
        Assert.Equal("EventSourcingDB answered with the status 400.", dbApiException.Message);

        return dbApiException.InnerException;
    }

    private static Task<Exception?> RunAsync(FakeServer server, string request)
    {
        return RunAsync(server.CreateClient(), request);
    }

    private static async Task<Exception?> RunAsync(IClient client, string request)
    {
        using var guard = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        guard.CancelAfter(_guardTimeout);

        return await Record.ExceptionAsync(() => TestRequests.RunAsync(client, request, guard.Token));
    }

    private static TheoryData<string, string> Cross(string[] apiVersions, string[] requests)
    {
        var data = new TheoryData<string, string>();

        foreach (var apiVersion in apiVersions)
        {
            foreach (var request in requests)
            {
                data.Add(apiVersion, request);
            }
        }

        return data;
    }

    private static TheoryData<string, string, T> Cross<T>(string[] apiVersions, string[] requests, T[] values)
    {
        var data = new TheoryData<string, string, T>();

        foreach (var apiVersion in apiVersions)
        {
            foreach (var request in requests)
            {
                foreach (var value in values)
                {
                    data.Add(apiVersion, request, value);
                }
            }
        }

        return data;
    }
}

// Answers the probe as a server that offers the given API does, and fails every other request
// without sending anything of it, as when the connection cannot be established.
internal sealed class UnsentRequestHandler(string apiVersion, Func<Exception> fail) : HttpMessageHandler
{
    private int _isProbeAnswered;

    public static Client CreateClient(string apiVersion, Func<Exception> fail)
    {
        return new Client(new HttpClient(new UnsentRequestHandler(apiVersion, fail)) { BaseAddress = new Uri("http://esdb.test") });
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method == HttpMethod.Get &&
            request.RequestUri!.AbsolutePath == FakeServer.ProbePath &&
            Interlocked.Exchange(ref _isProbeAnswered, 1) == 0)
        {
            return Task.FromResult(FakeServer.AnswerProbe(apiVersion));
        }

        throw fail();
    }
}

// Tells once the headers of a response have arrived, so that a test can act while its content is
// read.
internal sealed class HeadersArrivedHandler(HttpMessageHandler innerHandler) : DelegatingHandler(innerHandler)
{
    private readonly TaskCompletionSource _headersArrived = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task HeadersArrived => _headersArrived.Task;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        _headersArrived.TrySetResult();

        return response;
    }
}
