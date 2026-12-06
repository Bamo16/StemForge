namespace StemForge.Tests.Separation;

public sealed class ModelProgressAggregatorTests
{
    /// <summary>Four demucs bag streams, each 0..total, closed with a final tick.</summary>
    private static IEnumerable<(int Current, int Total, bool Final)> BagTicks(
        int streams,
        int total = 8
    )
    {
        for (var s = 0; s < streams; s++)
        {
            for (var c = 1; c <= total; c++)
                yield return (c, total, false);
            yield return (total, total, true);
        }
    }

    [Theory]
    [InlineData("htdemucs_ft.yaml", 4)]
    [InlineData("htdemucs_ft", 4)]
    [InlineData("htdemucs_6s.yaml", 1)]
    [InlineData("htdemucs.yaml", 1)]
    [InlineData("model_bs_roformer_ep_317_sdr_12.9755.ckpt", 1)]
    [InlineData(null, 1)]
    public void StreamsFor_UsesCompositeFlagAndSubModelCount(string? model, int expected) =>
        Assert.Equal(expected, ModelProgressAggregator.StreamsFor(model));

    [Fact]
    public void Composite_FourStreams_IsMonotonicNeverEarlyNearCompleteAndEndsAtOneHundred()
    {
        var agg = new ModelProgressAggregator(4);
        var seen = BagTicks(4).Select(t => agg.Add(t.Current, t.Total, t.Final)).ToList();

        Assert.Equal(seen.Order(), seen);
        Assert.Equal(100, seen[^1]);
        // After the whole first sub-model the bar is a quarter done, not near-complete.
        Assert.Equal(25, seen[8]);
        Assert.All(seen.Take(9), p => Assert.True(p <= 25));
    }

    [Fact]
    public void Composite_ResetWithoutFinalTick_IsStillTheNextStream()
    {
        var agg = new ModelProgressAggregator(2);
        Assert.Equal(50, agg.Add(100, 100));
        Assert.Equal(50, agg.Add(0, 100));
        Assert.Equal(75, agg.Add(50, 100));
        Assert.Equal(100, agg.Add(100, 100));
    }

    [Fact]
    public void Composite_MoreStreamsThanExpected_HoldsAtPeakInsteadOfResetting()
    {
        var agg = new ModelProgressAggregator(2);
        var seen = BagTicks(4).Select(t => agg.Add(t.Current, t.Total, t.Final)).ToList();

        Assert.Equal(seen.Order(), seen);
        Assert.Equal(100, seen[^1]);
    }

    [Fact]
    public void NonComposite_SingleStream_IsPlainPercentage()
    {
        var agg = new ModelProgressAggregator(1);

        Assert.Equal(10, agg.Add(1, 10));
        Assert.Equal(50, agg.Add(5, 10));
        Assert.Equal(100, agg.Add(10, 10, final: true));
        // A restart is not reinterpreted for a plain model: the value just follows the ticks.
        Assert.Equal(10, agg.Add(1, 10));
    }
}
