# Local Voice Runtime and Laptop Voice Server

Default game-PC faster-whisper now bypasses this HTTP service: C# calls generic `speech_runtime` workers directly and owns private E5 classification, examples, transcript/speech formatting and query logic. `embedding_runtime` provides vectors only, with no classifier or examples. New offline packages omit the private `voice_server` tree, example/hotword files and this HTTP launcher. Legacy dual-PC and non-default recognizers remain development-only paths; their HTTP behavior is unchanged. See `../docs/speech-runtime-separation.md`. Earlier installers still contain private modules and must not be publicly uploaded; the new packaging layout is not a licence clearance.

The compact telemetry contract is `1.1`. It includes optional short-lived target references and locally authoritative query/decision tool bundles; raw telemetry is never accepted by this service.

This service supports streaming bilingual Sherpa ONNX and full-utterance faster-whisper STT with the same Piper/FFmpeg output stages, in two deployment modes:

- an app-managed, loopback-only local runtime on the game PC; and
- the original authenticated dual-PC laptop server.

The full dual-PC path is:

```text
Game PC PTT release
  -> 16 kHz mono PCM WAV + versioned local telemetry results
  -> faster-whisper STT
  -> local intent selection
  -> Poe/OpenAI-compatible LLM wording with numeric allow-list
  -> Piper TTS
  -> FFmpeg radio FX
  -> reply.wav returned to the game PC
```

Race-critical calculations remain on the game PC. The server receives compact, precomputed tool results rather than raw 60 Hz telemetry or SessionInfo YAML. If the LLM fails or invents a number, the server uses a deterministic local reply. API keys stay on the laptop.

## Shared setup

Requirements: Windows 10/11, Python 3.11, FFmpeg, the Kokoro ONNX/voice/tokenizer files for English fallback, and a Piper `.onnx` voice plus its matching `.onnx.json` file for each language you enable.

```powershell
cd voice-server
python -m venv .venv
.\.venv\Scripts\Activate.ps1
python -m pip install -r requirements.txt
Copy-Item .env.example .env
```

For local game-PC development, `install-local.ps1` performs the same virtual-environment setup. The app's `run-local.ps1` launcher automatically places that environment's `Scripts` directory on the child process path so its Piper command is found.

For low-latency CPU streaming in Chinese, English, or mixed radio speech, install the pinned official X-ASR Zipformer model:

```powershell
.\download-sherpa-model.ps1
```

Select **Sherpa ONNX — streaming 中文 + English** in the app. Audio is decoded while F9 remains held, so release performs only finalization. `racing-hotwords.txt` biases common iRacing terms in both languages. Faster-whisper remains available as the complete-WAV fallback, and its language selector and beam-size control remain independent from English Piper TTS.

For a full-utterance accuracy comparison, install SenseVoiceSmall INT8 once with
`./download-sensevoice-model.ps1`, select **SenseVoiceSmall INT8 — experimental**, and apply the model. SenseVoice runs after F9 is released and therefore does not expose partial streaming text. It shares `racing-hotwords.txt` through conservative post-recognition homophone correction; the Zipformer-only modified-beam-search bias remains active only for the streaming Sherpa option.

For a larger accented Chinese/English comparison, run `./download-fire-red-asr2-ctc-model.ps1`, select **FireRedASR2 CTC INT8 — 中文 + English**, and apply the model. The checked 740 MB model is stored under `%LocalAppData%\iRacingRaceEngineer\models` during development. FireRedASR2 CTC is full-utterance/offline in this app: it starts after F9 is released, reports no partial transcript, and shares only the conservative post-recognition racing-term corrections. Its CPU latency and recognition quality must be compared with the streaming Sherpa option using the driver's actual microphone and phrases.

Install the optional local multilingual semantic-intent model once:

```powershell
.\download-semantic-model.ps1
```

The model is loaded by the local runtime at startup and is queried only when the deterministic router returns `Unknown`. It maps paraphrased English, Chinese and mixed-language driver questions to the existing `EngineerIntent` and returns the Top-3 scored candidates. The app applies the final score and first-versus-second margin gate; low-score or ambiguous classifications remain `Unknown` and retain the one-call Poe fallback. Accepted results still execute the same local strategy tools and pass through the existing number and decision guards. The UI reports all three candidates, their scores, the margin, the selected intent and inference time.

Edit `.env`:

