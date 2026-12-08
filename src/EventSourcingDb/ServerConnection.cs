using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Mime;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace EventSourcingDb;

// What both APIs share: the HttpClient, the Authorization header with the API token, the stall
// timeout that bounds every request, the serialization, and the logger.
//
// The API token goes with every request except the pings, which EventSourcingDB answers without
// one. Since a default header of the HttpClient cannot be left out of a single request, the
// header goes with each request instead. Without it, as with an HttpClient that the application
// passes in, the requests carry whatever Authorization header the HttpClient sets.
internal sealed class ServerConnection(
    HttpClient httpClient,
    AuthenticationHeaderValue? authorization,
    TimeSpan stallTimeout,
    JsonSerializerOptions dataSerializerOptions,
    ILogger<Client> logger)
{
    public static readonly JsonSerializerOptions DefaultSerializerOptions = new JsonSerializerOptions
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public HttpClient HttpClient { get; } = httpClient;

    // A request fails once nothing arrives from the server for this long, from sending it until
    // its end. Everything that arrives starts the time anew, so it does not limit how long a
    // stream lasts. EventSourcingDB sends heartbeats on its streams, so these never fall silent
    // while the connection is intact.
    public TimeSpan StallTimeout { get; } = stallTimeout;

    public JsonSerializerOptions DataSerializerOptions { get; } = dataSerializerOptions;

    public ILogger<Client> Logger { get; } = logger;

    public static WriteContent CreateWriteContent(object body)
    {
        return new WriteContent(JsonSerializer.SerializeToUtf8Bytes(body, DefaultSerializerOptions));
    }

    public static StringContent CreateJsonContent(object body)
    {
        return new StringContent(
            JsonSerializer.Serialize(body, DefaultSerializerOptions),
            Encoding.UTF8,
            MediaTypeNames.Application.Json
        );
    }

    // Sends a request and fails with a ConnectionStalledException once nothing arrives from the
    // server for the stall timeout, whether while waiting for the response headers, while reading
    // a response that is read completely before it is returned (ResponseContentRead, see below),
    // or while reading the content of a response later on, such as a stream (ResponseHeadersRead)
    // or the text of an error. The request carries the API token, unless withApiToken is false, as
    // for the pings.
    public async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        HttpCompletionOption completionOption,
        CancellationToken token,
        bool withApiToken = true)
    {
        if (withApiToken && authorization is not null)
        {
            request.Headers.Authorization = authorization;
        }

        HttpResponseMessage response;

        using (var stallSource = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            stallSource.CancelAfter(StallTimeout);

            try
            {
                response = await HttpClient
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stallSource.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stallSource.IsCancellationRequested && !token.IsCancellationRequested)
            {
                throw CreateConnectionStalledException();
            }
            catch (OperationCanceledException exception) when (token.IsCancellationRequested && exception.CancellationToken != token)
            {
                // HttpClient only knows the linked token, but callers tell their own cancellation
                // apart by its token, so the exception must carry the caller's token.
                throw new TaskCanceledException(exception.Message, exception, token);
            }
        }

        response.Content = new StallDetectingContent(response.Content, StallTimeout, CreateConnectionStalledException);

        // Only an answer of 200 from EventSourcingDB is read here. Any other answer is left to the
        // caller, which checks its Server header and its status before it reads its text, so that
        // a failure to read the text hides neither of them.
        if (completionOption is HttpCompletionOption.ResponseContentRead &&
            response.StatusCode is HttpStatusCode.OK &&
            response.HasValidServerHeader())
        {
            try
            {
                // Reading the content buffers it, so it can be read again afterwards.
                await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
            }
            catch
            {
                response.Dispose();
                throw;
            }
        }

        return response;
    }

    // Reads an answer that is not 200 as the error that the server reports with it, which is
    // plain text. The status alone tells what the server did, so if the text cannot be read, as
    // when the connection breaks off or stalls within it, the error keeps its status, without a
    // description, and with the failure to read the text as its inner exception. Only a
    // cancellation by the caller ends the read as a cancellation, as it ends any other step.
    public static async Task<DbApiException> ReadStatusErrorAsync(
        HttpResponseMessage response,
        Func<HttpStatusCode, string, string?> getCode,
        CancellationToken token)
    {
        var description = string.Empty;
        Exception? readFailure = null;

        try
        {
            var text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);

            // The server ends the text with a line break, which is not part of the description.
            description = text.TrimEnd('\r', '\n');
        }
        catch (Exception exception) when (!token.IsCancellationRequested)
        {
            readFailure = exception;
        }

        return new DbApiException(
            response.StatusCode,
            description,
            getCode(response.StatusCode, description),
            details: null,
            retryAfter: GetRetryAfter(response),
            innerException: readFailure
        );
    }

    // A stream that the server ends before it is complete, such as a finite stream of the v2 API
    // without its end item, or an observation, which never ends on its own. The server ends a
    // stream like this only after an unexpected failure.
    public static HttpIOException CreateStreamEndedPrematurelyException()
    {
        return new HttpIOException(HttpRequestError.ResponseEnded, "The stream ended before it was complete.");
    }

    private static TimeSpan? GetRetryAfter(HttpResponseMessage response)
    {
        if (response.StatusCode is not HttpStatusCode.TooManyRequests)
        {
            return null;
        }

        return response.Headers.RetryAfter?.Delta;
    }

    private ConnectionStalledException CreateConnectionStalledException()
    {
        return new ConnectionStalledException(
            FormattableString.Invariant($"Nothing arrived from the server for {StallTimeout.TotalSeconds} seconds.")
        );
    }
}
