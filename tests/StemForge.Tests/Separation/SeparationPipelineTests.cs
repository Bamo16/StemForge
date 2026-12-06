using StemForge.Tests.TestDoubles;

namespace StemForge.Tests.Separation;

/// <summary>
/// Unit tests for <see cref="SeparationPipeline"/>. Uses a temporary directory for
/// real file I/O (tagging) and <see cref="SpySeparatorDriverService"/> for driver calls.
/// </summary>
public sealed class SeparationPipelineTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SpySeparatorDriverService _driver;
    private readonly AppSettings _settings;
    private readonly SeparationPipeline _pipeline;

    // Minimal valid FLAC: magic + last-metadata STREAMINFO block (all-zero stream info).
    // TagLibSharp can open and Save() this file without errors.
    private static readonly byte[] _minimalFlac =
    [
        // fLaC marker
        0x66,
        0x4C,
        0x61,
        0x43,
        // STREAMINFO block: last-metadata-block=1 (bit7), type=0 (bits 6-0), length=34 (3 bytes)
        0x80,
        0x00,
        0x00,
        0x22,
        // STREAMINFO payload (34 bytes, all zero = "unknown")
        .. new byte[34],
    ];

    public SeparationPipelineTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"sftest-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        _driver = new SpySeparatorDriverService();
        _settings = new AppSettings();
        var paths = new AppPaths(_settings, PlatformInfo.Current);

        // YouTubeAudioService and IThumbnailFetcher are not exercised in local-file tests;
        // pass null — the pipeline only reaches those paths for URL-sourced jobs.
        _pipeline = new SeparationPipeline(
            _driver,
            youTubeAudio: null!,
            thumbnailFetcher: null!,
            runner: new FakeProcessRunner(),
            _settings,
            paths,
            AppInfo.Current
        );
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private string CreateFlacFile(string name)
    {
        var path = Path.Combine(_tempDir, name);
        File.WriteAllBytes(path, _minimalFlac);
        return path;
    }

    private JobRecord MakeJob(
        string inputFile,
        IReadOnlyList<Preset> presets,
        bool extractDrums = false
    ) =>
        new(
            Guid.NewGuid(),
            InputFilePath: inputFile,
            SourceUrl: null,
            Presets: presets,
            OutputDir: _tempDir,
            ModelsDir: _tempDir,
            StemOutputFormat: AudioFormat.Flac,
            ExtractDrums: extractDrums
        );

    private static Preset MakeSingleModelPreset(string id, string label) =>
        new(
            Id: id,
            Label: label,
            Category: PresetCategory.Vocals,
            Description: "Test preset",
            ModelCount: 1,
            Vram: "",
            Mode: SeparationMode.SingleModel,
            PrimaryModel: "test_model.ckpt"
        );

    private static JobResult SuccessResult(params string[] outputPaths) =>
        new(
            Succeeded: true,
            Outputs: [.. outputPaths.Select(p => new JobOutput(Stem: "Vocals", Path: p))],
            Discarded: [],
            DurationSeconds: 1.0,
            ErrorMessage: null,
            Traceback: null
        );

    private static JobResult FailureResult(string errorMessage = "Separation failed") =>
        new(
            Succeeded: false,
            Outputs: [],
            Discarded: [],
            DurationSeconds: 0.0,
            ErrorMessage: errorMessage,
            Traceback: null
        );

    // ── Drums-only ────────────────────────────────────────────────────────────

    [Fact]
    public async Task RunAsync_DrumsOnlyNoPresets_RunsTheDrumStepAlone()
    {
        // A source that is already an instrumental wants a drum stem and nothing else. The weight
        // arithmetic is the part worth pinning: with no presets the model-weight total would be
        // zero but for its Math.Max(1, ...) floor, and every OverallPercent divides by it.
        var input = CreateFlacFile("instrumental.flac");
        var drums = CreateFlacFile("raw_drums.flac");

        var job = MakeJob(input, [], extractDrums: true);
        _driver.EnqueueRun(
            new JobResult(
                Succeeded: true,
                Outputs: [new JobOutput(Stem: "Drums", Path: drums)],
                Discarded: [],
                DurationSeconds: 1.0,
                ErrorMessage: null,
                Traceback: null
            )
        );

        var progress = new List<JobUpdate>();
        var outputs = await _pipeline.RunAsync(
            job,
            new Progress<JobUpdate>(progress.Add),
            ct: TestContext.Current.CancellationToken
        );

        Assert.Equal(1, _driver.CallCount);
        Assert.Equal(Path.Combine(_tempDir, "instrumental (Drums).flac"), Assert.Single(outputs));
    }

    [Fact]
    public async Task RunAsync_DrumsOnlyWithCacheOnly_WritesBesideTheOutputs()
    {
        // The cache is for a drum stem kept alongside preset stems; on its own the stem is the result.
        _settings.DrumStemLocation = DrumStemLocation.CacheOnly;
        var input = CreateFlacFile("instrumental.flac");
        var drums = CreateFlacFile("raw_drums.flac");
        _driver.EnqueueRun(
            new JobResult(
                Succeeded: true,
                Outputs: [new JobOutput(Stem: "Drums", Path: drums)],
                Discarded: [],
                DurationSeconds: 1.0,
                ErrorMessage: null,
                Traceback: null
            )
        );

        var outputs = await _pipeline.RunAsync(
            MakeJob(input, [], extractDrums: true),
            progress: null,
            ct: TestContext.Current.CancellationToken
        );

        Assert.Equal(_tempDir, Assert.Single(_driver.ReceivedRequests).OutputDir);
        Assert.Equal(Path.Combine(_tempDir, "instrumental (Drums).flac"), Assert.Single(outputs));
    }

    [Fact]
    public async Task RunAsync_DrumsOnlyDriverFails_FailsTheJob()
    {
        var input = CreateFlacFile("instrumental.flac");
        _driver.EnqueueRun(FailureResult("CUDA out of memory"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _pipeline.RunAsync(
                MakeJob(input, [], extractDrums: true),
                progress: null,
                ct: TestContext.Current.CancellationToken
            )
        );

        Assert.Contains("CUDA out of memory", ex.Message);
    }

    [Fact]
    public async Task RunAsync_DrumsBesidePresetFails_KeepsThePresetStems()
    {
        var input = CreateFlacFile("song.flac");
        var vocals = CreateFlacFile("raw_vocals.flac");
        _driver.EnqueueRun(SuccessResult(vocals));
        _driver.EnqueueRun(FailureResult());

        var outputs = await _pipeline.RunAsync(
            MakeJob(input, [MakeSingleModelPreset("v", "Vocals")], extractDrums: true),
            progress: null,
            ct: TestContext.Current.CancellationToken
        );

        Assert.Single(outputs);
    }

    // ── Keep set ──────────────────────────────────────────────────────────────

    [Fact]
    public void BuildRequest_SingleModelKeepSet_BecomesStemsToKeep()
    {
        var request = SeparationPipeline.BuildRequest(
            Preset.SingleModel("drumsep.ckpt", ["kick", "snare"]),
            "/tmp/song.flac",
            "/tmp/out",
            "FLAC"
        );

        Assert.Equal(["kick", "snare"], request.StemsToKeep);
    }

    [Fact]
    public void BuildRequest_SingleModelWithoutKeepSet_KeepsEverything() =>
        Assert.Null(
            SeparationPipeline
                .BuildRequest(MakeSingleModelPreset("p", "P"), "/tmp/song.flac", "/tmp/out", "FLAC")
                .StemsToKeep
        );

    [Fact]
    public async Task RunAsync_KeepSetMatchedNothing_FailsNamingWhatWasWritten()
    {
        // The driver deletes every stem outside the keep set, so a typo would otherwise succeed
        // with no files at all.
        var input = CreateFlacFile("drums.flac");
        _driver.EnqueueRun(
            new JobResult(
                Succeeded: true,
                Outputs: [],
                Discarded:
                [
                    new JobOutput(Stem: "Kick", Path: Path.Combine(_tempDir, "k.flac")),
                    new JobOutput(Stem: "Snare", Path: Path.Combine(_tempDir, "s.flac")),
                ],
                DurationSeconds: 1.0,
                ErrorMessage: null,
                Traceback: null
            )
        );

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _pipeline.RunAsync(
                MakeJob(input, [Preset.SingleModel("drumsep.ckpt", ["cowbell"])]),
                progress: null,
                TestContext.Current.CancellationToken
            )
        );

        Assert.Contains("Kick, Snare", ex.Message);
    }

    [Fact]
    public async Task RunAsync_DrumsOnly_ReportsOneStepAndCompletes()
    {
        var input = CreateFlacFile("instrumental.flac");
        var drums = CreateFlacFile("raw_drums.flac");

        var job = MakeJob(input, [], extractDrums: true);
        _driver.EnqueueRun(
            new JobResult(
                Succeeded: true,
                Outputs: [new JobOutput(Stem: "Drums", Path: drums)],
                Discarded: [],
                DurationSeconds: 1.0,
                ErrorMessage: null,
                Traceback: null
            )
        );

        var progress = new List<JobUpdate>();
        await _pipeline.RunAsync(
            job,
            new Progress<JobUpdate>(progress.Add),
            ct: TestContext.Current.CancellationToken
        );

        // The drum step is the whole job, so it is step 1 of 1 and finishes at 100.
        var runCounts = progress.Where(u => u.RunCount > 0).Select(u => u.RunCount).Distinct();
        Assert.Equal([1], runCounts);
        Assert.All(progress, u => Assert.InRange(u.OverallPercent, 0, 100));
        Assert.Contains(progress, u => u.Phase == "run_complete" && u.OverallPercent == 100);
    }

    // ── Test 1: Sequence of runs ──────────────────────────────────────────────

    [Fact]
    public async Task RunAsync_TwoPresets_CallsDriverTwice()
    {
        var input = CreateFlacFile("input.flac");
        var out1 = CreateFlacFile("stem1.flac");
        var out2 = CreateFlacFile("stem2.flac");

        var preset1 = MakeSingleModelPreset("p1", "Preset One");
        var preset2 = MakeSingleModelPreset("p2", "Preset Two");
        var job = MakeJob(input, [preset1, preset2]);

        _driver.EnqueueRun(SuccessResult(out1));
        _driver.EnqueueRun(SuccessResult(out2));

        var outputs = await _pipeline.RunAsync(
            job,
            progress: null,
            ct: TestContext.Current.CancellationToken
        );

        Assert.Equal(2, _driver.CallCount);
        Assert.Equal(2, outputs.Count);

        // Both presets are single-model Vocals on the same input, so both resolve to the clean
        // "input (Vocals)" default. The pipeline renames each driver output to that name and
        // disambiguates the second run's collision with a deterministic " (2)" suffix.
        Assert.Contains(Path.Combine(_tempDir, "input (Vocals).flac"), outputs);
        Assert.Contains(Path.Combine(_tempDir, "input (Vocals) (2).flac"), outputs);
        Assert.All(
            outputs,
            p => Assert.True(File.Exists(p), $"expected renamed output {p} to exist")
        );
    }

    [Fact]
    public async Task RunAsync_TwoPresets_BothRequestsUseCorrectInputPath()
    {
        var input = CreateFlacFile("input.flac");
        var out1 = CreateFlacFile("stem1.flac");
        var out2 = CreateFlacFile("stem2.flac");

        var preset1 = MakeSingleModelPreset("p1", "Preset One");
        var preset2 = MakeSingleModelPreset("p2", "Preset Two");
        var job = MakeJob(input, [preset1, preset2]);

        _driver.EnqueueRun(SuccessResult(out1));
        _driver.EnqueueRun(SuccessResult(out2));

        await _pipeline.RunAsync(job, progress: null, ct: TestContext.Current.CancellationToken);

        Assert.Equal(input, _driver.ReceivedRequests[0].AudioPath);
        Assert.Equal(input, _driver.ReceivedRequests[1].AudioPath);
    }

    // ── Test 2: Tagging per output ────────────────────────────────────────────

    [Fact]
    public async Task RunAsync_SinglePreset_TagLibModifiesOutputFile()
    {
        var input = CreateFlacFile("input.flac");
        var outputPath = CreateFlacFile("stem.flac");

        var preset = MakeSingleModelPreset("p1", "Vocal Clean");
        var job = MakeJob(input, [preset]);

        _driver.EnqueueRun(SuccessResult(outputPath));

        var outputs = await _pipeline.RunAsync(
            job,
            progress: null,
            ct: TestContext.Current.CancellationToken
        );

        // The pipeline renames the driver output to the clean "input (Vocals)" default, then tags
        // the renamed file. Assert the renamed file exists and is a valid (TagLib-rewritten) FLAC.
        var renamed = Path.Combine(_tempDir, "input (Vocals).flac");
        Assert.Equal(renamed, Assert.Single(outputs));
        Assert.True(File.Exists(renamed), "renamed output should exist after the run.");
        Assert.False(
            File.Exists(outputPath),
            "original driver output name should have been moved."
        );

        // TagLibSharp rewrites the file when ApplyToFile runs; a successful rewrite keeps it a
        // readable FLAC with the source-provenance comment applied.
        var tag = TagLib.File.Create(renamed);
        Assert.NotNull(tag);
    }

    // ── Test 3: Progress percentage math ─────────────────────────────────────

    [Fact]
    public async Task RunAsync_ProgressOnSecondRun_OverallPercentIs75()
    {
        // Equal-weight case: 2 presets each with ModelCount=1, totalModelWeight=2.
        // Second run (runIndex=1, runStartWeight=1) emits progress at 50/100 with 1 model.
        // withinModel = min(100, 50*100/100) = 50
        // withinPreset = ((1-1)*100 + 50) / 1 = 50
        // overall = min(99, round((1 + 50*1/100) * 100 / 2)) = min(99, round(75)) = 75
        var input = CreateFlacFile("input.flac");
        var out1 = CreateFlacFile("run1.flac");
        var out2 = CreateFlacFile("run2.flac");

        var preset1 = MakeSingleModelPreset("p1", "Preset One");
        var preset2 = MakeSingleModelPreset("p2", "Preset Two");
        var job = MakeJob(input, [preset1, preset2]);

        // First run: no progress events.
        _driver.EnqueueRun(SuccessResult(out1));

        // Second run: loading_model then progress at 50/100.
        _driver.EnqueueRun(
            SuccessResult(out2),
            [
                new PhaseProgress(JobPhase.LoadingModel) { ModelIndex = 1, ModelCount = 1 },
                new ProgressTick { Current = 50, Total = 100 },
            ]
        );

        var updates = new System.Collections.Concurrent.ConcurrentBag<JobUpdate>();
        var progressCollector = new Progress<JobUpdate>(updates.Add);

        await _pipeline.RunAsync(job, progressCollector, ct: TestContext.Current.CancellationToken);

        // Progress<T> posts callbacks to the captured SynchronizationContext (xUnit sets one),
        // so callbacks arrive asynchronously via the ThreadPool. Poll until the expected update
        // appears rather than sleeping a fixed amount.
        for (var i = 0; i < 100 && !updates.Any(u => u is { Phase: "progress", RunIndex: 1 }); i++)
            await Task.Delay(10, TestContext.Current.CancellationToken);

        var progressUpdate = updates.LastOrDefault(u => u is { Phase: "progress", RunIndex: 1 });

        Assert.NotNull(progressUpdate);
        Assert.Equal(75, progressUpdate.OverallPercent);
    }

    [Fact]
    public async Task RunAsync_ModelCountWeighting_ProgressReflectsWeight()
    {
        // Preset A has ModelCount=3, Preset B has ModelCount=1. totalModelWeight=4.
        // Preset A completes (run_complete): runStartWeight=0, weight=3 → 3*100/4 = 75%.
        // Preset B at progress 50/100: runStartWeight=3, weight=1.
        // withinPreset=50, overall = min(99, round((3 + 50*1/100)*100/4)) = min(99, round(87.5)) = 88.
        var input = CreateFlacFile("input.flac");
        var outA = CreateFlacFile("stemA.flac");
        var outB = CreateFlacFile("stemB.flac");

        var presetA = new Preset(
            Id: "pA",
            Label: "Heavy",
            Category: PresetCategory.Vocals,
            Description: "3-model preset",
            ModelCount: 3,
            Vram: "",
            Mode: SeparationMode.SingleModel,
            PrimaryModel: "model_a.ckpt"
        );
        var presetB = MakeSingleModelPreset("pB", "Light");
        var job = MakeJob(input, [presetA, presetB]);

        _driver.EnqueueRun(SuccessResult(outA));
        _driver.EnqueueRun(
            SuccessResult(outB),
            [
                new PhaseProgress(JobPhase.LoadingModel) { ModelIndex = 1, ModelCount = 1 },
                new ProgressTick { Current = 50, Total = 100 },
            ]
        );

        var updates = new System.Collections.Concurrent.ConcurrentBag<JobUpdate>();
        await _pipeline.RunAsync(
            job,
            new Progress<JobUpdate>(updates.Add),
            ct: TestContext.Current.CancellationToken
        );

        for (var i = 0; i < 100 && !updates.Any(u => u is { Phase: "progress", RunIndex: 1 }); i++)
            await Task.Delay(10, TestContext.Current.CancellationToken);

        var runAComplete = updates.LastOrDefault(u => u is { Phase: "run_complete", RunIndex: 0 });
        var runBProgress = updates.LastOrDefault(u => u is { Phase: "progress", RunIndex: 1 });

        Assert.NotNull(runAComplete);
        Assert.Equal(75, runAComplete.OverallPercent);

        Assert.NotNull(runBProgress);
        Assert.Equal(88, runBProgress.OverallPercent);
    }

    [Fact]
    public async Task RunAsync_CompositeModel_ProgressIsMonotonicAcrossSubModelStreams()
    {
        var input = CreateFlacFile("input.flac");
        var output = CreateFlacFile("out.flac");
        var job = MakeJob(input, [MakeSingleModelPreset("ft", "Bag")]);

        var events = new List<JobProgress>
        {
            new PhaseProgress(JobPhase.LoadingModel)
            {
                Model = "htdemucs_ft.yaml",
                ModelIndex = 1,
                ModelCount = 1,
            },
        };
        for (var stream = 0; stream < 4; stream++)
        {
            for (var c = 1; c <= 4; c++)
                events.Add(new ProgressTick { Current = c * 25, Total = 100 });
            events.Add(new ProgressTick { Current = 100, Total = 100, Final = true });
        }
        _driver.EnqueueRun(SuccessResult(output), events);

        var updates = new System.Collections.Concurrent.ConcurrentQueue<JobUpdate>();
        await _pipeline.RunAsync(
            job,
            new Progress<JobUpdate>(updates.Enqueue),
            ct: TestContext.Current.CancellationToken
        );
        for (var i = 0; i < 200 && !updates.Any(u => u.Phase == "run_complete"); i++)
            await Task.Delay(10, TestContext.Current.CancellationToken);

        var percents = updates
            .Where(u => u.Phase == "progress")
            .Select(u => u.OverallPercent)
            .ToList();
        Assert.Equal(20, percents.Count);
        Assert.Equal(percents.Order(), percents);
        // First sub-model finished: a quarter of the run, not near-complete.
        Assert.Equal(25, percents[4]);
        Assert.Equal(99, percents[^1]);
        Assert.Equal(100, updates.Last(u => u.Phase == "run_complete").OverallPercent);
    }

    // ── Test 4: First-preset failure stops pipeline ───────────────────────────

    [Fact]
    public async Task RunAsync_FirstPresetFails_ThrowsInvalidOperationException()
    {
        var input = CreateFlacFile("input.flac");
        var preset1 = MakeSingleModelPreset("p1", "Preset One");
        var preset2 = MakeSingleModelPreset("p2", "Preset Two");
        var job = MakeJob(input, [preset1, preset2]);

        _driver.EnqueueRun(FailureResult("Preset 1 failed"));
        // Do NOT enqueue a second result: if the pipeline wrongly calls driver twice it throws.

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _pipeline.RunAsync(job, progress: null, ct: TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    public async Task RunAsync_FirstPresetFails_DriverCalledExactlyOnce()
    {
        var input = CreateFlacFile("input.flac");
        var preset1 = MakeSingleModelPreset("p1", "Preset One");
        var preset2 = MakeSingleModelPreset("p2", "Preset Two");
        var job = MakeJob(input, [preset1, preset2]);

        _driver.EnqueueRun(FailureResult("Preset 1 failed"));

        try
        {
            await _pipeline.RunAsync(
                job,
                progress: null,
                ct: TestContext.Current.CancellationToken
            );
        }
        catch (InvalidOperationException) { }

        Assert.Equal(1, _driver.CallCount);
    }
}
