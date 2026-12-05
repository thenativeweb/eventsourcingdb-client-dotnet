using System;
using System.Text.Json;
using EventSourcingDb.Types;
using Xunit;

namespace EventSourcingDb.Tests;

public sealed class EventSourcingDbModelFactoryTests
{
    private static readonly DateTimeOffset _time = new(2026, 12, 5, 13, 46, 55, 558, TimeSpan.Zero);

    private static JsonElement BookData() =>
        JsonSerializer.SerializeToElement(new { title = "2001", count = 2 });

    [Fact]
    public void CreatesAnEventWithTheGivenValues()
    {
        var data = BookData();

        var @event = EventSourcingDbModelFactory.Event(
            id: "42",
            time: _time,
            source: "https://library.eventsourcingdb.io",
            subject: "/books/42",
            type: "io.eventsourcingdb.library.book-acquired",
            data: data,
            hash: "esdb:hash:v2:abc",
            predecessorHash: "esdb:hash:v2:def",
            traceParent: "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01",
            traceState: "rojo=00f067aa0ba902b7",
            signature: "esdb:signature:v1:123"
        );

        Assert.Equal("42", @event.Id);
        Assert.Equal(_time, @event.Time);
        Assert.Equal("https://library.eventsourcingdb.io", @event.Source);
        Assert.Equal("/books/42", @event.Subject);
        Assert.Equal("io.eventsourcingdb.library.book-acquired", @event.Type);
        Assert.Equal(data.GetRawText(), @event.Data.GetRawText());
        Assert.Equal("esdb:hash:v2:abc", @event.Hash);
        Assert.Equal("esdb:hash:v2:def", @event.PredecessorHash);
        Assert.Equal("00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01", @event.TraceParent);
        Assert.Equal("rojo=00f067aa0ba902b7", @event.TraceState);
        Assert.Equal("esdb:signature:v1:123", @event.Signature);
    }

    [Fact]
    public void FillsInWhatTheServerAlwaysSends()
    {
        var @event = CreateBookAcquired();

        Assert.Equal("1.0", @event.SpecVersion);
        Assert.Equal("application/json", @event.DataContentType);
    }

    [Fact]
    public void LeavesOutTheOptionalValues()
    {
        var @event = CreateBookAcquired();

        Assert.Equal("", @event.Hash);
        Assert.Equal("", @event.PredecessorHash);
        Assert.Null(@event.TraceParent);
        Assert.Null(@event.TraceState);
        Assert.Null(@event.Signature);
    }

    [Fact]
    public void HandsOutTheTimeInUtcAsTheServerDoes()
    {
        var timeWithOffset = _time.ToOffset(TimeSpan.FromHours(2));

        var @event = EventSourcingDbModelFactory.Event(
            "0", timeWithOffset, "https://library.eventsourcingdb.io", "/books/42", "io.eventsourcingdb.library.book-acquired", BookData());

        Assert.Equal(_time, @event.Time);
        Assert.Equal(TimeSpan.Zero, @event.Time.Offset);
    }

    [Fact]
    public void ReadsTheDataWithTheDefaultOptionsOfTheClient()
    {
        var @event = CreateBookAcquired();

        var book = @event.GetData<Book>();

        Assert.NotNull(book);
        Assert.Equal("2001", book.Title);
        Assert.Equal(2, book.Count);
    }

    [Fact]
    public void ReadsTheDataWithTheGivenOptions()
    {
        var data = JsonSerializer.SerializeToElement(new { title = "2001", count = 2 });
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = false };

        var @event = EventSourcingDbModelFactory.Event(
            "0", _time, "https://library.eventsourcingdb.io", "/books/42", "io.eventsourcingdb.library.book-acquired", data,
            dataSerializerOptions: options);

        var book = @event.GetData<Book>();

        // The given options match names exactly, so the camel-cased names of the data stay unread.
        Assert.NotNull(book);
        Assert.Equal("", book.Title);
        Assert.Equal(0, book.Count);
    }

    [Fact]
    public void FailsToVerifyAHashThatDoesNotMatchTheContent()
    {
        var @event = CreateBookAcquired();

        var exception = Assert.Throws<HashVerificationFailedException>(() => @event.VerifyHash());
        Assert.Equal("Hash verification failed.", exception.Message);
    }

    private static Event CreateBookAcquired() =>
        EventSourcingDbModelFactory.Event(
            "0", _time, "https://library.eventsourcingdb.io", "/books/42", "io.eventsourcingdb.library.book-acquired", BookData());

    private sealed record Book
    {
        public string Title { get; init; } = "";
        public int Count { get; init; }
    }
}
