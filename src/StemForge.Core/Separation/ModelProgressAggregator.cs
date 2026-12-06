using StemForge.Core.Catalog;

namespace StemForge.Core.Separation;

/// <summary>
/// Turns the raw progress ticks of ONE loaded model into a single 0-100 "within this model" value.
///
/// A plain model emits one progress stream (current/total climbing to total), and the value is
/// just <c>current * 100 / total</c>. A composite ("bag") model such as <c>htdemucs_ft</c> runs
/// several sub-models inside one weight file and emits one stream per sub-model, each restarting
/// at zero. Reading those as one stream makes the bar jump near-complete after the first
/// sub-model and then reset. Here a restart (current falls, or the previous stream was closed) is
/// taken as the next sub-model's stream, so the bar covers all of them and ends together.
///
/// Best effort (#72): the value never decreases, and a stream beyond the expected count
/// holds the bar where it is instead of resetting it. The pipeline caps the overall percent below
/// 100 and snaps to 100 on run completion.
/// </summary>
public sealed class ModelProgressAggregator
{
    private readonly int _streams;
    private int _stream;
    private int _lastCurrent = -1;
    private bool _lastFinal;
    private int _peak;

    /// <param name="streams">Expected number of progress streams for the model; 1 for a plain model.</param>
    public ModelProgressAggregator(int streams) => _streams = Math.Max(1, streams);

    /// <summary>
    /// The expected number of progress streams for a loaded model. A non-composite model has one.
    /// A composite model has one per sub-model; <c>htdemucs_ft</c> is a bag of four (one per stem).
    /// Best estimate: audio-separator's demucs pass multiplier (shifts / overlap passes, each of
    /// which would add a stream per sub-model) is not read from the config, so one pass per
    /// sub-model is assumed. If more streams arrive than expected, the bar holds at its peak.
    /// </summary>
    public static int StreamsFor(string? modelName) =>
        modelName is not null && ModelProfileResolver.IsCompositeModel(modelName)
            ? ModelProfileResolver.SubModelCount(modelName)
            : 1;

    /// <summary>Feeds one tick and returns the model's 0-100 progress.</summary>
    public int Add(int current, int total, bool final = false)
    {
        var within = Math.Min(100, Math.Max(0, current * 100 / total));
        if (_streams == 1)
            return within;

        if (_lastCurrent >= 0 && (_lastFinal || current < _lastCurrent))
            _stream++;
        _lastCurrent = current;
        _lastFinal = final;

        var stream = Math.Min(_stream, _streams - 1);
        _peak = Math.Max(_peak, (stream * 100 + within) / _streams);
        return _peak;
    }
}
