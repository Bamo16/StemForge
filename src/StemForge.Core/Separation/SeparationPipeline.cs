namespace StemForge.Core.Separation;

/// <summary>
/// UI-agnostic separation orchestration. Runs the full pipeline for a single
/// <see cref="JobRecord"/> — download, all preset runs, optional drum extraction,
/// keep-source — and reports progress via a single <see cref="IProgress{JobUpdate}"/> stream.
///
/// Toolchain failures propagate as exceptions; the caller is responsible for mapping
/// <see cref="OperationCanceledException"/> and <see cref="Exception"/> to terminal state.
/// </summary>
public sealed class SeparationPipeline(
    ISeparatorDriverService driver,
    YouTubeAudioService youTubeAudio,
    IThumbnailFetcher thumbnailFetcher,
    IProcessRunner runner,
    AppSettings settings,
    AppPaths paths,
    IAppInfo appInfo
)
{
    private readonly ISeparatorDriverService _driver = driver;
    private readonly YouTubeAudioService _youTubeAudio = youTubeAudio;
    private readonly IThumbnailFetcher _thumbnailFetcher = thumbnailFetcher;
    private readonly IProcessRunner _runner = runner;
    private readonly AppSettings _settings = settings;
    private readonly AppPaths _paths = paths;
    private readonly IAppInfo _appInfo = appInfo;

    /// <summary>
    /// Runs all pipeline stages for <paramref name="job"/>. Progress updates are reported via
    /// <paramref name="progress"/>. Cancellation propagates as <see cref="OperationCanceledException"/>;
    /// toolchain failures propagate as <see cref="InvalidOperationException"/>.
    /// </summary>
    public async Task<IReadOnlyList<string>> RunAsync(
        JobRecord job,
        IProgress<JobUpdate>? progress,
        CancellationToken ct
    )
    {
        // A job that asks only for the source is a download, and goes the way
        // `stemforge-cli download` does: named, tagged and given cover art identically.
        if (job.IsSourceOnly)
            return [await DownloadOnlyAsync(job, progress, ct)];

        var allOutputFiles = new List<string>();
        SourceTagInfo? sourceInfo = null;
        var version = _appInfo.FullVersion;

        // One naming authority for the whole job. Every run writes into the shared output directory,
        // so collisions (two runs emitting the same stem name) are resolved against this single set
        // of already-claimed names in deterministic reservation order. Seeded before anything is
        // written, so what is already in the directory (an earlier job's stems) counts as taken.
        var namer = new OutputNamer();
        namer.Seed(job.OutputDir);

        // ── Download step ─────────────────────────────────────────────────────
        string inputFile;
        if (job.SourceUrl is { Length: > 0 } url)
        {
            progress?.Report(
                new JobUpdate
                {
                    Phase = "downloading",
                    OverallPercent = 0,
                    RunIndex = 0,
                    RunCount = 0,
                }
            );

            var dlLog = new Progress<string>(_ => { }); // log lines go to AppLogger inside YouTubeAudioService

            var dlTempDir = Path.Combine(Path.GetTempPath(), $"stemforge-dl-{Guid.NewGuid():N}");
            Directory.CreateDirectory(dlTempDir);

            try
            {
                (inputFile, sourceInfo) = await DownloadAudioAsync(
                    url,
                    dlTempDir,
                    dlLog,
                    progress,
                    ct,
                    job.PreResolvedMeta
                );
            }
            catch
            {
                // Clean up on download failure before propagating.
                try
                {
                    Directory.Delete(dlTempDir, recursive: true);
                }
                catch { }
                throw;
            }
        }
        else
        {
            inputFile =
                job.InputFilePath
                ?? throw new InvalidOperationException(
                    "Job has neither a file path nor a source URL."
                );
            sourceInfo = AudioTagger.WithSourceUrl(
                AudioTagger.ReadFromFile(inputFile),
                job.SourceUrlOverride
            );
        }

        // ── Separation step — one driver run per preset ───────────────────────
        var presets = job.Presets;
        var format = FfmpegArgs.Extension(job.StemOutputFormat).ToUpperInvariant();
        var totalSteps = presets.Count + (job.ExtractDrums ? 1 : 0);

        // Weight each run by its model count so multi-model presets occupy proportionally
        // more of the progress bar. Guard against a degenerate zero-weight total.
        var totalModelWeight = Math.Max(
            1,
            presets.Sum(p => p.ModelCount) + (job.ExtractDrums ? 1 : 0)
        );
        int cumulativeModelWeight = 0;

        // Every stem is named from the source's title, shortened if a stem's name would be too long.
        var title = FileTitle.Fit(
            Path.GetFileNameWithoutExtension(inputFile),
            _paths.MaxTitleLengthIn(job.OutputDir)
        );

        for (int i = 0; i < presets.Count; i++)
        {
            var preset = presets[i];
            var runLabel = EffectiveLabel(preset);

            // Capture loop-local values for use inside the lambda.
            int runIndex = i;
            int runStartWeight = cumulativeModelWeight;

            progress?.Report(
                new JobUpdate
                {
                    Phase = "starting",
                    RunIndex = runIndex,
                    RunCount = totalSteps,
                    RunLabel = runLabel,
                    OverallPercent = (int)Math.Round(runStartWeight * 100.0 / totalModelWeight),
                }
            );

            // Per-run model tracking for within-preset percentage math.
            int currentModelIndex = 1;
            int currentModelCount = 1;
            var modelProgress = new ModelProgressAggregator(1);

            var driverProgress = new SynchronousProgress<JobProgress>(p =>
            {
                var phase = p as PhaseProgress;
                var tick = p as ProgressTick;
                var log = p as LogLine;
                var stem = p as StemWritten;

                if (phase is { Phase: JobPhase.LoadingModel })
                {
                    currentModelIndex = phase.ModelIndex ?? 1;
                    currentModelCount = phase.ModelCount ?? 1;
                    modelProgress = new ModelProgressAggregator(
                        ModelProgressAggregator.StreamsFor(phase.Model)
                    );
                }

                int overallPercent;
                if (tick is { Total: > 0 and var total, Current: { } cur })
                {
                    var withinModel = modelProgress.Add(cur, total, tick.Final == true);
                    var withinPreset =
                        ((currentModelIndex - 1) * 100 + withinModel) / currentModelCount;
                    // Cap at 99: some models (e.g. Demucs BagOfModels) reset the progress bar
                    // multiple times internally, so a 100% event does not mean the run is done.
                    // The pipeline snaps to 100% via run_complete once the driver call returns.
                    overallPercent = Math.Min(
                        99,
                        (int)
                            Math.Round(
                                (runStartWeight + withinPreset * preset.ModelCount / 100.0)
                                    * 100.0
                                    / totalModelWeight
                            )
                    );
                }
                else
                {
                    overallPercent = (int)Math.Round(runStartWeight * 100.0 / totalModelWeight);
                }

                progress?.Report(
                    new JobUpdate
                    {
                        Phase = p.UpdatePhase,
                        RunIndex = runIndex,
                        RunCount = totalSteps,
                        RunLabel = runLabel,
                        Model = phase?.Model,
                        ModelIndex = phase?.ModelIndex,
                        ModelCount = phase?.ModelCount,
                        Cached = phase?.Cached,
                        Stem = phase?.Stem,
                        ProgressCurrent = tick?.Current,
                        ProgressTotal = tick?.Total,
                        ProgressFinal = tick?.Final,
                        OutputPath = stem?.Path,
                        LogMessage = log?.Message,
                        LogLevel = log?.Level,
                        OverallPercent = overallPercent,
                    }
                );
            });

            var request = BuildRequest(preset, inputFile, job.OutputDir, format, title);
            var result = await _driver.RunAsync(request, driverProgress, ct);

            if (!result.Succeeded)
                throw new InvalidOperationException(result.ErrorMessage ?? "Separation failed");

            if (preset.Steps[0].KeepSet is { Count: > 0 } keepSet)
                CheckKeepSet(keepSet, result, preset);

            var runPaths = new List<string>();
            foreach (var o in result.Outputs)
            {
                // Rename each written stem to its job-unique clean (or templated) name. The driver
                // already wrote a name, but the job-scoped namer is the single authority for the
                // shared output directory: it applies the clean "title (stem)" default (or the
                // preset's template) and disambiguates names that collide with an earlier run.
                var finalPath = ApplyOutputName(namer, o, preset, title);
                runPaths.Add(finalPath);
                allOutputFiles.Add(finalPath);
                AudioTagger.ApplyToFile(finalPath, sourceInfo, preset.DisplayName, version);
            }

            cumulativeModelWeight += preset.ModelCount;

            progress?.Report(
                new JobUpdate
                {
                    Phase = "run_complete",
                    RunIndex = runIndex,
                    RunCount = totalSteps,
                    RunLabel = runLabel,
                    WrittenPaths = runPaths,
                    OverallPercent = (int)
                        Math.Round(cumulativeModelWeight * 100.0 / totalModelWeight),
                }
            );
        }

        // ── Drum extraction step ──────────────────────────────────────────────
        if (job.ExtractDrums)
        {
            int drumIndex = presets.Count;
            const string drumLabel = "Drums";
            // cumulativeModelWeight now equals the sum of all preset model counts.
            int drumStartWeight = cumulativeModelWeight;

            progress?.Report(
                new JobUpdate
                {
                    Phase = "starting",
                    RunIndex = drumIndex,
                    RunCount = totalSteps,
                    RunLabel = drumLabel,
                    OverallPercent = (int)Math.Round(drumStartWeight * 100.0 / totalModelWeight),
                }
            );

            // The cache is for a drum stem kept alongside preset stems. In a drums-only run the
            // stem is the whole result, so it goes beside the outputs whatever the setting says.
            var drumsOnly = presets.Count == 0;
            var drumsBesideOutputs =
                drumsOnly || _settings.DrumStemLocation == DrumStemLocation.WithStems;
            var drumOutDir = drumsBesideOutputs ? job.OutputDir : _paths.DrumCacheDirectory;

            Directory.CreateDirectory(drumOutDir);

            // Seeded before the drum run writes. When drums go beside the stems this is already
            // claimed from the job's output directory and does nothing; when they go to the drum
            // cache it stops a previous job's cached drums file from being overwritten.
            namer.Seed(drumOutDir);

            int drumModelIndex = 1;
            int drumModelCount = 1;
            var drumModelProgress = new ModelProgressAggregator(1);

            var drumProgress = new SynchronousProgress<JobProgress>(p =>
            {
                var phase = p as PhaseProgress;
                var tick = p as ProgressTick;
                var log = p as LogLine;
                var stem = p as StemWritten;

                if (phase is { Phase: JobPhase.LoadingModel })
                {
                    drumModelIndex = phase.ModelIndex ?? 1;
                    drumModelCount = phase.ModelCount ?? 1;
                    drumModelProgress = new ModelProgressAggregator(
                        ModelProgressAggregator.StreamsFor(phase.Model)
                    );
                }

                int overallPercent;
                if (tick is { Total: > 0 and var total, Current: { } cur })
                {
                    var withinModel = drumModelProgress.Add(cur, total, tick.Final == true);
                    var withinPreset = ((drumModelIndex - 1) * 100 + withinModel) / drumModelCount;
                    // Cap at 99 for the same reason as the preset loop (Demucs BagOfModels).
                    overallPercent = Math.Min(
                        99,
                        (int)
                            Math.Round(
                                (drumStartWeight + withinPreset / 100.0) * 100.0 / totalModelWeight
                            )
                    );
                }
                else
                {
                    overallPercent = (int)Math.Round(drumStartWeight * 100.0 / totalModelWeight);
                }

                progress?.Report(
                    new JobUpdate
                    {
                        Phase = p.UpdatePhase,
                        RunIndex = drumIndex,
                        RunCount = totalSteps,
                        RunLabel = drumLabel,
                        Model = phase?.Model,
                        ModelIndex = phase?.ModelIndex,
                        ModelCount = phase?.ModelCount,
                        Cached = phase?.Cached,
                        Stem = phase?.Stem,
                        ProgressCurrent = tick?.Current,
                        ProgressTotal = tick?.Total,
                        ProgressFinal = tick?.Final,
                        OutputPath = stem?.Path,
                        LogMessage = log?.Message,
                        LogLevel = log?.Level,
                        OverallPercent = overallPercent,
                    }
                );
            });

            var drumTitle = FileTitle.Fit(title, _paths.MaxTitleLengthIn(drumOutDir));
            var drumRequest = new JobRequest(
                inputFile,
                drumOutDir,
                format,
                PresetId: null,
                Models: [_settings.DrumExtractionModel],
                Algorithm: null,
                StemsToKeep: ["Drums"],
                Title: drumTitle
            );

            var drumResult = await _driver.RunAsync(drumRequest, drumProgress, ct);

            if (drumResult.Succeeded)
            {
                var drumStem = drumResult.Outputs.FirstOrDefault(o =>
                    o.Stem.Equals("Drums", StringComparison.OrdinalIgnoreCase)
                );

                // Delete all non-Drums files (htdemucs writes all 4 stems regardless of StemsToKeep).
                foreach (
                    var o in drumResult
                        .Outputs.Concat(drumResult.Discarded)
                        .Where(o => !o.Stem.Equals("Drums", StringComparison.OrdinalIgnoreCase))
                )
                    try
                    {
                        if (File.Exists(o.Path))
                            File.Delete(o.Path);
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Warning(
                            "job",
                            $"Could not delete unwanted drum stem {Path.GetFileName(o.Path)}: {ex.Message}"
                        );
                    }

                if (drumStem is not null)
                {
                    // Named through the same job-scoped namer as every preset stem. The drum step
                    // wants exactly the clean "title (Drums)" name a 4-stem preset also produces, so
                    // naming it independently meant the two could resolve to the same path and the
                    // drum step would overwrite the preset's own drums stem.
                    var drumPreset = Preset.DrumExtraction(_settings.DrumExtractionModel);
                    var renamedPath = ApplyOutputName(namer, drumStem, drumPreset, drumTitle);

                    AudioTagger.ApplyToFile(
                        renamedPath,
                        sourceInfo,
                        drumPreset.DisplayName,
                        version
                    );
                    if (drumsBesideOutputs)
                        allOutputFiles.Add(renamedPath);
                }
                else if (drumsOnly)
                    throw new InvalidOperationException(
                        $"{_settings.DrumExtractionModel} wrote no drum stem."
                    );
            }
            // Beside presets a failed drum stem is a missing extra; on its own it is the job failing.
            else if (drumsOnly)
                throw new InvalidOperationException(
                    drumResult.ErrorMessage ?? "Drum extraction failed"
                );
            else
            {
                AppLogger.Warning("job", $"Drum extraction failed: {drumResult.ErrorMessage}");
            }

            progress?.Report(
                new JobUpdate
                {
                    Phase = "run_complete",
                    RunIndex = drumIndex,
                    RunCount = totalSteps,
                    RunLabel = drumLabel,
                    OverallPercent = 100,
                }
            );
        }

        // ── Keep-source step ──────────────────────────────────────────────────
        if (job.KeepSourceFile && job.SourceUrl is not null)
        {
            progress?.Report(new JobUpdate { Phase = "keep_source", OverallPercent = 100 });

            var keptSource = await KeepSourceFileAsync(
                inputFile,
                job.StemOutputFormat,
                job.OutputDir,
                ct
            );
            if (keptSource is not null)
            {
                AudioTagger.ApplyToFile(keptSource, sourceInfo, presetDescriptor: null, version);
                allOutputFiles.Add(keptSource);
            }
        }

        return allOutputFiles;
    }

    /// <summary>
    /// Downloads the audio for a URL-sourced <paramref name="job"/> into its output directory
    /// in the requested format, applies metadata, provenance, and thumbnail tags, and returns
    /// the written file path. No separation is performed.
    ///
    /// Cancellation propagates as <see cref="OperationCanceledException"/>; download failures
    /// propagate as <see cref="InvalidOperationException"/> (or the underlying toolchain exception).
    /// </summary>
    public async Task<string> DownloadOnlyAsync(
        JobRecord job,
        IProgress<JobUpdate>? progress,
        CancellationToken ct
    )
    {
        var url = job.SourceUrl is { Length: > 0 } u
            ? u
            : throw new InvalidOperationException(
                "DownloadOnlyAsync requires a job with a source URL."
            );

        var version = _appInfo.FullVersion;

        progress?.Report(
            new JobUpdate
            {
                Phase = "downloading",
                OverallPercent = 0,
                RunIndex = 0,
                RunCount = 0,
            }
        );

        var log = new Progress<string>(_ => { }); // log lines go to AppLogger inside YouTubeAudioService

        // Resolve metadata + thumbnail, then stream directly to the output directory in the
        // requested format. Unlike the separation pipeline, there is no intermediate FLAC: the
        // download IS the deliverable, so it is written once in its final format.
        var meta = job.PreResolvedMeta ?? await ResolveAsync(url, log, progress, ct);

        // The thumbnail is fetched to a temp directory and embedded as cover art; the standalone
        // image file is not part of the deliverable, so it is removed after tagging rather than
        // left beside the audio in the output directory.
        var thumbTempDir = Path.Combine(Path.GetTempPath(), $"stemforge-dl-{Guid.NewGuid():N}");
        Directory.CreateDirectory(thumbTempDir);

        string audioPath;
        SourceTagInfo sourceInfo;
        try
        {
            var thumbPath = await _thumbnailFetcher.DownloadAsync(
                meta.ThumbnailUrl,
                thumbTempDir,
                ct
            );
            sourceInfo = AudioTagger.FromYtDlpMetadata(meta, thumbPath);

            audioPath = await _youTubeAudio.DownloadAsync(
                meta,
                job.StemOutputFormat,
                job.OutputDir,
                log,
                ct
            );
        }
        finally
        {
            try
            {
                Directory.Delete(thumbTempDir, recursive: true);
            }
            catch { }
        }

        // No preset descriptor: this is a verbatim source download, not a separation output.
        AudioTagger.ApplyToFile(audioPath, sourceInfo, presetDescriptor: null, version);

        progress?.Report(
            new JobUpdate
            {
                Phase = "run_complete",
                OverallPercent = 100,
                RunIndex = 0,
                RunCount = 0,
                WrittenPaths = [audioPath],
            }
        );

        return audioPath;
    }

    // ── Output naming ──────────────────────────────────────────────────────────

    /// <summary>
    /// Resolves the output name for one written stem and renames the file on disk to it, returning
    /// the final path. The name is the preset's template (when set) or the clean "title (stem)"
    /// default, reserved through the job-scoped <paramref name="namer"/> so a name already taken (by
    /// an earlier run in this job, or by a file an earlier job left in the directory) is given a
    /// deterministic " (n)" suffix instead of overwriting it.
    ///
    /// The move deliberately does not overwrite. The namer having handed out this name is the proof
    /// that nothing should be there, so a file at the destination means the two disagree, and losing
    /// audio the user already has is far worse than leaving a stem under the separator's own name.
    /// A failed rename releases the claim, so the name is not left blocked for a file that does not
    /// exist.
    /// </summary>
    internal static string ApplyOutputName(
        OutputNamer namer,
        JobOutput output,
        Preset preset,
        string title
    )
    {
        var dir = Path.GetDirectoryName(output.Path) ?? "";
        var ext = Path.GetExtension(output.Path);
        var baseName = namer.Reserve(dir, DesiredBaseName(preset, output.Stem, title));
        var finalPath = Path.Combine(dir, baseName + ext);

        if (!string.Equals(output.Path, finalPath, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                File.Move(output.Path, finalPath);
            }
            catch (Exception ex)
            {
                namer.Release(dir, baseName);
                AppLogger.Warning(
                    "job",
                    $"Could not rename {Path.GetFileName(output.Path)} → {baseName + ext}: {ex.Message}"
                );
                return output.Path;
            }
        }

        return finalPath;
    }

    /// <summary>
    /// The desired base name (no extension) for one stem, before collision disambiguation.
    ///
    /// User presets (single-model / custom ensemble) use the preset's optional template, falling back
    /// to the clean "title (stem)" default. Built-in presets keep their curated descriptive name for
    /// their <em>target</em> stem (e.g. "Title (Vocal - Balanced)") and the clean default for any
    /// residual stem, matching the convention the built-in catalog has always emitted.
    /// </summary>
    public static string DesiredBaseName(Preset preset, string stem, string title)
    {
        var name = BaseNameFor(preset, stem, title);
        if (name.Length <= MaxBaseNameLength || title.Length == 0)
            return name;

        // A template or catalog label can put more around the title than FileTitle's reserve
        // allows for, so the title is cut again to what is left beside it.
        var around = BaseNameFor(preset, stem, string.Empty).Length;
        var copies = Math.Max(1, (name.Length - around) / title.Length);

        return BaseNameFor(
            preset,
            stem,
            FileTitle.Fit(title, (MaxBaseNameLength - around) / copies)
        );
    }

    // What may follow a base name: a collision suffix " (99)", the extension, and Ableton's ".asd".
    private const int MaxBaseNameLength = FileTitle.MaxComponentLength - 14;

    private static string BaseNameFor(Preset preset, string stem, string title)
    {
        if (preset.Mode == SeparationMode.BuiltinPreset)
        {
            var targetStem = preset.Category == PresetCategory.Vocals ? "Vocals" : "Instrumental";
            if (stem.Equals(targetStem, StringComparison.OrdinalIgnoreCase))
                return $"{title} ({BuiltinTargetLabel(preset)})";
            return OutputNamer.CleanName(title, stem);
        }

        return OutputNamer.BuildName(preset.OutputNameTemplate, title, stem, preset.DisplayName);
    }

    /// <summary>The descriptive label a built-in preset stamps onto its target stem's file name.</summary>
    internal static string BuiltinTargetLabel(Preset preset) =>
        preset.Id == "karaoke"
            ? "Karaoke"
            : $"{(preset.Category == PresetCategory.Vocals ? "Vocal" : "Instrumental")} - {SanitizeLabel(preset.Label)}";

    // ── Keep set ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Throws when a keep set matched none of the stems written (the driver already deleted the rest,
    /// so the run would read as success with no files), and warns for each kept name that matched nothing.
    /// </summary>
    internal static void CheckKeepSet(
        IReadOnlyList<string> keepSet,
        JobResult result,
        Preset preset
    )
    {
        var written = result
            .Outputs.Concat(result.Discarded)
            .Select(output => output.Stem)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var wrote = written is [] ? "nothing" : string.Join(", ", written);

        if (result.Outputs.Count == 0)
            throw new InvalidOperationException(
                $"No stem matched the keep set ({string.Join(", ", keepSet)}); {preset.Label} wrote {wrote}."
            );

        foreach (
            var stem in keepSet.Where(kept =>
                !result.Outputs.Any(output =>
                    output.Stem.Equals(kept, StringComparison.OrdinalIgnoreCase)
                )
            )
        )
            AppLogger.Warning(
                "job",
                $"Kept stem '{stem}' matched nothing; {preset.Label} wrote {wrote}."
            );
    }

    // ── Request builder ───────────────────────────────────────────────────────

    internal static JobRequest BuildRequest(
        Preset preset,
        string audioPath,
        string outputDir,
        string format,
        string? title = null
    )
    {
        title ??= Path.GetFileNameWithoutExtension(audioPath);

        return preset.Mode switch
        {
            SeparationMode.SingleModel => new JobRequest(
                audioPath,
                outputDir,
                format,
                PresetId: null,
                Models:
                [
                    preset.PrimaryModel
                        ?? throw new InvalidOperationException(
                            $"Preset '{preset.Id}' has no PrimaryModel"
                        ),
                ],
                Algorithm: null,
                StemsToKeep: preset.Steps[0].KeepSet,
                Title: title
            ),

            SeparationMode.CustomEnsemble => new JobRequest(
                audioPath,
                outputDir,
                format,
                PresetId: null,
                Models:
                [
                    preset.PrimaryModel
                        ?? throw new InvalidOperationException(
                            $"Preset '{preset.Id}' has no PrimaryModel"
                        ),
                    .. preset.ExtraModels ?? [],
                ],
                Algorithm: preset.EnsembleAlgorithm ?? "avg_wave",
                StemsToKeep: preset.Steps[0].KeepSet,
                Title: title
            ),

            _ => new JobRequest( // BuiltinPreset
                audioPath,
                outputDir,
                format,
                PresetId: preset.Id,
                Models: null,
                Algorithm: null,
                CustomOutputNames: BuildPresetOutputNames(preset, title),
                Title: title
            ),
        };
    }

    internal static Dictionary<string, string> BuildPresetOutputNames(Preset preset, string title)
    {
        var stemKey = preset.Category == PresetCategory.Vocals ? "Vocals" : "Instrumental";
        return new Dictionary<string, string>
        {
            [stemKey] = $"{title} ({BuiltinTargetLabel(preset)})",
        };
    }

    internal static string EffectiveLabel(Preset preset) =>
        preset.Mode == SeparationMode.BuiltinPreset
            ? $"{CategoryName(preset.Category)} {preset.Label}"
            : preset.Label;

    internal static string CategoryName(PresetCategory category) =>
        category switch
        {
            PresetCategory.Vocals => "Vocals",
            PresetCategory.Instrumentals => "Instrumental",
            PresetCategory.Drums => "Drums",
            PresetCategory.Bass => "Bass",
            PresetCategory.Guitar => "Guitar",
            PresetCategory.Piano => "Piano",
            _ => category.ToString(),
        };

    internal static string SanitizeLabel(string label) =>
        string.Concat(label.Select(c => PortableFileName.InvalidChars.Contains(c) ? '-' : c))
            .Trim();

    // ── Keep-source helper ────────────────────────────────────────────────────

    private async Task<string?> KeepSourceFileAsync(
        string sourceFlac,
        AudioFormat format,
        string outputDir,
        CancellationToken ct
    )
    {
        try
        {
            Directory.CreateDirectory(outputDir);
            var baseName = FileTitle.Fit(
                Path.GetFileNameWithoutExtension(sourceFlac),
                _paths.MaxTitleLengthIn(outputDir)
            );
            var dest = Path.Combine(outputDir, $"{baseName}.{FfmpegArgs.Extension(format)}");

            if (format == AudioFormat.Flac)
            {
                File.Copy(sourceFlac, dest, overwrite: true);
            }
            else
            {
                var args = new List<string>();
                args.AddRange(FfmpegArgs.Baseline);
                args.AddRange(["-i", sourceFlac]);
                args.AddRange(FfmpegArgs.Codec(format));
                args.Add(dest);
                await _runner.RunCheckedAsync(_paths.Ffmpeg, args, logRawLines: false, ct: ct);
            }

            return dest;
        }
        catch (Exception ex)
        {
            AppLogger.Warning("job", $"Failed to keep source file: {ex.Message}");
            return null;
        }
    }

    // ── Download helper ───────────────────────────────────────────────────────

    private async Task<(string AudioPath, SourceTagInfo SourceInfo)> DownloadAudioAsync(
        string url,
        string dlDir,
        IProgress<string> log,
        IProgress<JobUpdate>? progress,
        CancellationToken ct,
        YtDlpMetadata? preResolved = null
    )
    {
        var meta = preResolved ?? await ResolveAsync(url, log, progress, ct);
        var thumbPath = await _thumbnailFetcher.DownloadAsync(meta.ThumbnailUrl, dlDir, ct);
        var sourceInfo = AudioTagger.FromYtDlpMetadata(meta, thumbPath);
        var audioPath = await _youTubeAudio.DownloadAsync(meta, AudioFormat.Flac, dlDir, log, ct);
        return (audioPath, sourceInfo);
    }

    /// <summary>
    /// Resolves a job's URL and reports the name its source will be given, so a job queued before
    /// its URL was resolved stops showing the URL as soon as the name is known (ADR 0014).
    /// </summary>
    private async Task<YtDlpMetadata> ResolveAsync(
        string url,
        IProgress<string> log,
        IProgress<JobUpdate>? progress,
        CancellationToken ct
    )
    {
        var meta = await _youTubeAudio.ResolveAsync(
            YtUrlHelper.TryNormalize(url, out var normalized) ? normalized : url,
            _settings,
            log,
            ct
        );
        progress?.Report(new JobUpdate { Phase = "resolved", SourceName = meta.BaseName });

        return meta;
    }
}
