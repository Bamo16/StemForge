using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StemForge.Services;

namespace StemForge.ViewModels;

public enum SeparateMode
{
    BuiltIn,
    MyPresets,
}

public partial class SeparateViewModel : PageViewModelBase
{
    public override string Title => "Separate";

    public ObservableCollection<PresetCategoryGroup> Categories { get; }

    [ObservableProperty]
    public partial SeparateMode Mode { get; set; } = SeparateMode.BuiltIn;

    public bool IsBuiltInMode => Mode == SeparateMode.BuiltIn;
    public bool IsMyPresetsMode => Mode == SeparateMode.MyPresets;

    [ObservableProperty]
    public partial string? InputFilePath { get; set; }

    public bool HasInputFile => !string.IsNullOrWhiteSpace(InputFilePath);
    public string InputFileName =>
        string.IsNullOrWhiteSpace(InputFilePath) ? string.Empty : Path.GetFileName(InputFilePath);

    [ObservableProperty]
    public partial string UrlInput { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string OutputPath { get; set; } = "~/Music/Stems";

    [ObservableProperty]
    public partial int SelectedCount { get; set; }

    private int _selectedModelCount;

    /// <summary>What the run as set up now would write; drives the footer and whether Run is enabled.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RunWritesTip))]
    public partial RunSummary Summary { get; set; } =
        new(0, 0, DrumStemTicked: false, SourceTicked: false, RunInput.None, CanSeparate: false);

    private RunInput CurrentInput =>
        !string.IsNullOrWhiteSpace(UrlInput) ? RunInput.Url
        : HasInputFile ? RunInput.File
        : RunInput.None;

    public bool IsDrumStemEnabled => _toolState.IsAudioSeparatorAvailable;

    public bool IsSourceAudioEnabled => CurrentInput is not RunInput.File;

    public string DrumStemTip =>
        IsDrumStemEnabled
            ? $"Writes a drum-only stem with the drum model set in Settings ({Path.GetFileNameWithoutExtension(_settings.DrumExtractionModel)}). "
                + "Works on its own, no preset needed. Handy as a transient reference for warp markers."
            : "Needs audio-separator. Re-run the setup wizard to install it.";

    public string SourceAudioTip =>
        IsSourceAudioEnabled
            ? "Saves the downloaded audio, in the format chosen beside it. On its own, this just fetches the track, with no separation."
            : "Only for URL inputs: a local file is already the source.";

    /// <summary>The files this run will create, named the way the pipeline will name them.</summary>
    public string? RunWritesTip
    {
        get
        {
            if (!Summary.HasOutput)
                return null;

            var ext = FfmpegArgs.Extension(StemOutputFormat);
            var outputDir = ExpandPath(OutputPath);
            var title = CurrentInput switch
            {
                RunInput.Url when _cachedUrlMeta is { } meta => FileTitle.Fit(
                    meta.BaseName,
                    _paths.MaxTitleLengthIn(outputDir)
                ),
                RunInput.File when InputFilePath is { } file => FileTitle.Fit(
                    Path.GetFileNameWithoutExtension(file),
                    _paths.MaxTitleLengthIn(outputDir)
                ),
                _ => "{title}",
            };

            var lines = new List<string>();
            if (Summary.Source)
                lines.Add($"Source audio: {title}.{ext}{SourceFormatNote(ext)}");
            if (Summary.Drums)
                lines.Add(
                    $"Drum stem: {OutputNamer.CleanName(title, "Drums")}.{ext}, with \" (2)\" added if the name is taken"
                );
            if (Summary.Presets > 0)
                foreach (var preset in SelectedPresets())
                    lines.Add($"{preset.Label}: {PresetStemName(preset, title)}.{ext}");

            lines.Add($"to {outputDir}");
            return string.Join('\n', lines);
        }
    }

    // " (AAC LC 258 kb/s, written as FLAC)", from the chips for whichever format will be fetched.
    private string SourceFormatNote(string ext) =>
        (UrlCodec, UrlBitrate) switch
        {
            ({ } codec, { } kbps) => $" ({codec} {kbps}, written as {ext.ToUpperInvariant()})",
            ({ } codec, null) => $" ({codec}, written as {ext.ToUpperInvariant()})",
            _ => string.Empty,
        };

    // A built-in preset's file is named for its target stem; any other preset names each stem.
    private static string PresetStemName(Preset preset, string title) =>
        preset switch
        {
            { Mode: SeparationMode.BuiltinPreset, Category: PresetCategory.Vocals } =>
                SeparationPipeline.DesiredBaseName(preset, "Vocals", title),
            { Mode: SeparationMode.BuiltinPreset } => SeparationPipeline.DesiredBaseName(
                preset,
                "Instrumental",
                title
            ),
            _ => SeparationPipeline.DesiredBaseName(preset, "{stem}", title),
        };

    private void RefreshSummary()
    {
        Summary = new RunSummary(
            SelectedCount,
            _selectedModelCount,
            ExtractDrums,
            KeepSourceFile,
            CurrentInput,
            _toolState.IsAudioSeparatorAvailable
        );
        OnPropertyChanged(nameof(IsDrumStemEnabled));
        OnPropertyChanged(nameof(IsSourceAudioEnabled));
        OnPropertyChanged(nameof(DrumStemTip));
        OnPropertyChanged(nameof(SourceAudioTip));
        NotifyCanRunChanged();
    }

    private readonly JobQueueService _queue;
    private readonly AppSettings _settings;
    private readonly UserPresetService _userPresets;
    private readonly ToolStateService _toolState;
    private readonly AppPaths _paths;
    private readonly YouTubeAudioService _ytAudio;
    private readonly PresetCatalogService _presetCatalog;
    private CancellationTokenSource? _urlCheckCts;
    private YtDlpMetadata? _cachedUrlMeta;

    public event Action? NavigateToQueueRequested;
    public event Action? ShowWizardRequested;

    [ObservableProperty]
    public partial bool IsUrlInputEnabled { get; set; }

    [ObservableProperty]
    public partial bool IsLocalInputEnabled { get; set; }

    /// <summary>
    /// Tracks whether the user has gone through the setup wizard (successfully or by
    /// dismissal). While false, the blocked-input red overlays on the drop zone and URL
    /// field are suppressed — the user is already in the wizard flow, no need to nag
    /// them about missing tools they're about to install.
    /// </summary>
    [ObservableProperty]
    public partial bool HasCompletedSetup { get; set; }

    public bool ShowLocalBlockedMessage => HasCompletedSetup && !IsLocalInputEnabled;
    public bool ShowUrlBlockedMessage => HasCompletedSetup && !IsUrlInputEnabled;

    partial void OnHasCompletedSetupChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowLocalBlockedMessage));
        OnPropertyChanged(nameof(ShowUrlBlockedMessage));
    }

    partial void OnIsLocalInputEnabledChanged(bool value) =>
        OnPropertyChanged(nameof(ShowLocalBlockedMessage));

    public string LocalInputBlockedMessage =>
        BuildBlockedMessage(LocalRequiredTools, "local files");

    public string UrlInputBlockedMessage => BuildBlockedMessage(UrlRequiredTools, "URL downloads");

    private IReadOnlyList<string> LocalRequiredTools
    {
        get
        {
            var missing = new List<string>(2);
            if (!_toolState.IsAudioSeparatorAvailable)
                missing.Add("audio-separator");
            if (!_toolState.IsFfmpegAvailable)
                missing.Add("ffmpeg");
            return missing;
        }
    }

    private IReadOnlyList<string> UrlRequiredTools
    {
        get
        {
            // No audio-separator here: a source-only run needs only yt-dlp and ffmpeg.
            var missing = new List<string>(2);
            if (!_toolState.IsFfmpegAvailable)
                missing.Add("ffmpeg");
            if (!_toolState.IsYtdlpAvailable)
                missing.Add("yt-dlp");
            return missing;
        }
    }

    private static string BuildBlockedMessage(IReadOnlyList<string> missing, string featureLabel)
    {
        if (missing.Count == 0)
            return string.Empty;
        var list = missing.Count switch
        {
            1 => missing[0],
            2 => $"{missing[0]} and {missing[1]}",
            _ => $"{string.Join(", ", missing.Take(missing.Count - 1))}, and {missing[^1]}",
        };
        return $"Install {list} to enable {featureLabel}.";
    }

    [RelayCommand]
    private void ShowWizard() => ShowWizardRequested?.Invoke();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUrlTitle))]
    [NotifyPropertyChangedFor(nameof(ShowUrlFormatRow))]
    public partial string? UrlTitle { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUrlCodec))]
    public partial string? UrlCodec { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUrlBitrate))]
    public partial string? UrlBitrate { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUrlDuration))]
    public partial string? UrlDuration { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUrlSampleRate))]
    public partial string? UrlSampleRate { get; set; }

    public bool HasUrlTitle => UrlTitle is not null;
    public bool HasUrlCodec => UrlCodec is not null;
    public bool HasUrlBitrate => UrlBitrate is not null;
    public bool HasUrlDuration => UrlDuration is not null;
    public bool HasUrlSampleRate => UrlSampleRate is not null;

    /// <summary>
    /// How the resolved URL compares against the user's premium expectation. Lives on the chips
    /// row rather than the format-picker toggle because that toggle is hidden whenever the
    /// candidate list is thin, which is exactly the case worth reporting. See ADR 0013.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPremiumFormat))]
    [NotifyPropertyChangedFor(nameof(HasNoPremiumAudio))]
    [NotifyPropertyChangedFor(nameof(HasNoPremiumLadder))]
    [NotifyPropertyChangedFor(nameof(HasAccountNotPremium))]
    [NotifyPropertyChangedFor(nameof(HasNotSignedIn))]
    [NotifyPropertyChangedFor(nameof(HasUnconfirmedPremium))]
    [NotifyPropertyChangedFor(nameof(HasPremiumNotSelected))]
    [NotifyPropertyChangedFor(nameof(PremiumAdvisoryMessage))]
    [NotifyPropertyChangedFor(nameof(HasPremiumAdvisory))]
    public partial PremiumStatus UrlPremiumStatus { get; set; }

    public bool HasPremiumFormat => UrlPremiumStatus is PremiumStatus.Premium;
    public bool HasNoPremiumAudio => UrlPremiumStatus is PremiumStatus.SourceHasNoPremiumAudio;
    public bool HasNoPremiumLadder => UrlPremiumStatus is PremiumStatus.NoPremiumLadder;
    public bool HasAccountNotPremium => UrlPremiumStatus is PremiumStatus.AccountNotPremium;
    public bool HasNotSignedIn => UrlPremiumStatus is PremiumStatus.NotSignedIn;
    public bool HasUnconfirmedPremium => UrlPremiumStatus is PremiumStatus.Unconfirmed;
    public bool HasPremiumNotSelected => UrlPremiumStatus is PremiumStatus.PremiumNotSelected;

    /// <summary>
    /// Hover-help for whichever premium chip is showing. One message rather than one per chip,
    /// since the states are mutually exclusive; the ⓘ affordance that carries it is likewise a
    /// single icon (see ADR 0001 for why the tooltip does not hang off the chip itself).
    /// </summary>
    public string? PremiumAdvisoryMessage => PremiumExpectation.AdvisoryFor(UrlPremiumStatus);
    public bool HasPremiumAdvisory => PremiumAdvisoryMessage is not null;

    // ── Local-file resolved metadata ──────────────────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLocalCodec))]
    [NotifyPropertyChangedFor(nameof(ShowLocalChips))]
    public partial string? LocalCodec { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLocalBitrate))]
    [NotifyPropertyChangedFor(nameof(ShowLocalChips))]
    public partial string? LocalBitrate { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLocalSampleRate))]
    [NotifyPropertyChangedFor(nameof(ShowLocalChips))]
    public partial string? LocalSampleRate { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLocalDuration))]
    [NotifyPropertyChangedFor(nameof(ShowLocalChips))]
    public partial string? LocalDuration { get; set; }

    public bool HasLocalCodec => LocalCodec is not null;
    public bool HasLocalBitrate => LocalBitrate is not null;
    public bool HasLocalSampleRate => LocalSampleRate is not null;
    public bool HasLocalDuration => LocalDuration is not null;

    public bool ShowLocalChips =>
        HasInputFile
        && (HasLocalCodec || HasLocalBitrate || HasLocalSampleRate || HasLocalDuration);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowUrlFormatRow))]
    public partial bool IsCheckingUrl { get; set; }

    [ObservableProperty]
    public partial double SpinnerAngle { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUrlFetchError))]
    [NotifyPropertyChangedFor(nameof(ShowUrlFormatRow))]
    public partial string? UrlFetchError { get; set; }

    /// <summary>A broken cookie source seen during the resolve, shown beside the chips (#76).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUrlCookieWarning))]
    public partial string? UrlCookieWarning { get; set; }

    public bool HasUrlCookieWarning => UrlCookieWarning is not null;

    public bool HasUrlFetchError => UrlFetchError is not null;

    public bool ShowUrlFormatRow =>
        IsUrlInputEnabled && (IsCheckingUrl || UrlTitle is not null || HasUrlFetchError);

    [ObservableProperty]
    public partial AudioFormat StemOutputFormat { get; set; } = AudioFormat.Flac;

    [ObservableProperty]
    public partial bool KeepSourceFile { get; set; }

    [ObservableProperty]
    public partial bool ExtractDrums { get; set; }

    partial void OnStemOutputFormatChanged(AudioFormat value) =>
        OnPropertyChanged(nameof(RunWritesTip));

    partial void OnKeepSourceFileChanged(bool value)
    {
        RefreshSummary();
        if (_settings.KeepSourceFile == value)
            return;
        _settings.KeepSourceFile = value;
        _ = _settings.SaveAsync();
    }

    partial void OnExtractDrumsChanged(bool value) => RefreshSummary();

    public IReadOnlyList<AudioFormat> AudioFormatOptions { get; } =
    [AudioFormat.Flac, AudioFormat.Wav, AudioFormat.Mp3];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUrlInputError))]
    public partial string? UrlInputError { get; set; }

    public bool HasUrlInputError => UrlInputError is not null;

    // ── Format picker ─────────────────────────────────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFormatPicker))]
    [NotifyPropertyChangedFor(nameof(FormatPickerToggleLabel))]
    public partial bool IsFormatPickerOpen { get; set; }

    // One candidate still gets a picker: a thin format list is the moment a user most wants to
    // see what they are about to download, so hiding the affordance there is backwards.
    public bool HasFormatPicker => FormatPickerItems.Count >= 1;
    public bool ShowFormatPicker => IsFormatPickerOpen && HasFormatPicker;
    public string FormatPickerToggleLabel =>
        $"{(IsFormatPickerOpen ? "▴" : "▾")} Format options ({FormatPickerItems.Count} available)";

    public ObservableCollection<FormatPickerItem> FormatPickerItems { get; } = [];

    private YtDlpFormat? _selectedFormatOverride;

    [RelayCommand]
    private void ToggleFormatPicker() => IsFormatPickerOpen = !IsFormatPickerOpen;

    [RelayCommand]
    private void SelectFormat(FormatPickerItem item)
    {
        _selectedFormatOverride = item.IsAutoRecommended ? null : item.Format;
        foreach (var f in FormatPickerItems)
            f.IsSelected = f == item;

        // Update chips to reflect the active format
        if (_selectedFormatOverride is { } ov)
        {
            if (ov.AudioCodec is { Length: > 0 } codec && codec != "none")
                UrlCodec = AudioFormatInfo.PrettyCodec(codec);
            var kbps = ov.AverageAudioBitrate ?? ov.AverageTotalBitrate;
            if (kbps.HasValue)
                UrlBitrate = $"{kbps.Value:F0} kb/s";
            UrlSampleRate = ov.AudioSampleRate is { } hz ? $"{hz / 1000.0:F1} kHz" : null;
        }
        else if (_cachedUrlMeta is { } auto)
        {
            UrlCodec =
                auto.SourceCodec is { Length: > 0 } c && c != "none"
                    ? AudioFormatInfo.PrettyCodec(c)
                    : null;
            UrlBitrate = auto.SourceBitrateKbps is { } k ? $"{k:F0} kb/s" : null;
            UrlSampleRate = auto.AudioFormats?.FirstOrDefault(f => f.FormatId == auto.FormatId)
                is { AudioSampleRate: { } autoHz }
                ? $"{autoHz / 1000.0:F1} kHz"
                : null;
        }

        // The premium verdict is about the format being fetched, so it has to be recomputed here
        // too. Leaving it on the resolve-time value showed a Premium wordmark next to a format that
        // is not premium, or an advisory explaining an absent ladder while one is on offer.
        RefreshPremiumStatus();

        IsFormatPickerOpen = false;
    }

    /// <summary>
    /// Re-evaluates the premium verdict for whichever format is currently active: the manual
    /// override when the user picked one, otherwise resolution's own choice.
    /// </summary>
    private void RefreshPremiumStatus()
    {
        if (_cachedUrlMeta is not { } meta)
            return;

        var status = PremiumExpectation.Evaluate(
            meta,
            PremiumExpectation.IsHeldBy(_settings),
            _selectedFormatOverride?.FormatId
        );

        // The unreadable cookie source already has its own chip (HasUrlCookieWarning, #76); a
        // second premium chip would say it twice.
        UrlPremiumStatus =
            status is PremiumStatus.CookiesUnreadable ? PremiumStatus.NotApplicable : status;
    }

    public bool CanStartRun =>
        Summary.HasOutput
        && (
            !string.IsNullOrWhiteSpace(InputFilePath)
            || (IsUrlInputEnabled && _cachedUrlMeta is not null)
        );

    // ── User presets ──────────────────────────────────────────────────────────

    public ObservableCollection<PresetItemViewModel> UserPresetItems { get; } = [];
    public bool HasUserPresets => UserPresetItems.Count > 0;

    public SeparateViewModel(
        JobQueueService queue,
        AppSettings settings,
        UserPresetService userPresets,
        ToolStateService toolState,
        AppPaths paths,
        YouTubeAudioService ytAudio,
        PresetCatalogService presetCatalog
    )
    {
        _queue = queue;
        _settings = settings;
        _ytAudio = ytAudio;
        _userPresets = userPresets;
        _toolState = toolState;
        _paths = paths;
        _presetCatalog = presetCatalog;
        OutputPath = paths.OutputDirectory;
        StemOutputFormat = settings.DefaultAudioFormat;
        KeepSourceFile = settings.KeepSourceFile;
        IsUrlInputEnabled = _toolState.CanDownloadFromUrl;
        IsLocalInputEnabled = _toolState.IsAudioSeparatorAvailable && _toolState.IsFfmpegAvailable;
        HasCompletedSetup = _settings.FirstRunComplete;
        _toolState.PropertyChanged += (_, _) =>
        {
            IsUrlInputEnabled = _toolState.CanDownloadFromUrl;
            IsLocalInputEnabled =
                _toolState.IsAudioSeparatorAvailable && _toolState.IsFfmpegAvailable;
            // Computed message properties depend on the same backing state — re-raise so
            // bindings re-evaluate the text and visibility flags.
            OnPropertyChanged(nameof(LocalInputBlockedMessage));
            OnPropertyChanged(nameof(UrlInputBlockedMessage));
            RefreshSummary();
        };
        Categories = [.. BuildGroups(PresetCatalog.BuiltIn)];
        _ = LoadBuiltInPresetsAsync();

        foreach (var g in Categories)
        foreach (var item in g.Items)
            item.PropertyChanged += OnItemPropertyChanged;

        foreach (var p in _userPresets.Presets)
            AddUserPresetItem(p);

        _userPresets.Presets.CollectionChanged += OnUserPresetsCollectionChanged;
    }

    private void AddUserPresetItem(Preset p)
    {
        var vm = new PresetItemViewModel(p);
        vm.PropertyChanged += OnItemPropertyChanged;
        UserPresetItems.Add(vm);
    }

    private void OnUserPresetsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                foreach (Preset p in e.NewItems!)
                    AddUserPresetItem(p);
                break;
            case NotifyCollectionChangedAction.Remove:
                foreach (Preset p in e.OldItems!)
                {
                    var vm = UserPresetItems.FirstOrDefault(i => i.Id == p.Id);
                    if (vm is not null)
                    {
                        vm.PropertyChanged -= OnItemPropertyChanged;
                        UserPresetItems.Remove(vm);
                    }
                }
                break;
            default:
                foreach (var vm in UserPresetItems)
                    vm.PropertyChanged -= OnItemPropertyChanged;
                UserPresetItems.Clear();
                foreach (var p in _userPresets.Presets)
                    AddUserPresetItem(p);
                break;
        }
        OnPropertyChanged(nameof(HasUserPresets));
        RecomputeSelectedCount();
    }

    [RelayCommand]
    private void RemoveUserPreset(PresetItemViewModel item)
    {
        _userPresets.Remove(item.Id);
    }

    // ── Preset building ───────────────────────────────────────────────────────

    /// <summary>
    /// Resolves the live built-in preset catalog via the torch-free <c>list_presets.py</c> one-shot
    /// and refreshes the category list once it returns. The constructor seeds the list with the
    /// static fallback so the UI is populated immediately; this upgrades it without waiting on the
    /// long-lived separator driver to start.
    /// </summary>
    private async Task LoadBuiltInPresetsAsync()
    {
        try
        {
            var presets = await _presetCatalog.ListPresetsAsync();
            if (presets.Count > 0)
                Dispatcher.UIThread.Post(() => RefreshBuiltInCategories(presets));
        }
        catch (Exception ex)
        {
            AppLogger.Warning("SeparateVM", $"Failed to load built-in presets: {ex.Message}");
        }
    }

    /// <summary>
    /// Re-reads the live catalog after setup installs the toolchain. On a first run the constructor's
    /// attempt happens before there is anything to run it with, and nothing else would ever ask
    /// again, so the session would stay on the static fallback until the app was restarted.
    /// </summary>
    public void ReloadBuiltInPresets() => _ = LoadBuiltInPresetsAsync();

    private void RefreshBuiltInCategories(IReadOnlyList<Preset> presets)
    {
        // Preserve selection for any presets that are still present after the refresh.
        var selectedIds = Categories
            .SelectMany(g => g.Items)
            .Where(i => i.IsSelected)
            .Select(i => i.Id)
            .ToHashSet();

        foreach (var g in Categories)
        foreach (var item in g.Items)
            item.PropertyChanged -= OnItemPropertyChanged;

        Categories.Clear();
        foreach (var group in BuildGroups(presets))
        {
            foreach (var item in group.Items)
            {
                if (selectedIds.Contains(item.Id))
                    item.IsSelected = true;
                item.PropertyChanged += OnItemPropertyChanged;
            }
            Categories.Add(group);
        }

        RecomputeSelectedCount();
    }

    private static IEnumerable<PresetCategoryGroup> BuildGroups(IReadOnlyList<Preset> presets)
    {
        var app = Application.Current!;
        IBrush Brush(string key)
        {
            if (
                app.Resources.TryGetResource(key, app.ActualThemeVariant, out var value)
                && value is IBrush b
            )
                return b;
            return Brushes.Transparent;
        }

        var byCategory = presets
            .GroupBy(p => p.Category)
            .ToDictionary(g => g.Key, g => g.Select(p => new PresetItemViewModel(p)));

        foreach (
            var category in new[]
            {
                PresetCategory.Vocals,
                PresetCategory.Instrumentals,
                PresetCategory.Other,
            }
        )
        {
            if (!byCategory.TryGetValue(category, out var items))
                continue;
            var brush = category switch
            {
                PresetCategory.Vocals => Brush("CategoryVocalsBrush"),
                PresetCategory.Instrumentals => Brush("CategoryInstrumentalsBrush"),
                PresetCategory.Other => Brush("CategoryOtherBrush"),
                _ => Brush("TextSecondaryBrush"),
            };
            yield return new PresetCategoryGroup(category, brush, items);
        }
    }

    // ── Property notifications ────────────────────────────────────────────────

    private void OnItemPropertyChanged(
        object? sender,
        System.ComponentModel.PropertyChangedEventArgs e
    )
    {
        if (e.PropertyName == nameof(PresetItemViewModel.IsSelected))
            RecomputeSelectedCount();
    }

    private void RecomputeSelectedCount()
    {
        var selected = SelectedPresets();
        _selectedModelCount = selected.Sum(preset => preset.ModelCount);
        SelectedCount = selected.Count;
        RefreshSummary();
    }

    partial void OnInputFilePathChanged(string? value)
    {
        OnPropertyChanged(nameof(HasInputFile));
        OnPropertyChanged(nameof(InputFileName));
        RefreshSummary();

        if (value is not null)
        {
            var (codec, bitrate, sampleRate, duration) = AudioTagger.ReadAudioProperties(value);
            LocalCodec = codec;
            LocalBitrate = bitrate;
            LocalSampleRate = sampleRate;
            LocalDuration = duration;
        }
        else
        {
            LocalCodec = null;
            LocalBitrate = null;
            LocalSampleRate = null;
            LocalDuration = null;
        }

        OnPropertyChanged(nameof(ShowLocalChips));
    }

    [RelayCommand]
    private void ClearInput()
    {
        InputFilePath = null;
    }

    partial void OnUrlInputChanged(string value)
    {
        RefreshSummary();

        _urlCheckCts?.Cancel();
        _urlCheckCts = null;
        ClearUrlMetadata();
        IsCheckingUrl = false;

        // Clear the error whenever the field changes to empty or a valid URL.
        if (string.IsNullOrWhiteSpace(value) || YtUrlHelper.TryNormalize(value, out _))
            UrlInputError = null;

        if (!IsUrlInputEnabled || string.IsNullOrWhiteSpace(value))
            return;

        // Only spawn yt-dlp for recognisable URLs/video IDs.
        if (!YtUrlHelper.TryNormalize(value, out var normalized))
            return;

        var cts = new CancellationTokenSource();
        _urlCheckCts = cts;
        _ = FetchUrlFormatAsync(normalized, cts);
    }

    private DispatcherTimer? _spinnerTimer;

    partial void OnIsCheckingUrlChanged(bool value)
    {
        if (value)
        {
            SpinnerAngle = 0;
            _spinnerTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _spinnerTimer.Tick += (_, _) => SpinnerAngle = (SpinnerAngle + 7.68) % 360;
            _spinnerTimer.Start();
        }
        else
        {
            _spinnerTimer?.Stop();
            _spinnerTimer = null;
        }
    }

    [RelayCommand]
    private void RetryFetch()
    {
        if (!IsUrlInputEnabled || !YtUrlHelper.TryNormalize(UrlInput, out var normalized))
            return;
        _urlCheckCts?.Cancel();
        var cts = new CancellationTokenSource();
        _urlCheckCts = cts;
        ClearUrlMetadata();
        _ = FetchUrlFormatAsync(normalized, cts, skipDelay: true);
    }

    private void NotifyCanRunChanged()
    {
        OnPropertyChanged(nameof(CanStartRun));
        OnPropertyChanged(nameof(RunWritesTip));
        RunCommand.NotifyCanExecuteChanged();
        AddToQueueCommand.NotifyCanExecuteChanged();
    }

    private void ClearUrlMetadata()
    {
        _cachedUrlMeta = null;
        _selectedFormatOverride = null;
        UrlTitle = null;
        UrlCodec = null;
        UrlBitrate = null;
        UrlSampleRate = null;
        UrlDuration = null;
        UrlFetchError = null;
        UrlCookieWarning = null;
        UrlPremiumStatus = PremiumStatus.NotApplicable;
        FormatPickerItems.Clear();
        IsFormatPickerOpen = false;
        OnPropertyChanged(nameof(HasFormatPicker));
        OnPropertyChanged(nameof(ShowFormatPicker));
        NotifyCanRunChanged();
    }

    private async Task FetchUrlFormatAsync(
        string normalizedUrl,
        CancellationTokenSource cts,
        bool skipDelay = false
    )
    {
        // True only while this fetch is still the active one. A user edit replaces _urlCheckCts
        // with a newer source — any UI mutations after that point belong to the new fetch.
        bool IsActive() => ReferenceEquals(_urlCheckCts, cts);

        IsCheckingUrl = true;
        var ct = cts.Token;
        try
        {
            if (!skipDelay)
                await Task.Delay(800, ct);

            var preview = await _ytAudio.PreviewAudioFormatAsync(normalizedUrl, _settings, ct);
            var meta = preview.Meta;

            // If a newer fetch has taken over, drop this result on the floor.
            if (!IsActive())
                return;

            if (meta is null)
            {
                if (!ct.IsCancellationRequested)
                    UrlFetchError = preview.Message ?? "Couldn't resolve format — check the URL";
                return;
            }

            _cachedUrlMeta = meta;
            _selectedFormatOverride = null;
            NotifyCanRunChanged();

            UrlTitle = meta.DisplayTitle;
            RefreshPremiumStatus();
            UrlCookieWarning = meta.CookieWarnings is { Count: > 0 } warnings
                ? string.Join(" ", warnings)
                : null;
            if (meta.SourceCodec is { Length: > 0 } codec && codec != "none")
                UrlCodec = AudioFormatInfo.PrettyCodec(codec);
            if (meta.SourceBitrateKbps is { } kbps)
                UrlBitrate = $"{kbps:F0} kb/s";
            if (
                meta.AudioFormats?.FirstOrDefault(f => f.FormatId == meta.FormatId) is
                { AudioSampleRate: { } hz }
            )
                UrlSampleRate = $"{hz / 1000.0:F1} kHz";
            if (meta.DurationSeconds is { } dur)
            {
                var ts = TimeSpan.FromSeconds(dur);
                UrlDuration =
                    ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"m\:ss");
            }

            FormatPickerItems.Clear();
            if (meta.AudioFormats is { Count: > 0 } formats)
            {
                foreach (var f in formats)
                {
                    var br = f.AverageAudioBitrate ?? f.AverageTotalBitrate;
                    FormatPickerItems.Add(
                        new FormatPickerItem
                        {
                            Format = f,
                            Codec = AudioFormatInfo.PrettyCodec(f.AudioCodec),
                            Bitrate = br is { } b ? $"{b:F0} kb/s" : "—",
                            SampleRate = f.AudioSampleRate is { } fHz
                                ? $"{fHz / 1000.0:F1} kHz"
                                : "—",
                            FormatNote = f.FormatNote ?? "",
                            IsAutoRecommended = f.FormatId == meta.FormatId,
                            IsSelected = f.FormatId == meta.FormatId,
                            // Only badge a gated format that is actually an improvement on what
                            // this source gives away free, so the logo always means "better
                            // audio you paid for" rather than merely "signed in".
                            IsYtPremium = PremiumFormats.IsPremium(f, formats, meta.Extractor),
                        }
                    );
                }
            }
            OnPropertyChanged(nameof(HasFormatPicker));
            OnPropertyChanged(nameof(ShowFormatPicker));
            OnPropertyChanged(nameof(FormatPickerToggleLabel));
        }
        catch (OperationCanceledException) { }
        finally
        {
            // Only clear the spinner if we're still the active fetch — otherwise we'd
            // clobber the newer fetch's IsCheckingUrl=true.
            if (IsActive())
                IsCheckingUrl = false;
        }
    }

    partial void OnIsUrlInputEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowUrlFormatRow));
        OnPropertyChanged(nameof(ShowUrlBlockedMessage));
        NotifyCanRunChanged();
    }

    partial void OnModeChanged(SeparateMode value)
    {
        OnPropertyChanged(nameof(IsBuiltInMode));
        OnPropertyChanged(nameof(IsMyPresetsMode));
    }

    [RelayCommand]
    private void SetMode(string mode)
    {
        Mode = mode.Equals("MyPresets", StringComparison.OrdinalIgnoreCase)
            ? SeparateMode.MyPresets
            : SeparateMode.BuiltIn;
    }

    [RelayCommand]
    private static void TogglePreset(PresetItemViewModel item)
    {
        item.IsSelected = !item.IsSelected;
    }

    [RelayCommand(CanExecute = nameof(CanStartRun))]
    private void Run()
    {
        if (TryAddToQueue())
            NavigateToQueueRequested?.Invoke();
    }

    internal static string ExpandPath(string path) =>
        path.StartsWith('~')
            ? Environment.SpecialFolder.UserProfile.GetFolderPath(path.TrimStart('~', '/', '\\'))
            : path;

    public string ExpandedOutputPath => ExpandPath(OutputPath);

    [RelayCommand(CanExecute = nameof(CanStartRun))]
    private void AddToQueue() => TryAddToQueue();

    private bool TryAddToQueue()
    {
        if (string.IsNullOrWhiteSpace(InputFilePath) && string.IsNullOrWhiteSpace(UrlInput))
            return false;

        // Effective values: a preset or drum stem that cannot run (no audio-separator) is left out.
        List<Preset> selectedPresets = Summary.Presets > 0 ? SelectedPresets() : [];
        var hasUrl = !string.IsNullOrWhiteSpace(UrlInput);

        if (hasUrl)
        {
            // Require a recognisable URL/ID — show inline error if invalid.
            if (_cachedUrlMeta is null && !YtUrlHelper.TryNormalize(UrlInput, out _))
            {
                UrlInputError =
                    "Invalid URL — paste a YouTube link, video ID, or any yt-dlp-supported URL";
                return false;
            }

            UrlInputError = null;

            var sourceUrl = _cachedUrlMeta?.SourceUrl
                ?? (YtUrlHelper.TryNormalize(UrlInput, out var n) ? n : UrlInput);

            var preResolvedMeta = _cachedUrlMeta;
            if (preResolvedMeta is not null && _selectedFormatOverride is { } ov)
                preResolvedMeta = preResolvedMeta with
                {
                    MediaUrl = ov.Url!,
                    FormatId = ov.FormatId,
                    SourceCodec = ov.AudioCodec,
                    SourceBitrateKbps = ov.AverageAudioBitrate ?? ov.AverageTotalBitrate,
                };

            _queue.Enqueue(
                new JobRecord(
                    Guid.NewGuid(),
                    InputFilePath: null,
                    SourceUrl: sourceUrl,
                    selectedPresets,
                    ExpandPath(OutputPath),
                    _paths.ModelsDirectory,
                    StemOutputFormat,
                    Summary.Source,
                    PreResolvedMeta: preResolvedMeta,
                    ExtractDrums: Summary.Drums
                )
            );

            _urlCheckCts?.Cancel();
            _urlCheckCts = null;
            UrlInput = string.Empty;
            ClearUrlMetadata();
        }
        else
        {
            _queue.Enqueue(
                new JobRecord(
                    Guid.NewGuid(),
                    InputFilePath: InputFilePath,
                    SourceUrl: null,
                    selectedPresets,
                    ExpandPath(OutputPath),
                    _paths.ModelsDirectory,
                    StemOutputFormat,
                    ExtractDrums: Summary.Drums
                )
            );

            InputFilePath = null;
        }

        return true;
    }

    /// <summary>
    /// Queues one job per path. With one path, or nothing that separates ticked, it just sets
    /// <see cref="InputFilePath"/> so the user can choose outputs before queuing manually.
    /// </summary>
    public void AddFilesToQueue(IEnumerable<string> filePaths)
    {
        var paths = filePaths.ToList();
        if (paths.Count == 0)
            return;

        if (paths.Count == 1 || Summary is { Presets: 0, Drums: false })
        {
            InputFilePath = paths[0];
            return;
        }

        List<Preset> presets = Summary.Presets > 0 ? SelectedPresets() : [];
        foreach (var path in paths)
        {
            _queue.Enqueue(
                new JobRecord(
                    Guid.NewGuid(),
                    InputFilePath: path,
                    SourceUrl: null,
                    presets,
                    ExpandPath(OutputPath),
                    _paths.ModelsDirectory,
                    StemOutputFormat,
                    ExtractDrums: Summary.Drums
                )
            );
        }

        NavigateToQueueRequested?.Invoke();
    }

    private List<Preset> SelectedPresets() =>
        [
            .. Categories
                .SelectMany(g => g.Items)
                .Concat(UserPresetItems)
                .Where(i => i.IsSelected)
                .Select(i => i.Preset),
        ];
}
