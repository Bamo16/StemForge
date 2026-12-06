using System.Text.Json;
using Spectre.Console.Cli;
using StemForge.Cli.Commands;
using StemForge.Cli.Progress;

namespace StemForge.Tests.Cli;

// Console.Out and Console.Error are process-wide, so these share a collection.
[Collection("ConsoleError")]
public sealed class StreamingBatchProgressTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        $"sfcli-stream-{Guid.NewGuid():N}"
    );

    public StreamingBatchProgressTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private static string[] Split(string text) =>
        text.Split(
            '\n',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
        );

    private static string[] Lines(StringWriter w) => Split(w.ToString());

    private static JsonElement Parse(string line) => JsonDocument.Parse(line).RootElement;

    private static JobUpdate Update(string phase, int percent, int run = 0) =>
        new()
        {
            Phase = phase,
            OverallPercent = percent,
            RunIndex = run,
            RunCount = 2,
            RunLabel = "Vocals",
        };

    [Fact]
    public void A_progress_record_has_the_documented_shape()
    {
        var w = new StringWriter();
        var stream = new StreamingBatchProgress(w, TimeSpan.FromHours(1));

        using var input = stream.BeginInput(1, 3, "b.flac");
        ((IDetailedInputProgress)input).Report(
            new JobUpdate
            {
                Phase = "progress",
                OverallPercent = 42,
                RunIndex = 0,
                RunCount = 2,
                RunLabel = "Vocals",
                Model = "m.ckpt",
                ModelIndex = 1,
                ModelCount = 2,
            },
            42
        );

        Assert.Equal(
            """{"v":1,"type":"progress","heartbeat":false,"input":{"index":1,"total":3,"label":"b.flac"},"phase":"progress","overallPercent":42,"runIndex":0,"runCount":2,"runLabel":"Vocals","model":"m.ckpt","modelIndex":1,"modelCount":2,"stem":null,"message":null}""",
            Lines(w)[1]
        );
    }

    [Fact]
    public void Percent_is_coalesced_but_a_phase_change_is_never_dropped()
    {
        var w = new StringWriter();
        var stream = new StreamingBatchProgress(w, TimeSpan.FromHours(1));
        using var input = (IDetailedInputProgress)stream.BeginInput(0, 1, "a");

        input.Report(Update("progress", 10), 10);
        input.Report(Update("progress", 10), 10); // same phase, same percent: dropped
        input.Report(Update("progress", 11), 11);
        input.Report(Update("ensembling", 11), 11); // new phase at the same percent: kept
        input.Report(Update("progress", 11, run: 1), 11); // new run: kept

        Assert.Equal(
            ["input_started", "progress", "progress", "ensembling", "progress"],
            Lines(w).Select(l => Parse(l).GetProperty("phase").GetString())
        );
    }

    [Fact]
    public void Percent_never_decreases_through_the_reporter()
    {
        var w = new StringWriter();
        var stream = new StreamingBatchProgress(w, TimeSpan.FromHours(1));
        using var input = stream.BeginInput(0, 1, "a");
        var reporter = JobProgressReporter.For(input);

        reporter.Report(Update("progress", 40));
        reporter.Report(Update("loading_model", 0)); // the pipeline re-emits the run's start
        reporter.Report(Update("progress", 55));

        Assert.Equal(
            [0, 40, 40, 55],
            Lines(w).Select(l => Parse(l).GetProperty("overallPercent").GetInt32())
        );
    }

    [Fact]
    public void Complete_writes_an_input_record_carrying_the_outcome_and_message()
    {
        var w = new StringWriter();
        var stream = new StreamingBatchProgress(w, TimeSpan.FromHours(1));

        stream.BeginInput(0, 1, "a").Complete(InputOutcome.Failed, "boom");

        var last = Parse(Lines(w)[^1]);
        Assert.Equal("input_failed", last.GetProperty("phase").GetString());
        Assert.Equal("boom", last.GetProperty("message").GetString());
    }

    [Fact]
    public async Task A_heartbeat_repeats_the_last_state_during_silence_and_stops_at_the_result()
    {
        var w = new StringWriter();
        var stream = new StreamingBatchProgress(w, TimeSpan.FromMilliseconds(40));

        await stream.RunAsync(
            1,
            async () =>
            {
                using var input = (IDetailedInputProgress)stream.BeginInput(0, 1, "a");
                input.Report(Update("loading_model", 5), 5);
                await Task.Delay(300, TestContext.Current.CancellationToken);
            }
        );
        stream.WriteResult("succeeded", 0, []);
        var count = Lines(w).Length;
        await Task.Delay(150, TestContext.Current.CancellationToken);

        var beats = Lines(w)
            .Select(Parse)
            .Where(r =>
                r.GetProperty("type").GetString() == "progress"
                && r.GetProperty("heartbeat").GetBoolean()
            )
            .ToList();
        Assert.True(beats.Count >= 2, $"expected 2+ heartbeats, got {beats.Count}");
        Assert.All(beats, b => Assert.Equal("loading_model", b.GetProperty("phase").GetString()));
        Assert.Equal(count, Lines(w).Length);
        Assert.Equal("result", Parse(Lines(w)[^1]).GetProperty("type").GetString());
    }

    [Fact]
    public void The_result_record_has_the_documented_shape()
    {
        var w = new StringWriter();
        var stream = new StreamingBatchProgress(w, TimeSpan.FromHours(1));

        stream.WriteResult(
            "partial",
            2,
            [
                new StreamingBatchProgress.InputResult("a", true, ["a1.flac", "a2.flac"], null),
                new StreamingBatchProgress.InputResult("b", false, null, "boom"),
            ]
        );

        Assert.Equal(
            """{"v":1,"type":"result","status":"partial","exitCode":2,"error":null,"writtenPaths":["a1.flac","a2.flac"],"inputs":[{"input":"a","succeeded":true,"outputFiles":["a1.flac","a2.flac"],"error":null},{"input":"b","succeeded":false,"outputFiles":null,"error":"boom"}]}""",
            Lines(w).Single()
        );
    }

    [Fact]
    public void Nothing_is_written_to_stderr()
    {
        var original = Console.Error;
        var err = new StringWriter();
        Console.SetError(err);
        try
        {
            var stream = new StreamingBatchProgress(new StringWriter(), TimeSpan.FromHours(1));
            using var input = (IDetailedInputProgress)stream.BeginInput(0, 1, "a");
            input.Report(Update("progress", 5), 5);
            input.Complete(InputOutcome.Succeeded, "1 file");
            stream.WriteResult("succeeded", 0, []);
        }
        finally
        {
            Console.SetError(original);
        }

        Assert.Equal("", err.ToString());
    }

    private async Task<(int Exit, string Out, string Err)> RunSeparate(params string[] extra)
    {
        var missing = Path.Combine(_tempDir, "missing.flac");
        var app = new CommandApp();
        app.Configure(c => c.AddCommand<SeparateCommand>("separate"));
        var (o, e) = (Console.Out, Console.Error);
        var (so, se) = (new StringWriter(), new StringWriter());
        Console.SetOut(so);
        Console.SetError(se);
        try
        {
            var exit = await app.RunAsync(
                ["separate", missing, "--preset", "vocal_balanced", .. extra],
                TestContext.Current.CancellationToken
            );
            return (exit, so.ToString(), se.ToString());
        }
        finally
        {
            Console.SetOut(o);
            Console.SetError(e);
        }
    }

    [Fact]
    public async Task Json_mode_output_is_exactly_the_single_payload()
    {
        var missing = Path.Combine(_tempDir, "missing.flac");
        var path = JsonSerializer.Serialize(missing);
        var msg = JsonSerializer.Serialize($"Input file not found: {missing}");

        var (exit, stdout, _) = await RunSeparate("--json");

        Assert.Equal(1, exit);
        Assert.Equal(
            $$"""[{"input":{{path}},"succeeded":false,"outputFiles":null,"error":{{msg}}}]"""
                + Environment.NewLine,
            stdout
        );
    }

    [Fact]
    public async Task Progress_json_streams_records_then_one_result_and_exits_like_json()
    {
        var (exit, stdout, stderr) = await RunSeparate("--progress", "json");

        var records = Split(stdout).Select(Parse).ToList();
        Assert.Equal(1, exit);
        Assert.All(records, r => Assert.Equal(1, r.GetProperty("v").GetInt32()));
        Assert.Equal(
            ["progress", "progress", "result"],
            records.Select(r => r.GetProperty("type").GetString())
        );
        Assert.Equal("failed", records[^1].GetProperty("status").GetString());
        Assert.Equal(exit, records[^1].GetProperty("exitCode").GetInt32());
        Assert.DoesNotContain("\"type\"", stderr);
    }

    [Fact]
    public async Task Progress_json_with_json_is_refused_with_a_failed_result()
    {
        var (exit, stdout, stderr) = await RunSeparate("--progress", "json", "--json");

        Assert.Equal(1, exit);
        Assert.Contains("cannot be combined", stderr);
        Assert.Equal(
            "failed",
            Parse(Split(stdout)[0]).GetProperty("status").GetString()
        );
    }
}
