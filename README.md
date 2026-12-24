<p align="center">
  <img src="docs/images/stemforge.svg" alt="StemForge logo" width="120" />
</p>

<h1 align="center">StemForge</h1>

<p align="center">
  Cross-platform desktop app for AI-powered audio stem separation. A polished Avalonia GUI on top of the <a href="https://github.com/nomadkaraoke/python-audio-separator"><code>audio-separator</code></a> Python library with a preset-first workflow, built-in setup wizard, queueable jobs, and YouTube URL ingestion.
</p>

---

## Hear it

Vocal and instrumental stems pulled from [Karyuu &amp; Jaylenn - Another Life](https://music.youtube.com/watch?v=G52OPfQUiZ0) ([NCS](https://ncs.io), royalty-free), separated with StemForge.

**Vocal (Full) preset**

https://github.com/user-attachments/assets/0cca8ecc-d786-4aba-8998-6ebe9ccf793b

**Instrumental (Full) preset**

https://github.com/user-attachments/assets/660daf67-0953-405d-a6ef-1c71e59f6a7b

---

## What it does

Drop in an audio file (or paste a YouTube URL) and StemForge runs one of dozens of separation models, or an ensemble of them, to split the track into stems: vocals, instrumentals, drums, bass, and so on. Pick from the curated built-in presets, or browse the full model catalogue and roll your own. A drum stem can come alongside a preset's stems or on its own.

<p align="center">
  <img src="docs/images/screenshot-separate-presets.png" alt="Separate page with presets" width="900" />
</p>

### URL ingestion with format selection

Paste a YouTube link and StemForge resolves the available audio formats via `yt-dlp`, picks the best one automatically, and surfaces a picker if you want to override. Any URL `yt-dlp` supports works in principle; YouTube is the most common case, but the same flow handles other sources. Premium audio formats (higher-bitrate opus and AAC) show up when available. See [YouTube authentication](#youtube-authentication-cookies-premium-formats) below if you want StemForge to use them.

Tick **Source audio** to keep the downloaded audio beside the stems. With nothing else ticked, StemForge just downloads it, named and tagged the same way `stemforge-cli download` does.

<p align="center">
  <img src="docs/images/screenshot-separate-url.png" alt="URL pasted with format picker expanded" width="900" />
</p>

### Job queue

Queue multiple jobs and watch them progress one at a time. Failed jobs surface their error inline.

<p align="center">
  <img src="docs/images/screenshot-queue.png" alt="Queue page mid-job" width="900" />
</p>

### Model catalogue

Browse hundreds of community models from the audio-separator catalogue. Save any combination as a custom preset.

<p align="center">
  <img src="docs/images/screenshot-models.png" alt="Models page" width="900" />
</p>

### Settings

Configure the output directory, default audio format, tool-path overrides, YouTube cookie source, and the GPU variant audio-separator runs on. When a newer audio-separator is out, Settings offers to update it in place, keeping the GPU variant.

<p align="center">
  <img src="docs/images/screenshot-settings.png" alt="Settings page" width="900" />
</p>

---

## Command-line mode

StemForge ships a companion CLI, `stemforge-cli`, for headless separation and downloads. It uses the same engine, presets, and saved settings as the GUI, so the output directory, default format, and cookie source you configure there all apply.

Separate a local file or a URL into stems with a built-in preset:

```pwsh
stemforge-cli separate "song.flac" --preset vocal_full
stemforge-cli separate "https://music.youtube.com/watch?v=..." --preset instrumental_full
```

<p align="center">
  <img src="docs/images/screenshot-cli-separate.png" alt="stemforge-cli separate" width="900" />
</p>

Download audio from a URL without separating, with metadata, provenance, and cover art applied:

```pwsh
stemforge-cli download "https://music.youtube.com/watch?v=..."
```

<p align="center">
  <img src="docs/images/screenshot-cli-download.png" alt="stemforge-cli download" width="900" />
</p>

Both commands take multiple inputs and process them as a batch, continuing past a failure and ending with a summary and an exit code (0 all succeeded, 2 partial, 1 all failed). Common options:

| Option | Applies to | Effect |
|---|---|---|
| `--preset <id>` | separate | Built-in preset to run; repeat to run several presets as independent stem sets in one call. Give at least one of `--preset`, `--model` or `--extract-drums` |
| `--model <file>` | separate | Run one model by its file name (for example `MDX23C-DrumSep-aufr33-jarredou.ckpt`), alongside any presets |
| `--keep <stem>` | separate | With `--model`: keep only this stem and discard the rest; repeat to keep several. The input fails if none of them is written |
| `--output <dir>` | both | Output directory (defaults to the configured Stems folder) |
| `--format <flac\|wav\|mp3\|...>` | both | Output audio format (defaults to the saved setting) |
| `--keep-source` | separate | Keep the source audio alongside the stems |
| `--extract-drums` | separate | Extract a drums stem. Runs alongside any presets given, or on its own when none are |
| `--source-url <value>` | separate | For a local-file input: the `source:` written on every stem, in place of whatever the file's own provenance says. Rejected with a URL input |
| `--cookies-from-browser <name>` | both | Browser to read YouTube cookies from (premium formats) |
| `--metadata-language <en\|original>` | both | `en` names a YouTube track by YouTube Music's English title where it has one; `original` keeps the upload's own title. Overrides the saved setting for this call (off by default). Nothing is translated, and a failed lookup keeps the original name |
| `--list-formats` | download | Show the source formats on offer and exit without downloading |
| `--format-id <id>` | download | Fetch a specific source format instead of the automatic pick |
| `--require-premium` | download | Fetch a YouTube Premium format, or fail the input before fetching anything and say why. Not with `--format-id` |
| `--ensure` | tools | Fetch any bundled tool (ffmpeg with ffprobe, yt-dlp, deno) that is missing and not overridden, then report |
| `--verbose` | both | Stream full engine logs for troubleshooting (off by default) |
| `--progress json` | separate | Stream progress as one JSON object per line on stdout, ending in a `result` line ([contract](#streaming-progress-separate---progress-json)). Not with `--json` |
| `--json` | both, presets, tools | Suppress human output; print a single JSON result payload to stdout |

`--extract-drums` on its own runs only the drum-extraction preset, which is what you want when the source is already an instrumental and the drum stem is the only thing missing:

```
stemforge-cli separate track.flac --extract-drums --format flac
```

`--model` runs any single model audio-separator knows, which is how to reach models no preset uses. Splitting a drum stem into kick and snare:

```
stemforge-cli separate "track (Drums).flac" --model MDX23C-DrumSep-aufr33-jarredou.ckpt --keep kick --keep snare
```

Note that `--format` and `--format-id` sit at opposite ends of the pipeline: `--format` is what the file gets written as, `--format-id` is which source format gets fetched.

### Choosing a source format

`--list-formats` resolves a URL and reports what it offers, without downloading anything:

```
stemforge-cli download "https://www.youtube.com/watch?v=..." --list-formats
```
```
Rick Astley - Never Gonna Give You Up (Official Video) (4K Remaster)
  ID     CODEC      KBPS    KHZ  PREMIUM  NOTE
> 141    AAC LC      258   44.1  yes      high
  774    Opus        257   48.0  yes      high
  140    AAC LC      130   44.1           medium
  251    Opus        129   48.0           medium
  (> marks the format that would be downloaded)
```

This is useful when several URLs exist for the same track and you want to compare them before spending the download. Add `--json` for the same data as a machine-readable candidate list.

By default StemForge picks the source format by YouTube's own quality label (`high`, `medium`, `low`, shown as NOTE above), then 44.1 kHz within that label, then bitrate, so no resampling is needed later. `141` and `774` are both `high`, so `141` wins although `774` has the higher bitrate; likewise `140` over `251`. Where a site carries no such label, 44.1 kHz is preferred unless another format has more than 11.1% higher bitrate. `--format-id` overrides that when you need identical acquisition across a set of tracks rather than the best result for each one. A source that does not offer the pinned format fails that input rather than quietly substituting another, so a batch reports exactly which tracks could not be satisfied.

Note that this pins the format, not the audio. Every download is normalised to 44.1 kHz regardless, because that is what the separation models work at, so pinning a 48 kHz format such as `774` still produces a 44.1 kHz file. The pin controls which source stream is fetched; it does not preserve that stream's sample rate.

If you have configured `--cookies-from-browser` (or the equivalent setting) and the audio being fetched is not the Premium one, StemForge says so before downloading, and says which of the reasons applies: the source genuinely has no premium audio, your browser session is no longer signed in, the account those cookies belong to does not have Premium, or a premium format was on offer and you picked a different one. Only the middle two are yours to fix. The distinction matters because an expired cookie is otherwise silent: yt-dlp still succeeds and simply returns the lower-quality format set. With `--json`, the outcome is reported as `premiumStatus` alongside the plain `premiumShortfall` flag, on `--list-formats` as well as on a download.

### Requiring Premium

`download --require-premium` fetches the best Premium format, or refuses the input before anything is fetched and says why:

```
stemforge-cli download "https://www.youtube.com/watch?v=..." --require-premium
```

A format counts only when it is Premium and YouTube labels it `high` (today `141` and `774`; `141` is taken when both are offered). Otherwise the input fails at resolve time with nothing written, the same way `--format-id` fails, and with `--json` its row carries `premiumStatus` and `sessionCheck` as well as `error`. Batch behavior and exit codes are unchanged. It applies to YouTube only: any other site's input downloads as if the flag were absent. It cannot be combined with `--format-id`.

### Checking the session

```
stemforge-cli session [--json] [--cookies-from-browser <name>]
```

resolves a reference track that offers Premium audio (Rick Astley, `dQw4w9WgXcQ`; PSY, `9bZkp7q19f0`, when the first cannot be resolved or offers none), with no download and using the configured cookies, and reports what that says about the session. Signed in or not is what YouTube's own watch page says (yt-dlp writes the pages it fetched to a temporary folder, which is read and removed). A metadata resolve takes about ten seconds. The exit code is 0 for `Premium` and 1 for everything else.

| outcome | when |
| --- | --- |
| `Premium` | YouTube says signed in, and either track offers a Premium format |
| `AccountNotPremium` | YouTube says signed in and shows no Premium logo, and neither track offers a Premium format |
| `NotSignedIn` | YouTube says the session is not signed in |
| `Undetermined` | a track resolved, but YouTube's page did not say whether the session is signed in, or what it said disagrees with the formats (YouTube changed; StemForge needs an update) |
| `CookiesUnreadable` | the cookie source could not be read |
| `NoCookieSource` | none is configured |
| `Unknown` | neither track could be resolved (network, region, taken down) |

`download` and `download --list-formats` run the same check by themselves, at most once per invocation, whenever a YouTube input has no Premium format and a cookie source is configured; a successful Premium resolve never triggers it. It exists because an upload without `artist` metadata used to be blamed for a shortfall that a bad session caused. A music track's formats alone cannot tell a signed-out session from a free account, so its status before the check is `Unconfirmed`. The row's `premiumStatus` follows the check: `AccountNotPremium`, `NotSignedIn` and `CookiesUnreadable` are reported whatever the input's own metadata suggested, and `Undetermined` becomes `SessionUndetermined`; after `Premium` a music track is `SourceHasNoPremiumAudio` and an upload keeps its status (the session is fine, this track was missed on its own account); after `Unknown` it is `CookiesUnreadable` if the metadata said so, else `Unconfirmed`. `sessionCheck` carries the check's own outcome, and is null when no check ran.

With `--json`, `download` also reports what identifies the source: `extractorKey` (yt-dlp's, such as `Soundcloud` or `Generic`), `id`, `isGeneric` (a direct link to a media file, whose own `TITLE` tag is left alone), `uploader`, `uploadDate`, `releaseYear`, `album`, `albumArtist` and `trackNumber`, each null when the source does not say.

### Getting a cover picture

```
stemforge-cli cover <video id or link> <path> [--json] [--cookies-from-browser <name>]
```

writes the picture `download` would embed to `<path>`, with no audio downloaded: the square YouTube Music art where there is one, else the video thumbnail. A file already there is replaced. The bytes are written as served (JPEG, PNG or WebP), whatever the path is called. For an id that starts with `-`, pass a link.

```json
{"succeeded":true,"path":"C:\\covers\\style.jpg","width":544,"height":544,"source":"music","reason":null,"error":null}
```

`source` is `music` for a square picture and `video` for any other shape. On failure the exit code is 1, nothing is written, and `reason` is `NoPicture` (the video has none) or `Failed` (it could not be got, and may be on another try), with the cause in `error`.

### Streaming progress (`separate --progress json`)

`--json` stays silent until the run ends. A program that wants to show progress, or to tell a working run from a wedged one, passes `--progress json` instead: stdout carries one JSON object per line, flushed per line, and the last line is always a `result`. It cannot be combined with `--json`. stderr stays human and diagnostic (warnings, errors, the `Resolving ...` note), so a caller that drains stdout before stderr cannot deadlock on progress.

Every record has `"v": 1` and a `type`. A consumer must reject a `v` it does not know. Within `v` 1, fields are only ever added, so ignore fields you do not recognise.

`type: "progress"`:

| field | meaning |
|---|---|
| `heartbeat` | `true` for a liveness line: the previous state repeated, written when nothing else was written for 10 seconds (model loading and long inference are silent). `false` otherwise |
| `input` | `{ "index", "total", "label" }`: which input of the batch this line belongs to (zero-based index; the label is the file name or resolved title). `null` only for a heartbeat before the first input |
| `phase` | `input_started`, then the pipeline phases (`downloading`, `starting`, `loading_model`, `downloading_model`, `progress`, `ensembling`, `stem_written`, `tagging`, `keep_source`, `run_complete`, ...), then `input_succeeded`, `input_failed` or `input_cancelled`. A phase change is never skipped |
| `overallPercent` | 0 to 100 for this input, whole percents, never decreasing; `input_succeeded` is 100 |
| `runIndex`, `runCount`, `runLabel` | which preset run of this input (for example "Vocals"); `null` before the first run |
| `model`, `modelIndex`, `modelCount`, `stem` | detail where the phase has it, else `null` |
| `message` | the reason for `input_failed`, a summary for `input_succeeded`, else `null` |

A line is written when the phase, run, model or stem changes or the percent rises, not on every engine tick.

`type: "result"` is the terminal line, written exactly once, also when the run fails before any input starts (then `inputs` is empty and `error` says why):

```json
{"v":1,"type":"result","status":"partial","exitCode":2,"error":null,"writtenPaths":["..."],"inputs":[{"input":"...","succeeded":true,"outputFiles":["..."],"error":null}]}
```

`status` is `succeeded` (exit 0), `partial` (exit 2, some inputs failed), `failed` (exit 1) or `cancelled` (Ctrl+C; the exit code is 2 if any input had succeeded, else 1). `exitCode` is the process exit code. `writtenPaths` lists every file written, in input order; `inputs` has the same per-input entries `--json` prints.

### Finding StemForge's tools

`stemforge-cli tools` lists the tools StemForge runs and the path it would run each from, so another app can reuse StemForge's ffmpeg rather than fetch its own. With `--json` it prints one array, in this order: `uv`, `audio-separator`, `ffmpeg`, `ffprobe`, `yt-dlp`, `deno` (only the tools available on the platform).

```json
[
  { "kind": "ffmpeg", "path": "C:\\Users\\you\\AppData\\Local\\StemForge\\bin\\ffmpeg.exe", "installed": true, "overridden": false, "version": "N-124653-g0ac3b00a18-20260526", "release": "v1.0.42" }
]
```

| Field | Meaning |
|---|---|
| `kind` | The tool's name: `uv`, `audio-separator`, `ffmpeg`, `ffprobe`, `yt-dlp` or `deno` |
| `path` | What StemForge would run: the Settings → Tool paths override if set, else its own copy. Given even when `installed` is false |
| `installed` | The tool answered its version check |
| `overridden` | `path` comes from Settings → Tool paths |
| `version` | The tool's own version, or null when not installed |
| `release` | The pinned bundle release (nomercy-ffmpeg's tag for `ffmpeg` and `ffprobe`); null when overridden or when the tool has no pin |

`ffprobe` is the one beside `ffmpeg`, so an ffmpeg override moves it too. `tools` never fetches anything by itself. `--ensure` first fetches whichever bundled tools are missing and not overridden (never `uv` or `audio-separator`) and prints its progress to standard error, so a caller gets a usable path in one call.

Live progress shows a per-input bar with the current activity. Press Ctrl+C once to cancel the running job cleanly, or twice to force-exit. Run `stemforge-cli presets` to list the built-in presets, and `stemforge-cli --help` for the full command reference.

---

## Getting started (Windows)

1. Open the [Releases](../../releases) page and download the latest `StemForge-vX.Y.Z-win-x64.zip`.
2. Extract anywhere. You'll get a `StemForge/` folder; double-click `StemForge.exe` inside it. No .NET install required.
3. **First-run wizard** installs everything you need with one click (untick an optional tool to skip it):
   - `uv`: Python tool manager, ~25 MB, installed via [Astral's official installer](https://astral.sh/uv).
   - `audio-separator`: the separation engine, ~250 MB to 2 GB depending on GPU variant, installed as a uv tool.
   - `ffmpeg`: ~265 MB, bundled binary from [`nomercy-ffmpeg`](https://github.com/NoMercy-Entertainment/nomercy-ffmpeg), dropped into `%LOCALAPPDATA%\StemForge\bin`.
   - `yt-dlp` *(optional, ~17 MB)*: only needed for URL downloads. Bundled binary, not added to your system PATH so it never shadows a yt-dlp you already have installed elsewhere.
   - `deno` *(optional, ~42 MB)*: JS runtime, needed for some YouTube URL workflows. Also bundled, not on PATH. See [YouTube authentication](#youtube-authentication-cookies-premium-formats) for when this matters.
4. Pick your GPU variant: **CPU**, **CUDA** (NVIDIA), or **DirectML** (any modern Windows GPU). The wizard auto-detects what you have.

> **Windows SmartScreen on first launch.** Because `StemForge.exe` isn't code-signed yet, Windows will probably show a *"Windows protected your PC"* prompt the first time you run it. Click **More info** and then **Run anyway** to proceed. This is the standard warning for any unsigned executable; nothing in StemForge needs admin rights or alters system settings.

A `uv` or `audio-separator` already on your PATH is used as it is. `ffmpeg`, `yt-dlp` and `deno` are always StemForge's own copies, even when you have others on PATH, so an old copy can't break downloads or separation; **Settings → Tool paths** can point StemForge at a different binary. If a required tool goes missing, the wizard opens again at startup.

> **Linux and macOS.** There's no published Linux or macOS build yet. The app is cross-platform (see [Status](#status)) and you can build and run it from source today (see [For developers](#for-developers)); a packaged download for those platforms may follow.

### What ends up on your PATH vs bundled

`uv` and `audio-separator` install via the upstream installer and land on your PATH, so you can use them outside StemForge too. `ffmpeg`, `yt-dlp`, and `deno` are bundled into `%LOCALAPPDATA%\StemForge\bin` and **not** added to your system PATH. The rationale: a user is plausibly going to want their own `ffmpeg` or `yt-dlp` available system-wide, and StemForge dropping its bundled copies into PATH would silently shadow them. StemForge's own child processes get the bundled binaries by explicit path (`yt-dlp` is told where `deno` lives, `audio-separator` where `ffmpeg` lives), so nothing relies on your system PATH. You can still run the bundled binaries yourself using their full path.

### Where StemForge puts things

| What | Where |
|---|---|
| Stem outputs | `~/Music/Stems` (configurable in Settings) |
| Downloaded models | `%LOCALAPPDATA%\audio-separator\models` |
| Bundled ffmpeg, yt-dlp, deno | `%LOCALAPPDATA%\StemForge\bin` |
| App settings | `%APPDATA%\StemForge\settings.json` |
| User presets | `%APPDATA%\StemForge\user_presets.json` |
| Drum-stem cache | `%LOCALAPPDATA%\StemForge\drum-cache` |
| Model configs read for their stems | `%LOCALAPPDATA%\StemForge\model-configs` |

### yt-dlp keeps itself current

YouTube changes often, and an out-of-date yt-dlp soon gets download links YouTube refuses. So StemForge runs yt-dlp's own update once a day, at launch and before resolving a URL, and stays on whichever channel your copy is on. If YouTube breaks downloads before a stable fix lands, switch the bundled copy to nightly builds and StemForge keeps it on nightly from then on:

```pwsh
& "$env:LOCALAPPDATA\StemForge\bin\yt-dlp.exe" --update-to nightly
```

`--update-to stable` switches back. A yt-dlp set under **Settings → Tool paths** is yours to update; StemForge leaves it alone.

---

## YouTube authentication, cookies, premium formats

YouTube's audio-only formats fall into two tiers:

- **Public**: ~128 kbps is the ceiling without authentication.
- **Premium-only**: ~256 kbps opus or AAC, requires a YouTube Premium account *and* authenticated requests.

To unlock the premium tier, StemForge passes browser cookies to `yt-dlp`. Open **Settings → yt-dlp → Cookies from browser** and put your browser name there, usually `firefox`. yt-dlp reads the cookies straight from the browser's storage at extraction time, so you stay signed in normally with no separate export step. On Windows it usually can't read Chrome's or another Chromium-based browser's cookies, since Chrome encrypts them with a key only Chrome can use; use Firefox or an exported cookies.txt instead. If the cookies can't be read, StemForge says so and downloads without them. [yt-dlp's cookie documentation](https://github.com/yt-dlp/yt-dlp/wiki/FAQ#how-do-i-pass-cookies-to-yt-dlp) covers caveats and alternative cookie sources.

### Why deno

YouTube serves dynamic "n-parameter" challenges that yt-dlp needs to evaluate in a JS runtime before it can construct the final download URL. Without one, extraction may fall back to image-only formats and report `Requested format is not available`. The exact triggers vary by yt-dlp version and YouTube's current behaviour; authenticated and premium requests appear to hit them more often, but they happen on plain public extraction too.

Bundling deno via the setup wizard is the safe default. If you already have deno (or node, or bun) on your PATH, yt-dlp picks it up automatically and StemForge's bundled copy isn't strictly required.

---

## Status

StemForge is at v0.5.1, an early release shared mostly with friends and testers. **User presets work but aren't fully fleshed-out yet.** Expect rough edges in the editor and minimal validation. The built-in preset library is the recommended starting point.

**Cross-platform, with Windows the most tested.** v0.2.0 made the codebase genuinely cross-platform: per-OS path resolution, bundled ffmpeg / yt-dlp / deno for Linux and macOS, and per-OS GPU variants. A Linux CI job builds the app, runs the test suite, and downloads and verifies the Linux bundled binaries on every push. That said, the published binary below is still Windows (win-x64), Windows is where the app runs day to day, and **it has not yet been run end to end on real Linux or macOS hardware**, so expect rough edges there. Linux and macOS users can build and run from source today (see [For developers](#for-developers)); native packaged builds may follow. Patches and reports welcome.

Reports of any rough edge (wizard, separation results, UI papercuts) welcome on the [issues page](../../issues).

---

## For developers

### Stack

- C# / .NET 11
- [Avalonia UI](https://avaloniaui.net/) 12 (Windows, macOS, Linux)
- [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) source-generated observables and commands
- [CSharpier](https://csharpier.com/) for formatting (enforced; run `dotnet csharpier format .` before committing)

### Build and run

```pwsh
dotnet build
dotnet run --project src/StemForge
dotnet test
```

### Publish + package a Windows release

Three VS Code tasks together produce the shippable zip:

1. **"publish: win-x64 GUI"** and **"publish: win-x64 CLI"** each run `dotnet publish` (self-contained, single-file, ReadyToRun) into `publish/win-x64/`, producing `StemForge.exe` and `stemforge-cli.exe` plus the `tools/` scripts.
2. **"package: win-x64"** depends on the CLI publish. It runs `scripts/package-win-x64.ps1`, which stages that output under a `StemForge/` subfolder and produces `publish/StemForge-vX.Y.Z-win-x64.zip`.

To use a build yourself rather than ship it, **"install: win-x64"** publishes the same way, then copies both executables and `tools/` into the folder named by the `STEMFORGE_INSTALL_DIR` environment variable (set it once, for example `setx STEMFORGE_INSTALL_DIR "C:\Tools\StemForge"`). Put that folder on your PATH to run `stemforge-cli` from anywhere. Close StemForge first: a running copy locks its executables.

Bumping the release version is one edit in `Directory.Build.props`, the single source of truth shared by all projects:

```xml
<Version>0.5.1</Version>
```

The package script reads the version from there, so the next run names the zip automatically.

Cutting an official tagged release is more than this. See [docs/RELEASING.md](docs/RELEASING.md) for the full runbook, including the pinned SDK, the CHANGELOG step, and what CI does and does not verify.

Native debug symbols from Skia and HarfBuzz are removed by an `AfterTargets="Publish"` MSBuild target so they don't pollute the artifact.

### Cutting a release

Maintainer release steps (version bump, merge, tag, GitHub Release) live in [`docs/RELEASING.md`](docs/RELEASING.md).

### Project layout

```
docs/
  adr/                     architectural decision records
  images/                  README screenshots + logo
scripts/                   release/packaging scripts (package-win-x64.ps1)
tools/                     Python scripts for audio-separator (driver + variant probe)
src/StemForge.Core/        shared engine, no UI, organised by domain (ADR 0009)
  Catalog/                 presets, model catalogue, user presets
  Downloading/             yt-dlp metadata, premium formats, art-track lookup
  Separation/              separation pipeline, separator driver, output naming
  Tooling/                 tool catalogue, installers, setup, GPU detection
  Platform/                OS info and process running
src/StemForge/             Avalonia GUI
  App.axaml                application entry + theme resources
  Views/                   XAML views + code-behind
  ViewModels/              view models (CommunityToolkit.Mvvm)
  Controls/                reusable controls
  Styles/                  design tokens (colors, typography, spacing)
  Converters/              value converters
  Services/                GUI-only services (job queue, DI wiring)
  Assets/                  embedded resources (app icon, etc.)
src/StemForge.Cli/         stemforge-cli console app
  Commands/                separate, download, presets, tools, setup, art-track, fill-tags, cover
  Progress/                terminal progress rendering
tests/StemForge.Tests/     xUnit test project
```

---

## License

StemForge is released under the [MIT License](LICENSE).