- Set a long random `RACE_ENGINEER_SHARED_TOKEN`. The server refuses voice requests without one.
- Set `LLM_BASE_URL`, `LLM_MODEL`, and `LLM_API_KEY` for Poe or another OpenAI-compatible endpoint.
- For the dual-PC service, set `PIPER_MODEL`, or set `PIPER_MODEL_ZH` and `PIPER_MODEL_EN` for language-specific voices.
- English defaults to Kokoro ONNX with the British `bm_george` voice. Configure `KOKORO_MODEL`, `KOKORO_VOICE`, and `KOKORO_TOKENIZER`; `KOKORO_SPEED=1.04` gives a concise engineer delivery. For lower latency, set `ENGLISH_TTS_ENGINE=piper` and `PIPER_MODEL_EN` to the bundled American male voice `en_US-kusal-medium.onnx`. Piper voices are loaded once during runtime warmup and retained in memory instead of launching and loading a model for every reply.
- Optional Chinese CPU ONNX: run `python setup-moss.py` for assets, then `python setup-moss.py --official-source PATH --official-python PATH` to select an existing official MOSS source/environment with working WeTextProcessing, CPU torch/torchaudio and ONNX dependencies. Set `CHINESE_TTS_ENGINE=moss`. Defaults: `MOSS_MODEL_DIR=models/moss-tts-nano`, `MOSS_CPU_THREADS=4` (1–8), `MOSS_VOICE=zh_1` (official `assets/audio/zh_1.wav`). Installation paths live only in ignored `official-runtime.json`; this installation must remain available and requires separate provisioning on another machine. Official normalization, 75-token chunking/pauses, fixed sampling, seed 1234 per request and 375 frames per chunk replace the minimal custom wrapper. English configuration is independent and unchanged. Runtime neural inference is offline ONNX CPU and isolated in a persistent cancellable worker; the existing official Python is reused, no separate HTTP server is needed. Chinese MOSS uses the complete validated answer rather than App-level streamed prefixes. `benchmark-moss.py` writes original/radio WAVs and checks repeated PCM stability under `.local-data/moss-aligned-acceptance`; optional `--official-url` compares the local official demo. Review pronunciation separately.
- Set `PIPER_EXE` and `FFMPEG_EXE` if they are not on `PATH`.
- Chinese Piper speech defaults to a slightly slower, less rigid delivery. Advanced tuning is available through `PIPER_LENGTH_SCALE`, `PIPER_NOISE_SCALE`, and `PIPER_NOISE_W_SCALE`.
- Radio FX includes intercom band limiting, compression, light codec breakup, carrier noise, and open/close squelch tones. It is applied only when FFmpeg succeeds; failures are reported instead of silently returning clean speech.
- `STT_MODEL=small` supports Chinese and English and runs as CPU/int8 by default. `STT_BEAM_SIZE` accepts 1 to 5 and defaults to 1 for low-latency PTT; the game-PC UI offers 1, 3 and 5. An `.en` model must not be used for Chinese.

Start the server:

```powershell
.\run.ps1
```

Check it locally:

```powershell
Invoke-RestMethod http://127.0.0.1:8765/health
```

Allow inbound TCP port `8765` only on the private LAN profile. For production or any shared network, terminate TLS in front of Uvicorn and enter an `https://` Voice Server URL in the game-PC app. Plain `http://<laptop-ip>:8765` exposes both microphone audio and the shared token; the app blocks non-loopback HTTP by default. It is available only by explicitly enabling **Allow insecure remote HTTP**, which is intended for isolated LAN development. Enter the same shared token, enable **Use dual-PC Voice Server**, and apply the settings.

The shared token and API keys are never saved by the game-PC app. The server reads its secrets from the laptop process environment or local `.env` file.

## Endpoint

The app-managed local mode starts `run-local.ps1` itself, binds it to a random `127.0.0.1` port, generates an in-memory token, and stops the child process when the app closes. Do not launch `run-local.ps1` manually for normal app use. Configure its path plus the faster-whisper and Piper model fields in the WPF settings panel.

Local split endpoints are:

- `POST /v1/audio/transcriptions`: authenticated 16 kHz mono PCM WAV plus `language`, returning `{ "text": "..." }`.
- `WS /v1/audio/transcriptions/stream`: authenticated 16 kHz mono PCM chunks followed by `{ "end": true }`, returning the final transcript plus safe timing diagnostics. Available only for a streaming STT engine.
- `POST /v1/intent/classify`: authenticated `{ "question": "..." }`, returning the optional local semantic intent, Top-3 candidates, score, margin, acceptance flag and inference time.
- `POST /v1/audio/speech`: authenticated `{ "text": "...", "language": "zh-HK" }`, returning a Piper/FFmpeg `audio/wav`.

The original dual-PC endpoint remains available:

`POST /v1/race-engineer/query` uses `multipart/form-data`:

- `audio`: 16 kHz, 16-bit, mono PCM WAV; maximum 8.5 seconds and 1 MiB.
- `telemetry`: versioned JSON generated by the game client.
- `X-Request-Id`: must match the JSON request ID.
- `X-Race-Engineer-Token`: shared LAN token.

A successful response is `audio/wav`. Diagnostic headers contain the request ID, Base64-encoded transcript and engineer text, and total latency. The server uses a single processing queue to avoid overlapping model and TTS work.

## Test

```powershell
python -m unittest discover -s tests
```

The complete audio loop requires installed faster-whisper, Piper, FFmpeg, a configured model endpoint, and a real microphone sample. Pure contract and safety tests do not require those external processes.

## Distribution and licences

Kokoro model weights are Apache-2.0 and its licence file is kept beside the downloaded development model. The semantic classifier uses the MIT-licensed `intfloat/multilingual-e5-small` model through the `Xenova/multilingual-e5-small` ONNX conversion; downloaded weights remain ignored by Git. The maintained Piper codebase is GPL-3.0, and voice model licences vary. Before commercial distribution, review the obligations for Kokoro, the Piper executable, every voice model, FFmpeg build and all Python dependencies. The repository ignores `.onnx` model files and does not bundle third-party binaries. The development launcher is not the final installer.
