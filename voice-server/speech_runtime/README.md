# Independent speech runtime (local review draft)

This component performs generic STT, TTS and audio processing. It has no dependency on the private `voice_server` package, race telemetry, semantic examples, intent/tool selection, model-provider requests, numeric validation or dual-PC coordination. Those remain in the private application.

Run `python -I speech_runtime/worker.py` from an exported directory containing only this component and the required third-party packages. Input/output is UTF-8 JSON lines, protocol `1.0`, correlated by `id`; stdout is protocol-only. There is no HTTP listener and no provider/shared-token configuration. Audio is exchanged through local files, not cloud requests.

Envelope: `{ "version": "1.0", "id": "example", "operation": "health", "payload": {} }`.

Operations: `health`, `configure` (speech-only settings, once), `load_stt`, `transcribe`, `warmup_tts`, `synthesize`, `fx`, `close`. Unsupported fields/operations/versions are rejected. Transcribe accepts an ordinary recognizer initial prompt as input; the component contains no racing hotword list or transcript-correction rules. Synthesis accepts already-prepared text, language and output file; it never determines or validates race facts. The worker supports the distribution's faster-whisper STT and Piper/Melo/Kokoro speech adapters; legacy Sherpa-family adapters remain private and are not part of this export.

The private adapter owns subprocess lifetime, timeouts and environment filtering; workers/models stay resident between requests. Cancellation/error poisons the client and terminates only its owned process tree, including speech children. Independent clients serve STT, TTS and FX; this avoids sharing model work across private routing. Do not expose this file-oriented protocol as a network service.

The project-authored generic speech adapters are licensed GPL-3.0-or-later; see LICENSE.md and the full COPYING supplied in the source review kit. This grant does not cover private App code. This extraction is an engineering boundary, NOT complete-product licence clearance. Upstream component/model redistribution and corresponding-source obligations still need review. Moving processes alone does not establish a legal boundary. No publication has been performed.
