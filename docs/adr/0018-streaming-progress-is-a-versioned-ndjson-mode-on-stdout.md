# Streaming progress is a versioned NDJSON mode on stdout

A program that shells out to `stemforge-cli separate` learns nothing until the run ends: `--json` drops every per-input update. `separate --progress json` is a second, distinct mode that streams one JSON object per line on stdout. The record shapes are the contract in the README ("Streaming progress"); this records why it is built the way it is.

**stdout, not stderr.** A consumer that reads stdout to the end before draining stderr deadlocks once stderr passes its pipe buffer (about 4 KB, a few dozen progress lines), and the last stderr line is where callers look for an error message. stderr keeps only warnings and errors, as in `--json`.

**A separate mode, so `--json` does not move.** `--json` keeps its single payload byte for byte. The two flags are refused together (exit 1), rather than defining a merge. `--progress` accepts only `json`.

**Two record types, a version on every line.** `progress` and a terminal `result`, each with `"v": 1`; a consumer fails loudly on a `v` it does not know. The heartbeat is a `progress` record with `heartbeat: true` repeating the last state, not a third type, so a consumer that only reads `progress` still sees it as liveness. It is written after 10 seconds without any other line, from its own timer, because model loading and long inference report nothing.

**Throttled by percent, never by phase.** A line is written when the phase, run, model or stem changes or the whole percent rises. The percent is the same running peak the other displays use, so it never decreases. Per input, `input_started` opens and `input_succeeded`, `input_failed` or `input_cancelled` closes it, which also attributes inputs that never reach the pipeline (a missing file). The batch index, total and label are stamped by the emitter at `BeginInput`, since the pipeline's updates carry no input identity.

**The terminal record carries the outcome.** `status` is `succeeded`, `partial`, `failed` or `cancelled`, with the exit code, every written path and the per-input results `--json` prints. It is written exactly once, also when the command fails before any input starts (bad preset, bad format), so a consumer never has to infer a failure from a missing line. Cancelled keeps the existing exit codes (2 if any input succeeded, else 1); `status` is what tells it from a crash.

Consequences:

- `IInputProgress` is unchanged. A handle that wants the full pipeline update implements `IDetailedInputProgress`, and `JobProgressReporter` hands it the update with the monotonic percent.
- Adding a field is not a version change; removing or renaming one is, and needs `v` 2.
