# Speech runtime separation

## Stage 2: C# direct game-PC path

The default faster-whisper App path now uses `DirectLocalSpeechRuntime` and `JsonLineWorker` instead of starting the private Python HTTP coordinator. C# manages STT confidence gates, existing transcript correction, numeric speech formatting, worker lifetime and optional E5 classification. `LocalSemanticClassifier` reads private examples embedded in the Core assembly; `SemanticIntentIndex` performs max-per-label cosine ranking and preserves the previous permissive runtime gate before the coordinator's stricter gate. The generic `embedding_runtime/worker.py` only loads a model and returns normalized vectors, with no race DTO, labels or thresholds. The full example batch/padding is preserved: smaller quantized batches changed scores in initial comparison and were not accepted as equivalent behavior.

Future packaging omits the entire private Python coordinator tree, standalone examples/hotwords, `app.py` and `packaged_runtime.py`. It includes generic speech and embedding workers and model dependencies. The old dual-PC Python service and non-default recognizers are retained in the development tree, not silently deleted or shipped in the default installer. This preserves local algorithms; no inference or private routing is moved to the cloud.

Earlier sections below describe Stage 1 and its verification. **Earlier installers remain unchanged**; they still contain private Python files and must not be uploaded. Stage 2 changes the next package's file collection, but still requires a fresh installer/clean-machine test and licence review. C# resources can be reverse engineered and are not encryption. Only the generic speech adapters now have an explicit GPL-3.0-or-later grant; the private App does not. Nothing was published.

### Stage 2 verification (2026-10-19)

- Final warning-as-error build and 91/91 .NET smoke checks passed; full Python suite passed 47/47. Trace: ignored local run `20261019-142620-73d96af6` on branch `agent/cross-device-handoff`, base `5c4f02e`, with uncommitted changes.
- C# IPC tests cover credential filtering, isolated hidden startup, malformed JSON, protocol version/request correlation and worker errors. The initial test missed `InvalidDataException` in its rejection assertion; that test was corrected before the final passing run.
- Local actual-model diagnostics exercise C#-owned warmup, six bilingual E5 classifications, Chinese Melo/English Piper synthesis, Radio FX and synthetic English STT from a worker directory containing no private `voice_server` tree. No microphone, cloud provider or live telemetry was used.
- Six old-Python/new-C# semantic parity cases matched all top-three labels and acceptance decisions, with maximum score/margin difference below 0.00000015. This is migration parity, not a general accuracy claim; previously ambiguous examples remain ambiguous.
- No new installer, clean-machine acceptance, measured performance comparison or public publication is included. The running user App is not automatically restarted by these checks. GPL/source/model obligations remain unresolved.

## Stage 1 historical implementation

The following Stage 1 sections describe the previous intermediate implementation, not the current default game-PC package layout. Stage 2 above supersedes them for faster-whisper.

### Private boundary

`voice-server/voice_server` retains the HTTP API, race/dual-PC coordinator, E5 service and examples, transcript corrections/hotword-file interpretation, tool selection, follow-up context, LLM/provider credentials and numeric/action validation. `services.py` now uses `speech_client.py` to request generic inference in owned persistent subprocesses. Existing App HTTP endpoints and settings remain compatible; no C# query or safety logic is relocated.

Only generic STT model configuration, audio file paths, recognizer language/initial prompt, prepared speech text, voice configuration and FX mode cross the `1.0` JSON-lines interface. The initial prompt is ordinary recognizer input, not a bundled racing rule catalogue. Diagnostic confidence gates and racing corrections run on the private side after transcription. TTS spoken-number formatting likewise stays private; the speech worker does not know whether a number is permitted.

### Speech-only boundary

`voice-server/speech_runtime` contains lazy faster-whisper inference, Piper/Kokoro adapters, the Melo worker/client and generic audio FX. It imports no private modules or race DTOs. It can run after being copied to a directory without `voice_server`. It has no model-provider API, semantic classifier, telemetry endpoint or shared-token handling. Production-distribution STT is faster-whisper only; old non-distributed Sherpa/SenseVoice/FireRed adapters are unchanged and remain private.

The private adapter launches `python -I` with an environment allow-list, without provider credentials, runtime shared token or private PYTHONPATH. JSON responses carry version and request ID. Invalid replies, worker errors, timeouts and cancellation poison the connection; shutdown targets only that worker's process tree, including Melo/FFmpeg children. Models remain loaded across ordinary requests. STT, TTS and FX have independent workers and cleanup; this adds process/IPC overhead, not a cloud hop. No latency comparison is claimed yet.

### Historical export and packaging

`packaging/Export-SpeechRuntime.ps1 -OutputDirectory <new-review-directory>` exports only six explicit component files, excluding private code, examples, settings, keys, models and logs. This is a **local review draft**, not a public licence grant or publishing approval.

New `Build-OfflinePackage.ps1 -PrivateTest` builds use explicit first-party export
allow-lists: seven speech component files and the generic embedding worker only.
`Check-ModulePayload.py` rejects private coordinator trees, racing-data files,
unexpected worker files and private imports/contracts before compression. The
payload privacy scanner also runs before the installer compiler. Legacy dual-PC
Python remains in the development tree, not the new installer. Earlier installers
still contain private Python and must not be uploaded. These are engineering
checks, not encryption or GPL redistribution clearance.

### Stage 1 acceptance (2026-10-19)

- Warning-as-error solution build and 89/89 .NET smoke checks passed.
- Full Python regression passed 44/44 checks, including speech-only AST/import checks, execution from an isolated export, speech-only settings/DTO checks, environment filtering, worker cleanup, timeout poisoning and response correlation.
- `Probe-SpeechBoundary.py` used existing local model assets with the new adapter/worker: STT warmup, Melo/Piper warmup, Chinese and English synthesis, synthetic English recognition and Radio FX all passed. No microphone, live race or paid/cloud-provider request was used.
- The first unprivileged Python run stalled in this host's restricted environment and was terminated; it is not counted as a pass. The subsequent normal Windows full suite passed. An initial test-mock error intercepted `taskkill` without an `env` field; the mock was corrected and full regression rerun.
- No new full installer, clean Windows VM acceptance, live audio latency comparison or publication has been completed for this split. Earlier candidate installers predate the split and do not gain it automatically.

## Licence status

This is engineering separation, not proof that GPL-covered integration is legally independent. The project-authored generic `speech_runtime` adapters now carry GPL-3.0-or-later terms, scoped to that directory only; the private App's licence is unchanged. A local source/licence kit contains the generic adapter source/full COPYING, collected third-party archives and installed notices, exact binary identities and open review items. Native corresponding-source completeness, model rights and the complete application boundary still need review. Nothing has been uploaded. See `packaging/RELEASE_READINESS.md` for verified progress and unresolved issues.
