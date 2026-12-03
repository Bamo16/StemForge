namespace StemForge.Tests.TestDoubles;

/// <summary>Answers every lookup with one canned outcome and records the video ids asked about.</summary>
internal sealed class StubEnglishTitleLookup(EnglishTitleOutcome outcome) : IEnglishTitleLookup
{
    public List<string> VideoIds { get; } = [];

    public Task<EnglishTitleOutcome> LookupAsync(string videoId, CancellationToken ct = default)
    {
        VideoIds.Add(videoId);

        return Task.FromResult(outcome);
    }
}
