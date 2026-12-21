<div align="center">

# PitEngineer

**An Open-Source Windows AI Race Engineer for iRacing**

Hold Push-to-Talk, ask naturally, and hear short radio replies grounded in live 60 Hz telemetry and Dual SQLite race history.

[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](LICENSE)
[![Platform: Windows](https://img.shields.io/badge/Platform-Windows%2010%2F11-0078D6.svg)](#quick-start)
[![.NET 8](https://img.shields.io/badge/.NET-8.0%20WPF-512BD4.svg)](#build-from-source)
[![Dual SQLite v2](https://img.shields.io/badge/SQLite-In--Memory%20%2B%20WAL-003B57.svg)](#system-architecture)

[简体中文](README.md) · **English** · [Interactive Diagrams](https://antkai117.github.io/PitEngineer/) · [Download Releases](https://github.com/antKaI117/PitEngineer/releases)

</div>

---

## Why PitEngineer?

During endurance stints and close wheel-to-wheel battles, you cannot look away to read telemetry tables or calculate fuel margins in your head. **PitEngineer** pairs local deterministic motorsport analytics with Dual SQLite session history, a replaceable **LLM**, and a local bilingual voice pipeline:

- **All race-critical math stays local**: Live telemetry comes directly from the iRacing local shared-memory SDK (60 Hz). Fuel, pace, gaps, pit windows, corner deltas, and weather are computed locally—**the LLM never guesses or invents race numbers**.
- **1–2 turn Dual SQLite Q&A**: Live questions finish in 1 turn from verified quick facts. Historical and cross-lap questions execute one read-only SQL query across **in-memory `:memory:` + disk WAL** SQLite; if Turn 2 exceeds `300 ms`, a prewarmed audio cue (*"Copy, checking."* / *"Stand by."*) bridges the wait automatically.
- **4 local safety gates**: Every spoken LLM reply is checked locally against a numeric allow-list, pit-action authorization policy, adjacent-car naming rules, and `<= 500 ms` telemetry freshness—falling back safely to verified local wording on any violation.
- **Provider-neutral LLM & local voice**: Connect any OpenAI-compatible LLM (cloud API or local Ollama/server) alongside local STT/TTS, FFmpeg radio FX, and a click-through subtitle overlay.
- **Offline fallback & fault isolation**: STT, LLM, TTS, or audio errors never interrupt 60 Hz telemetry capture; without network access, local intent routing and templates remain available.

---

## System Architecture

<a href="https://antkai117.github.io/PitEngineer/diagrams/interactive/architecture-en.html">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/diagrams/architecture-en-dark.svg">
    <source media="(prefers-color-scheme: light)" srcset="docs/diagrams/architecture-en-light.svg">
    <img alt="PitEngineer System Architecture" src="docs/diagrams/architecture-en-light.svg" width="100%">
  </picture>
</a>

<p align="center">
  <a href="https://antkai117.github.io/PitEngineer/diagrams/interactive/architecture-en.html">Open interactive architecture diagram (zoom, node inspector, theme toggle & source links) ↗</a>
</p>

### Layer Responsibilities

| Layer | Project | Responsibilities & Boundaries |
|---|---|---|
| **Presentation** | `RaceEngineer.App` (WPF) | Focused driving view, tabbed Settings, global F9/F10 hotkeys, transparent subtitle overlay, and audio adapters; **zero race calculation logic** |
| **Application** | `RaceEngineer.Application` | `RaceInteractionCoordinator` entrypoint; isolates PTT Q&A, F10/4 Hz automatic radio, and 60 Hz capture; `RaceRadioQuery` + `SqlRadioEvidence` orchestrate 1–2 turn queries and 4 safety gates |
| **Domain & Core** | `RaceEngineer.Core` | Dynamic SDK schema reader (no hard-coded offsets), immutable `RaceSnapshot`, deterministic `StrategyEngine`, bounded `RaceIntelligenceStore` hot cache (50 laps / 2 min), and validation policies |
| **Persistence** | `RaceEngineer.Persistence` | Native Windows `winsqlite3` Dual SQLite: async WAL disk history (`race.db`) mounted read-only (`ATTACH mode=ro`) into `:memory:` alongside live tables, exposing 16 read-only views guarded by SQLite Authorizer (`200 ms`, `<= 100` rows, no forged constants) |
| **Local Voice** | `voice-server` | Isolated Python speech and embedding workers (faster-whisper / Sherpa STT, Piper / MeloTTS / MOSS-TTS-Nano TTS, E5 embeddings) with optional Intel hybrid E-Core scheduling |

---

## Race Engineer Capability Layer

<a href="https://antkai117.github.io/PitEngineer/diagrams/interactive/features-en.html">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/diagrams/features-en-dark.svg">
    <source media="(prefers-color-scheme: light)" srcset="docs/diagrams/features-en-light.svg">
    <img alt="PitEngineer Race Engineer Capability Layer" src="docs/diagrams/features-en-light.svg" width="100%">
  </picture>
</a>

<p align="center">
  <a href="https://antkai117.github.io/PitEngineer/diagrams/interactive/features-en.html">Open interactive capability tree (collapse branches, search & click nodes for source code) ↗</a>
</p>

---

## What You Can Ask

No rigid voice commands required—speak naturally in English or Chinese, ask short follow-ups, or type directly:

| Domain | Example Questions | Notes |
|---|---|---|
| **Fuel & Pit Stops** | *"Can we make the finish on this fuel?"* *"How many litres at the next stop?"* | Clean-lap EWMA fuel range, pit window, and refuel target; unreported spectator/teammate zero-fuel frames stay unknown |
| **Traffic & Gaps** | *"What's the gap ahead?"* *"Is the car behind closing?"* *"Gap between P1 and P2?"* | Same-class filtering, start/finish wrap-around, and lapped-car handling; generic front/rear queries keep opponents anonymous |
| **Laps & History SQL** | *"List my last 3 completed laps including invalid laps."* *"Which of my last 3 laps was fastest?"* | Read-only SQLite queries across laps, stints, pit stops, historical gaps, and weather |
| **Corners & Trends** | *"Where am I losing time to the car ahead?"* *"Which sector have I slowed down in?"* | Includes **260 track/layout entries and 2,283 corner/landmark records** observed at 60 Hz |
| **Weather & Tyres** | *"Is the track wet or dry?"* *"Who switched to wets first and what pace are they running?"* | Dry/wet pace comparison, first same-class tyre-switch tracker, and car-relative wind |
| **Session & Vehicle** | *"How much time is left?"* *"What was my top speed last lap?"* *"What's my brake bias?"* | Reports both formatted time remaining and estimated laps; read-only brake bias, rear wing, repairs, and incident budget |
| **Proactive Radio** | Press **F10** or enable **4 Hz automatic radio** (never opens the mic) | Fuel critical, rear pressure, stopped cars ahead, wet-corner off-tracks, repeated corner ABS, and track-limit warnings |

---

## Safety & Privacy Boundaries

- **Advisory only**: Never controls steering, throttle, brake, or car setup. The sole permitted pit-service action is opt-in, double-confirmed **next-stop dry/wet tyre preparation**, guarded by live fresh telemetry and an audit log.
- **No stale or fabricated facts**: Telemetry older than `500 ms` cannot produce precise live advice; unknown values are reported as unknown; every spoken number must pass local allow-list validation.
- **Local-first privacy**: API keys stay in OS credential storage (never written to settings or logs). Raw 60 Hz telemetry, SessionInfo YAML, and microphone audio never leave the machine.

---

## Quick Start

### Option 1: Install from Releases (Recommended)

Download a Windows installer from [Releases](https://github.com/antKaI117/PitEngineer/releases):
- **Full**: Bilingual Chinese & English STT/TTS (MeloTTS + Piper).
- **English TTS**: Lightweight build with English Piper TTS (still supports Chinese UI and bilingual input).

1. Open **Settings → Voice**, select your microphone and language preferences, and wait for local speech warm-up.
2. Open **Settings → AI Provider**, choose any OpenAI-compatible **LLM** (e.g., DeepSeek, OpenAI, or local Ollama), and enter its Base URL, model ID, and API key.
3. Launch iRacing, confirm connection, and hold **F9** to talk (**F10** triggers an on-demand situation report).

### Option 2: Build from Source

#### Prerequisites
- Windows 10 / 11 (x64)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- Python 3.10+ and FFmpeg (optional, for the local speech runtime)

#### Build & Run Smoke Tests

```powershell
# Build the entire solution with warnings as errors
dotnet build iRacingRaceEngineer.sln -warnaserror

# Run all 100 deterministic smoke tests (Dual SQLite, strategy, SDK, safety guards)
dotnet run --project tests/RaceEngineer.SmokeTests/RaceEngineer.SmokeTests.csproj

# Launch the WPF application
dotnet run --project src/RaceEngineer.App/RaceEngineer.App.csproj
```

#### Run Python Voice Safety Tests (Optional)

```powershell
cd voice-server
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r requirements.txt
.\.venv\Scripts\python.exe -m unittest discover -s tests
```

> Pretrained speech model weights (Whisper / Piper / MeloTTS / MOSS) are not checked into Git. See `voice-server/README.md` for local setup or use the Releases installer.

---

## Repository Layout

```text
PitEngineer/
├── src/
│   ├── RaceEngineer.App/          # WPF driving UI, hotkeys, subtitle overlay & local voice runtime
│   ├── RaceEngineer.Application/  # Coordinator, Dual SQLite v2 query engine, validation & 300ms cues
│   ├── RaceEngineer.Core/         # Dynamic SDK reader, immutable snapshots, strategy & safety policies
│   └── RaceEngineer.Persistence/  # winsqlite3 Dual SQLite (WAL + :memory:), 16 views & Authorizer guard
├── tests/
│   ├── RaceEngineer.SmokeTests/   # 100 deterministic tests (strategy, SDK, Dual SQLite, safety)
│   └── RenderShellPreview.ps1     # Offline WPF layout render verification script
├── voice-server/                  # Local STT / TTS / E5 embedding workers & Python safety tests
├── docs/
│   ├── diagrams/                  # Bilingual light/dark SVG & interactive HTML diagrams
│   ├── radio-reply-language-standard.md
│   └── speech-runtime-separation.md
├── scripts/                       # Verification & track-landmark import scripts
├── THIRD_PARTY_NOTICES.md         # Third-party libraries and model notices
└── LICENSE                        # GNU General Public License v3.0
```

---

## License

This project is open-sourced under the **GNU General Public License v3.0 or later (`GPL-3.0-or-later`)** — see [LICENSE](LICENSE). Third-party libraries, speech engines, and model weights remain under their respective licenses; see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
