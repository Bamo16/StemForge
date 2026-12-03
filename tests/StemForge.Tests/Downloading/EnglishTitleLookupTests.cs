using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Time.Testing;

namespace StemForge.Tests.Downloading;

public sealed class EnglishTitleLookupTests
{
    private const string VideoId = "D0WR8r4gjmE";

    private readonly FakeTimeProvider _time = new();

    private static string Player(string videoId, string title) =>
        new JsonObject
        {
            ["videoDetails"] = new JsonObject
            {
                ["videoId"] = videoId,
                ["title"] = title,
                ["author"] = "ShibayanRecords",
            },
        }.ToJsonString();

    private async Task<EnglishTitleOutcome> LookupAsync(QueueHandler handler)
    {
        var lookup = new EnglishTitleLookup(new Factory(handler), _time);
        var task = lookup.LookupAsync(VideoId, TestContext.Current.CancellationToken);

        // The retry waits on the injected clock, so move it on until the lookup finishes.
        while (!task.IsCompleted)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        return await task;
    }

    [Fact]
    public async Task The_title_YouTube_Music_shows_in_English_is_found_with_one_request()
    {
        var handler = new QueueHandler(
            (HttpStatusCode.OK, Player(VideoId, "Tiny Little Adiantum"))
        );

        var outcome = await LookupAsync(handler);

        Assert.Equal(new EnglishTitleOutcome.Found("Tiny Little Adiantum"), outcome);
        var (endpoint, body) = Assert.Single(handler.Requests);
        Assert.Equal("player", endpoint);
        Assert.Equal(VideoId, body["videoId"]?.GetValue<string>());
        Assert.Equal("en", body["context"]?["client"]?["hl"]?.GetValue<string>());
    }

    [Fact]
    public async Task A_failed_request_is_retried_once_and_the_retry_answers()
    {
        var handler = new QueueHandler(
            (HttpStatusCode.ServiceUnavailable, "{}"),
            (HttpStatusCode.OK, Player(VideoId, "Tiny Little Adiantum"))
        );

        var outcome = await LookupAsync(handler);

        Assert.Equal(new EnglishTitleOutcome.Found("Tiny Little Adiantum"), outcome);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task An_empty_response_is_retried_once_like_a_failed_request()
    {
        var handler = new QueueHandler(
            (HttpStatusCode.OK, "{}"),
            (HttpStatusCode.OK, Player(VideoId, "Tiny Little Adiantum"))
        );

        var outcome = await LookupAsync(handler);

        Assert.Equal(new EnglishTitleOutcome.Found("Tiny Little Adiantum"), outcome);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Two_failures_give_up_after_exactly_two_requests()
    {
        var handler = new QueueHandler(
            (HttpStatusCode.ServiceUnavailable, "{}"),
            (HttpStatusCode.ServiceUnavailable, "{}"),
            (HttpStatusCode.OK, Player(VideoId, "Tiny Little Adiantum"))
        );

        var outcome = await LookupAsync(handler);

        Assert.IsType<EnglishTitleOutcome.Failed>(outcome);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task A_response_about_another_video_is_not_taken_as_this_ones_title()
    {
        var handler = new QueueHandler(
            (HttpStatusCode.OK, Player("someOtherId", "Something Else")),
            (HttpStatusCode.OK, Player("someOtherId", "Something Else"))
        );

        var outcome = await LookupAsync(handler);

        Assert.IsType<EnglishTitleOutcome.Failed>(outcome);
    }

    private sealed class QueueHandler(params (HttpStatusCode Status, string Body)[] responses)
        : HttpMessageHandler
    {
        private readonly Queue<(HttpStatusCode Status, string Body)> _responses = new(responses);

        public List<(string Endpoint, JsonObject Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!.AsObject();
            Requests.Add((request.RequestUri!.Segments[^1], body));
            var (status, content) = _responses.Dequeue();

            return new HttpResponseMessage(status)
            {
                Content = new StringContent(content, Encoding.UTF8, "application/json"),
            };
        }
    }

    private sealed class Factory(QueueHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            name == InnerTubeMusic.HttpClientName
                ? new HttpClient(handler) { BaseAddress = new Uri("https://music.youtube.com/") }
                : throw new InvalidOperationException($"Unexpected client {name}");
    }
}
