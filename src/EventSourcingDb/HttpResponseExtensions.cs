using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace EventSourcingDb;

public static class HttpResponseExtensions
{
    public static void ThrowIfNotValidServerHeader(this HttpResponseMessage response)
    {
        if (!response.HasValidServerHeader())
        {
            throw new InvalidOperationException("Server must be EventSourcingDB.");
        }
    }

    internal static bool HasValidServerHeader(this HttpResponseMessage response)
    {
        var serverHeader = response.Headers.Server.ToString();

        return !string.IsNullOrEmpty(serverHeader) && serverHeader.StartsWith("EventSourcingDB/", StringComparison.Ordinal);
    }

    internal static async Task ThrowIfNotSuccessStatusCode(
        this HttpResponseMessage response,
        CancellationToken cancellationToken = default
    )
    {
        if (response.StatusCode is not HttpStatusCode.OK)
        {
            var errorResponse = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new HttpRequestException(
                message: $"Unexpected status code ('{errorResponse}').", inner: null, statusCode: response.StatusCode
            );
        }
    }
}
