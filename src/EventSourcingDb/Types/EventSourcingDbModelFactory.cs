using System;
using System.Globalization;
using System.Text.Json;

namespace EventSourcingDb.Types;

/// <summary>
/// Creates instances of types that otherwise only come from the server, for tests.
/// </summary>
public static class EventSourcingDbModelFactory
{
    // One instance for all events, as a client has one, since the options cache what they learn
    // about the types they read.
    private static readonly JsonSerializerOptions _defaultDataSerializerOptions = Client.CreateDefaultDataSerializerOptions();

    /// <summary>
    /// Creates an event as the server would hand it out. The hash and the signature are taken as
    /// given, so VerifyHash and VerifySignature succeed only for values that match the content.
    /// </summary>
    public static Event Event(
        string id,
        DateTimeOffset time,
        string source,
        string subject,
        string type,
        JsonElement data,
        string hash = "",
        string predecessorHash = "",
        string? traceParent = null,
        string? traceState = null,
        string? signature = null,
        JsonSerializerOptions? dataSerializerOptions = null)
    {
        // The server writes the time in UTC, with no more fractional digits than it needs, and the
        // hash covers the time as written, so the event gets it in that form, as from the server.
        var cloudEvent = new CloudEvent(
            SpecVersion: "1.0",
            Id: id,
            Time: time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture),
            Source: source,
            Subject: subject,
            Type: type,
            DataContentType: "application/json",
            Data: data,
            Hash: hash,
            PredecessorHash: predecessorHash,
            TraceParent: traceParent,
            TraceState: traceState,
            Signature: signature
        );

        return new Event(cloudEvent, dataSerializerOptions ?? _defaultDataSerializerOptions);
    }
}
