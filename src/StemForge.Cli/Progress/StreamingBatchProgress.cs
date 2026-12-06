using StemForge.Cli.Json;

namespace StemForge.Cli.Progress;

/// <summary>
/// Progress surface for <c>--progress json</c>: one typed JSON object per line on stdout, flushed per
/// line, ending in one <c>result</c> record. Every record carries <c>"v": 1</c> and a <c>type</c>
/// (<c>progress</c> or <c>result</c>). See the README ("Streaming progress") for the contract.
///
/// - Percent is coalesced to whole-percent changes, and per input it never decreases. A change of
///   phase, run, model or stem is never coalesced away, and the input's end always emits.
/// - A heartbeat (a <c>progress</c> record with <c>heartbeat: true</c> repeating the last state) is
///   written whenever nothing else was written for the heartbeat interval, so a caller can tell a
///   working process from a wedged one. It runs on its own timer, because the silent stretches
///   (model loading, long inference) are exactly when the pipeline reports nothing.
/// - Warnings and errors still go to stderr, as in <c>--json</c> mode; progress never does.
/// </summary>
internal sealed class StreamingBatchProgress : IBatchProgress, IDisposable
{
    internal const int Version = 1;
    internal static readonly TimeSpan DefaultHeartbeat = TimeSpan.FromSeconds(10);

    private readonly TextWriter _out;
    private readonly TimeSpan _heartbeat;
    private readonly Lock _gate = new();
    private Timer? _timer;
    private bool _closed;
    private long _lastWriteTicks = Environment.TickCount64;

    // The last progress record written, repeated by the heartbeat.
    private ProgressRecord _last = new(
        Version,
        "progress",
        false,
        null,
        "starting",
        0,
        null,
        null,
        null,
        null,
        null,
        null,
        null,
        null
    );

    public StreamingBatchProgress(TextWriter output, TimeSpan? heartbeat = null)
    {
        _out = output;
        _heartbeat = heartbeat ?? DefaultHeartbeat;
    }

    public async Task RunAsync(int totalInputs, Func<Task> body)
    {
        _timer = new Timer(_ => Beat(), null, _heartbeat, _heartbeat);
        try
        {
            await body();
        }
        finally
        {
            StopTimer();
        }
    }

    public IInputProgress BeginInput(int index, int total, string label)
    {
        var input = new InputProgress(this, new ProgressInput(index, total, label));
        input.Begin();
        return input;
    }

    public void Log(LogLevel level, string source, string message)
    {
        if (level is LogLevel.Warning or LogLevel.Error)
            Console.Error.WriteLine($"[{Tag(level)}] {source}: {message}");
    }

    /// <summary>
    /// Writes the terminal <c>result</c> record and closes the stream. The status says how the run
    /// ended and agrees with <paramref name="exitCode"/>: succeeded (0), partial (2), failed (1), or
    /// cancelled when the run was stopped (exit code 2 if any input succeeded, else 1).
    /// </summary>
    internal void WriteResult(
        string status,
        int exitCode,
        IReadOnlyList<InputResult> inputs,
        string? error = null
    )
    {
        StopTimer();
        var written = inputs.SelectMany(r => r.OutputFiles ?? []).ToList();
        lock (_gate)
        {
            _closed = true;
            WriteLine(
                new ResultRecord(Version, "result", status, exitCode, error, written, inputs)
            );
        }
    }

    public void Dispose() => StopTimer();

    private void StopTimer()
    {
        var timer = Interlocked.Exchange(ref _timer, null);
        timer?.Dispose();
    }

    private void Beat()
    {
        lock (_gate)
        {
            if (_closed || Environment.TickCount64 - _lastWriteTicks < _heartbeat.TotalMilliseconds)
                return;
            WriteLine(_last with { Heartbeat = true });
        }
    }

    // Callers hold _gate.
    private void WriteLine(object record)
    {
        _out.WriteLine(CliJson.Serialize(record));
        _out.Flush();
        _lastWriteTicks = Environment.TickCount64;
    }

    private void Emit(ProgressRecord record)
    {
        lock (_gate)
        {
            if (_closed)
                return;
            _last = record;
            WriteLine(record);
        }
    }

    private static string Tag(LogLevel level) =>
        level switch
        {
            LogLevel.Debug => "DBG",
            LogLevel.Info => "INF",
            LogLevel.Warning => "WRN",
            LogLevel.Error => "ERR",
            _ => "???",
        };

    internal sealed record ProgressInput(int Index, int Total, string Label);

    internal sealed record ProgressRecord(
        int V,
        string Type,
        bool Heartbeat,
        ProgressInput? Input,
        string Phase,
        int OverallPercent,
        int? RunIndex,
        int? RunCount,
        string? RunLabel,
        string? Model,
        int? ModelIndex,
        int? ModelCount,
        string? Stem,
        string? Message
    );

    internal sealed record InputResult(
        string Input,
        bool Succeeded,
        IReadOnlyList<string>? OutputFiles,
        string? Error
    );

    internal sealed record ResultRecord(
        int V,
        string Type,
        string Status,
        int ExitCode,
        string? Error,
        IReadOnlyList<string> WrittenPaths,
        IReadOnlyList<InputResult> Inputs
    );

    private sealed class InputProgress(StreamingBatchProgress owner, ProgressInput input)
        : IDetailedInputProgress
    {
        private int _percent = -1;
        private (string Phase, int Run, int? Model, string? Stem)? _key;

        public void Begin() => Write("input_started", 0, null, null);

        public void Report(int overallPercent, string? activity) { }

        public void Report(JobUpdate update, int overallPercent)
        {
            var key = (update.Phase, update.RunIndex, update.ModelIndex, update.Stem);
            if (_key == key && overallPercent <= _percent && !update.IsTerminal)
                return;
            _key = key;
            Write(update.Phase, overallPercent, update, update.ErrorMessage);
        }

        public void Complete(InputOutcome outcome, string? message)
        {
            var phase = outcome switch
            {
                InputOutcome.Succeeded => "input_succeeded",
                InputOutcome.Cancelled => "input_cancelled",
                _ => "input_failed",
            };
            Write(
                phase,
                outcome == InputOutcome.Succeeded ? 100 : Math.Max(_percent, 0),
                null,
                message
            );
        }

        public void Dispose() { }

        private void Write(string phase, int percent, JobUpdate? u, string? message)
        {
            _percent = Math.Max(_percent, percent);
            owner.Emit(
                new ProgressRecord(
                    Version,
                    "progress",
                    false,
                    input,
                    phase,
                    _percent,
                    u?.RunCount > 0 ? u.RunIndex : null,
                    u?.RunCount > 0 ? u.RunCount : null,
                    u?.RunLabel,
                    u?.Model,
                    u?.ModelIndex,
                    u?.ModelCount,
                    u?.Stem,
                    message
                )
            );
        }
    }
}
