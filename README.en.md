<div align="center">

# PitEngineer

### An Open-Source Local-First AI Race Engineer for iRacing

**Understands racing. Computes strategy locally. Never hallucinates numbers.**

Built-in **corner & landmark data for 260 tracks/layouts (2,283 records)**—combining 60 Hz local telemetry, the **Race Intelligence** hot store, Dual SQLite full-session history, a replaceable **LLM**, and an offline bilingual radio voice pipeline.

[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-2563EB.svg?style=flat-square)](LICENSE)
[![Platform: Windows](https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0078D6.svg?style=flat-square)](#requirements--privacy)
[![.NET 8](https://img.shields.io/badge/.NET-8.0%20WPF-512BD4.svg?style=flat-square)](#for-developers-build-from-source)
[![Telemetry: 60Hz SDK](https://img.shields.io/badge/iRacing_SDK-60_Hz_Local-059669.svg?style=flat-square)](#system-architecture--race-intelligence)
[![Dual SQLite](https://img.shields.io/badge/SQLite-In--Memory_%2B_WAL-0F766E.svg?style=flat-square)](#system-architecture--race-intelligence)

[简体中文](README.md) · **English** · [Architecture](#system-architecture--race-intelligence) · [Radio Examples](#in-the-cockpit-real-radio-scenarios) · [Capabilities](#complete-capability-reference) · [Quick Start](#quick-start) · [Releases](https://github.com/antKaI117/PitEngineer/releases)

</div>

---

## Why PitEngineer?

During endurance stints and close wheel-to-wheel battles, you cannot look away to read telemetry tables—and you certainly cannot trust an LLM to hallucinate your refuel target. **PitEngineer** keeps every race-critical calculation deterministic and local, while letting a replaceable **LLM** handle natural language and radio phrasing:

| Pillar | How It Works |
|---|---|
| **Zero-Hallucination Local Math** | Reads iRacing shared memory directly at 60 Hz. Fuel, pace, gaps, pit windows, and corner deltas are computed locally—**the LLM never guesses or invents race numbers**. |
| **Race Intelligence Hot Store** | `RaceIntelligenceStore` maintains microsecond bounded windows (50 recent laps per car, 2-minute high-frequency state, 60 Hz top-speed peaks, and endurance driver-swap identity separation). |
| **Dual SQLite Session History** | Disk WAL `race.db` persists full endurance history asynchronously; on query, it mounts read-only (`ATTACH mode=ro`) into `:memory:` alongside live tables, exposing **16 read-only views** inside an Authorizer sandbox. |
| **260 Tracks · 2,283 Corners** | Goes beyond lap-time deltas—pinpoints **which corner you lose time to the car ahead or where the car behind is gaining**, plus tracks repeated corner ABS and track-limit streaks. |
| **1–2 Turn Radio + 4 Safety Gates** | Live questions finish in 1 turn; historical queries run 1 read-only SQL query for Turn 2 (playing a prewarmed *"Copy, checking."* cue past `300 ms`). Every spoken reply passes numeric allow-list, pit-action authority, anonymity, and `<= 500 ms` freshness gates. |
| **Event-Driven Proactive Radio** | 4 Hz strategic monitoring + 60 Hz hazard detection across 17 event types—**never opens your mic**, speaks only when meaningful changes happen, and enforces a 60-second global cooldown. |
| **Replaceable LLM · Local-First Privacy** | Works with any OpenAI-compatible **LLM** (OpenAI, DeepSeek, Qwen, Gemini, local Ollama, etc.). STT/TTS run locally; raw 60 Hz telemetry, SessionInfo YAML, audio, and API keys never leave your PC. |

> [!IMPORTANT]
> **Safety & Truthfulness Boundary**: PitEngineer is strictly advisory and **never controls steering, throttle, brake, or car setup** (the sole permitted pit command is opt-in, double-confirmed next-stop dry/wet tyre prep with audit logging). Missing, stale (`> 500 ms`), or low-sample data is always reported honestly as unknown—never fabricated.

---

## System Architecture & Race Intelligence

<a href="https://antkai117.github.io/PitEngineer/diagrams/interactive/architecture-en.html">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/diagrams/architecture-en-dark.svg">
    <source media="(prefers-color-scheme: light)" srcset="docs/diagrams/architecture-en-light.svg">
    <img alt="PitEngineer System Architecture" src="docs/diagrams/architecture-en-light.svg" width="100%">
  </picture>
</a>

<p align="center">
  <a href="https://antkai117.github.io/PitEngineer/diagrams/interactive/architecture-en.html">Open interactive architecture diagram (zoom, node inspector, theme toggle & direct source links) ↗</a>
</p>

### How Data Flows

```text
60 Hz iRacing SDK ──► RaceSnapshot (Immutable / DataAge <= 500 ms)
                           │
           ┌───────────────┴───────────────┐
           ▼                               ▼
  RaceIntelligenceStore             Disk SQLite (WAL race.db)
  (50-Lap / 2-Min Hot Window)       (Async Full-Session History)
           │                               │ ATTACH mode=ro
           ▼                               ▼
  StrategyEngine & 4 Hz Auto Radio  In-Memory SQLite (:memory:)
  (Deterministic Math / F10 / Local) (16 Read Views / Authorizer Guard)
                                           │
                                           ▼
  PTT / Text ──► 1–2 Turn Replaceable LLM ──► 4 Local Safety Gates ──► Local TTS + Radio FX
```

- **Dynamic SDK & Freshness Lock**: Discovers shared-memory headers dynamically at runtime (no hard-coded offsets) and measures `DataAge` from the last changed SDK tick. Once a real session snapshot is observed, disconnects never fall back to simulated race facts.
- **Race Intelligence (`RaceIntelligenceStore`)**: Separates continuing car identity (`SubSessionID + CarIdx`) from active endurance driver identity (`UserID`) so driver swaps retain car history while keeping driver pace clean. Automatically masks unreported spectator/teammate zero-fuel frames to prevent bogus `0.0 L` replies.
- **Dual SQLite Sandbox (`RaceEngineer.Persistence`)**: Built on native Windows `winsqlite3`, enforcing a `200 ms` query budget, `<= 100` row cap, strict read-only permissions, and forged-constant rejection. Closed sessions can be exported as anonymized SQLite archives.
- **4 Local Safety Gates**: Numeric allow-list (`AiNumberValidator`) → Pit-action authority (blocks unauthorized `Box now` or tyre calls) → Generic adjacent-car anonymity & wet-permission filtering → `<= 500 ms` freshness lock. Any failure falls back cleanly to verified local wording.

<details>
<summary><strong>View layer responsibilities & repository layout</strong></summary>

| Layer | Project | Responsibilities & Boundaries |
|---|---|---|
| **Presentation** | `RaceEngineer.App` (WPF) | Driving screen, tabbed Settings, global hotkeys, transparent subtitle overlay, mic & audio adapters; **zero race math** |
| **Application** | `RaceEngineer.Application` | `RaceInteractionCoordinator` entrypoint isolating PTT, F10, and 4 Hz auto radio; `RaceRadioQuery` + `SqlRadioEvidence` run two-turn SQL & 4 safety gates |
| **Domain & Core** | `RaceEngineer.Core` | Dynamic SDK reader, `RaceSnapshot`, `StrategyEngine`, `RaceIntelligenceStore`, `SituationReportEngine`, and safety policies |
| **Persistence** | `RaceEngineer.Persistence` | Native `winsqlite3` Disk WAL + In-Memory `:memory:` Dual SQLite, 16 read-only views, Authorizer sandbox, and archive export |
| **Local Voice** | `voice-server` | Isolated Python speech & embedding workers (faster-whisper / Sherpa STT, MeloTTS / Piper / MOSS TTS, E5 vectors) with Intel E-Core affinity |

```text
PitEngineer/
├── src/
│   ├── RaceEngineer.App/          # WPF driving UI, hotkeys, subtitle overlay & local voice runtime
│   ├── RaceEngineer.Application/  # Coordinator, Dual SQLite v2 query engine, validation & 300ms cues
│   ├── RaceEngineer.Core/         # Dynamic SDK reader, RaceSnapshot, StrategyEngine & RaceIntelligenceStore
│   └── RaceEngineer.Persistence/  # winsqlite3 Dual SQLite (WAL + :memory:), 16 views & Authorizer guard
├── tests/
│   └── RaceEngineer.SmokeTests/   # 100 deterministic tests (SDK, strategy, Dual SQLite, safety guards)
├── voice-server/                  # Local STT / TTS / E5 embedding workers & Python safety tests
├── docs/
│   ├── diagrams/                  # Bilingual light/dark architecture SVGs & interactive HTML viewers
│   └── radio-reply-language-standard.md
├── scripts/                       # Track-landmark import script
├── THIRD_PARTY_NOTICES.md         # Third-party libraries & model licence notices
└── LICENSE                        # GNU General Public License v3.0
```

</details>

---

## In the Cockpit: Real Radio Scenarios

No rigid voice scripts—speak naturally in English or Chinese and ask brief follow-ups within the same topic window (~45 seconds / 2 laps, with every number recomputed fresh from the latest snapshot):

> **Chasing Ahead · From Gap to Corner Opportunity**
> *"What's the gap to the car ahead?"* → *"Can I catch him?"* → *"At which corner am I slower than the car ahead?"*
> *Checks live gap, valid relative pace, and matched corner segments separately—never promising a catch from gap alone.*

> **Defending Behind · Pinpointing the Threat**
> *"What's the gap behind?"* → *"Is he closing on us?"* → *"At which corner does he have the biggest advantage?"*
> *For 30 seconds after a rear-pressure alert, you can ask directly "Where is he gaining?" or "How close is he?"*

> **Pit Strategy · Fuel Range & Refuel Target**
> *"Can we make the finish on this fuel?"* → *"Can I do one more lap before pitting?"* → *"How many litres do we need at the next stop?"*
> *Computed from clean-lap EWMA consumption and race progress; asking for fuel numbers never triggers pit services.*

> **Wet Racing · Observed Pace Over Guesswork**
> *"Are dry tyres still suitable?"* → *"Have we reached the dry-to-wet crossover?"* → *"Has anyone switched tyre type, and how is their pace after the stop?"*
> *Tracks the first same-class tyre switch, skips the out-lap, and compares their first clean lap pace.*

> **Specific Opponents · Pair Gaps & SQL Lap History**
> *"What is the gap between P1 and P2?"* / *"List my last 3 completed laps including invalid laps—which was fastest?"*
> *Query by class position or car number, or run flexible read-only SQL queries across full lap and stint history.*

> **Driver Feedback · Helpful Without Overstepping**
> *"The rear tyres are struggling."* / *"What is my brake bias?"* → *"Adjust it for me."*
> *Acknowledges subjective feel concisely without faking tyre temps; setup values are strictly read-only.*

---

## Complete Capability Reference

### At a Glance: 9 Voice Query Domains

| Domain | Capabilities | Example Questions |
|---|---|---|
| **Fuel & Pit Stops** | Fuel level, EWMA lap range, finish check, stay-out risk, pit window, next-stop refuel litres | *"Can we finish on this fuel?"* *"How much fuel should we add?"* |
| **Pace & History SQL** | Push / Race / Save target pace, personal sector slowdown trend, full SQLite lap history (including invalid laps) | *"What is my target pace?"* *"Which of my last 3 laps was fastest?"* |
| **Traffic & Catching** | Class position, wrap-around & lapped gaps, clean-lap relative pace, catch estimates (generic neighbors stay anonymous) | *"What's the gap ahead?"* *"Is the car behind closing?"* |
| **Corners & Track Data** | Built-in **260 tracks/layouts & 2,283 corner landmarks** pinpointing gains/losses by turn number or landmark | *"How much slower am I at Turn 3?"* *"Where am I losing time?"* |
| **Specific Opponents** | Query by class rank or car number for driver, lap time, gap, pit status, dry/wet category, and two-car pair gaps | *"Gap between P1 and P2?"* *"Who is driving car 12?"* |
| **Weather & Wind** | Rain intensity, track wetness, air & track temperatures, wind speed, direction, and car-relative wind | *"How wet is the track?"* *"Which direction is the wind coming from?"* |
| **Dry / Wet Tyres** | Tyre suitability advice, observed dry-vs-wet pace delta, first same-class switch tracker, post-switch clean pace | *"How much faster are wets right now?"* *"Who switched to wets first?"* |
| **Setup, Speed & Repairs** | Read-only brake bias & rear wing, 60 Hz lap/session top speed peaks, required & optional repair timers | *"What was my top speed last lap?"* *"How long on required repairs?"* |
| **Session & Incidents** | Session type, formatted time & estimated laps left, stint laps, race debrief, personal & team incident margins | *"How much time is left?"* *"How many incident points left?"* *"Race debrief"* |

<details>
<summary><strong>Expand all 9 query domains, full examples & exact boundaries</strong></summary>

#### 1. Fuel and Pit Stops
| Query | Example Questions |
|---|---|
| Current fuel and estimated laps remaining | *"How much fuel is left?"* *"How many laps can we do on this fuel?"* |
| Fuel-to-finish & stay-out checks | *"Can we finish on this fuel?"* *"Can we stay out one more lap?"* |
| Pit timing, pit window & next-stop refuel | *"Should we pit now?"* *"What is our pit window?"* *"How much fuel should we add?"* |

> Unreported all-zero spectator or teammate-driving fuel frames stay unknown rather than reporting `0.0 L`. Without reliable pit-loss data, `ShouldPit` remains conservative.

#### 2. Lap Times, Target Pace, and History
| Query | Example Questions |
|---|---|
| Target pace (Push / Race / Save) & gap to target | *"What is my target pace?"* *"How far off target am I?"* |
| Personal sector slowdown (3 consecutive clean laps) | *"Which sector have I slowed down in recently?"* *"Are my sectors getting worse?"* |
| Historical lap lists & cross-lap SQL queries | *"List my last 3 completed laps including invalid laps."* *"Which of my last 3 laps was fastest?"* |

> Low-sample targets are explicitly flagged provisional; sector trends report measured loss without guessing root causes.

#### 3. Nearby Cars, Positions, and Catching Opponents
| Query | Example Questions |
|---|---|
| Class position & adjacent gaps | *"What is my class position?"* *"What's the gap ahead?"* *"What's the gap behind?"* |
| Relative pace & catch estimates | *"How much faster per lap is the car ahead?"* *"Can I catch the car ahead?"* |
| Corner comparisons & specific corners | *"At which corners am I slower than the car ahead?"* *"How much slower am I at Turn 3?"* |

#### 4. Corner Reports & 260-Track Coverage
- Includes **260 iRacing track/layout entries and 2,283 corner and landmark records** (separate layouts at the same circuit count individually).
- Combines 60 Hz landmark observations with SQLite `v_matched_corners` to name exact corners or landmarks on demand and in proactive alerts.
- **SQL history questions**: Without a specified scope, the model is prompted to use the last 5 valid laps for recent lap pace or up to 5 matched passes per corner for adjacent cars (minimum 3). Ask for a different window, stint or race, e.g. “Where was the car ahead faster over the last 10 laps?” or “Average my last 20 valid laps excluding the fastest and slowest 3 each.” Sample counts reflect the filtered set. This default does not change local best-pass comparisons, target pace or automatic reports.

#### 5. Specific Cars & Same-Class Opponents
- Query by class rank, car number, or explicit identity: *"What was the class leader's last lap?"*, *"What is the gap between P1 and P2?"*, *"Who is driving car number 12?"*, *"Is the car ahead on dry or wet tyres?"*, *"Is third place in our class in the pits?"*
- Covers driver name, car number, class/overall rank, last lap, current lap, time/lap gap, pit status, dry/wet category, and pair gaps. In multiclass races, specify *"the class leader"*.

#### 6. Weather, Track Surface, and Wind
| Query | Example Questions |
|---|---|
| Rainfall & surface wetness | *"Is it raining now?"* *"How wet is the track?"* |
| Air & track temperatures | *"What is the track temperature?"* *"What is the air temperature?"* |
| Wind speed, direction & car-relative wind | *"How strong is the wind?"* *"Which direction is it coming from?"* |

#### 7. Dry Tyres, Wet Tyres, and Post-Switch Performance
| Query | Example Questions |
|---|---|
| Tyre suitability & observed pace delta | *"Should we stay on slicks?"* *"How much faster are wet tyres than dry tyres now?"* |
| First same-class switch & post-stop pace | *"Who switched to wet tyres first?"* *"How are the cars that switched to wets performing?"* |

> Radio tyre categories normalize to Dry/Wet only and never fabricate wet-permission declarations.

#### 8. Car Setup, Top Speed, and Repairs
| Query | Example Questions |
|---|---|
| Read-only brake bias & rear wing | *"What is my brake bias?"* *"What is my rear wing setting?"* |
| Lap/session top speed & lap-over-lap delta | *"What was my top speed last lap?"* *"How much higher is this lap's top speed?"* |
| Damage flags & required/optional repair timers | *"Is there any damage that needs repairs?"* *"How long is left on required repairs?"* |

> Wing setting indexes are never converted into fake angles; repair timers require pit-road presence and active repair flags; missing tyre/oil temps or pressures are never guessed.

#### 9. Session Progress, Stints, Debrief, and Incident Points
| Query | Example Questions |
|---|---|
| Session type, lap, remaining time & estimated laps | *"What session is this?"* *"How much time is left?"* *"How many laps remain?"* |
| Stint laps & observed session debrief | *"How many laps in this stint?"* *"Race debrief"* |
| Personal/team incident counts & limit margin | *"How many incident points do I have?"* *"How many incident points remain before the limit?"* |

#### Follow-Ups, Spoken Corrections & Confirmed Tyre Prep
- **Follow-ups & target fixes**: Retain topic/target for ~45 s / 2 laps; if a target was misheard, say *"I meant P1"* or *"I meant the car behind"*.
- **Next-stop dry/wet tyre prep (opt-in)**: Once enabled in Settings, saying *"Prepare dry/wet tyres for the next stop"* prompts for a **second explicit confirmation**, checks fresh live telemetry, sends the four-tyre iRacing broadcast command, and logs an audit entry.

</details>

---

### Event-Driven Proactive Radio (17 Scenarios · Never Opens the Mic)

With automatic reports enabled, PitEngineer runs **4 Hz strategic checks + 60 Hz hazard monitors**—**it is not a noisy timer reciting telemetry every few minutes, but a quiet engineer who speaks only when something matters**. Press **F10** or ask *"How is the race going?"* anytime for an instant summary.

- **Session awareness**: **Races** enable the full event set; **Qualifying** enables weather, track-limit, and safety alerts; **Practice** stays silent.
- **Anti-spam & corner safety**: All automatic events share a **60-second global cooldown** and duplicate suppression; active PTT, yellow flags, or stale data suppress alerts; corner ABS and track-limit alerts wait until off-brake / rejoined to avoid mid-corner distraction.

<details>
<summary><strong>Expand all 17 proactive event types</strong></summary>

| Event Type | What Triggers an Announcement |
|---|---|
| **Fuel risk** | Fuel enters critical range or valid data shows insufficient fuel to finish |
| **Catching ahead** | Valid gap and pace records show meaningful progress toward the car ahead |
| **Rear pressure** | The car behind closes significantly or creates sustained pace pressure |
| **Adjacent car change** | Confirmed change in the same-class car ahead or behind |
| **Corner losses** | Significant time loss relative to an adjacent car at matched corners |
| **Sector pressure** | Sustained or repeated gains by the car behind in official timing sectors |
| **Position changes** | Confirmed class-position gain or loss with the new rank |
| **Nearby pit activity** | Nearby same-class opponent pits or a pit-window pattern emerges |
| **Pit-cycle net position** | Estimated net class-position change when enough observations exist |
| **Opponent anomaly** | Same-class opponent losing multiple positions (without asserting a crash or mechanical failure) |
| **Multiclass traffic** | Faster-class traffic approaching when determinable |
| **Weather shifts** | Rain starting, surface wetness changing, or rain stopping |
| **Dry/wet pace crossover** | Observed dry-vs-wet lap-time advantage flips |
| **Tyre switch pace** | First same-class dry/wet switch and its first valid post-stop lap comparison |
| **Repeated corner issues** | 3-lap consecutive off-tracks, wet multi-car off-track risk, or 2-lap consecutive high-ABS braking |
| **Incident-limit alerts** | Escalating warnings at 10 / 4 / 1 remaining points before a known session limit |
| **Hazards ahead** | 60 Hz detection of a stopped/slow vehicle (<5 m/s) roughly 2–18 seconds ahead |

</details>

---

## Quick Start

### For Drivers: Install from Releases (Recommended)

1. Download a Windows build from [Releases](https://github.com/antKaI117/PitEngineer/releases):
   - **Full**: Bilingual Chinese & English STT + TTS (MeloTTS + Piper).
   - **English TTS**: Lightweight build with English Piper TTS (still supports Chinese UI and bilingual input).
2. Open **Settings → Voice**, choose your microphone and independent UI / STT / TTS languages, and wait for local speech warm-up.
3. *(Optional)* Open **Settings → AI Provider**, select any OpenAI-compatible **LLM** (e.g., [OpenAI](https://platform.openai.com/api-keys), [DeepSeek](https://platform.deepseek.com/api_keys), or local Ollama), enter your Base URL, model ID, and API key, enable model wording, and click **Apply Settings**.
4. Launch iRacing, confirm telemetry connection, and hold **F9** to talk (**F10** requests a manual situation report).

> [!NOTE]
> Local speech and core deterministic replies need no API key. Online **LLM** features use your own credentials; API keys stay session-only (never saved to settings or logs). Without internet or on provider timeout, local routing and templates take over seamlessly.

### For Developers: Build from Source

Prerequisites: Windows 10/11 (x64) + [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (plus Python 3.10+ and FFmpeg for the local speech runtime).

```powershell
# 1. Build the full solution with warnings as errors
dotnet build iRacingRaceEngineer.sln -warnaserror

# 2. Run all 100 deterministic smoke tests (no iRacing or network required)
dotnet run --project tests/RaceEngineer.SmokeTests/RaceEngineer.SmokeTests.csproj

# 3. Launch the WPF desktop app
dotnet run --project src/RaceEngineer.App/RaceEngineer.App.csproj
```

<details>
<summary><strong>Optional: Local Python voice runtime & safety tests</strong></summary>

> Pretrained speech weights (Whisper / Sherpa / Piper / MeloTTS / MOSS) are not checked into Git. See `voice-server/README.md` for local model setup.

```powershell
cd voice-server
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r requirements.txt
.\.venv\Scripts\python.exe -m unittest discover -s tests
```

</details>

---

## Voice Runtime, Replay & Interface Highlights

- **Local Bilingual Voice Pipeline**: Uses **faster-whisper** (or optional streaming **Sherpa ONNX**) for STT, **MeloTTS** (or optional CPU ONNX **MOSS-TTS-Nano**) for Chinese TTS, **Piper** (or Kokoro) for English TTS, and **FFmpeg Radio FX** for intercom sound—with Intel hybrid-CPU E-Core affinity to keep game frame pacing smooth.
- **Click-Through Subtitle Overlay**: Optional transparent, always-on-top, mouse-through radio subtitle bar over iRacing.
- **Dedicated Hotkeys & Driving UI**: Separate configurable PTT and F10 report keys, compact live telemetry cards, and a full radio history log.
- **Practice Pit-Loss Benchmark**: Record actual total pit-stop time loss and fuel added after a clean practice lap, stored locally.
- **Local Recording, Timeline Replay & SQLite Archives**: Record live telemetry, scrub sessions with a seekable replay bar, and export or delete anonymized SQLite history once a session closes.

---

## Requirements & Privacy

- **System requirements**: Windows 10 / 11 (x64), local iRacing installation, microphone, and headphones/speakers (initial local voice model load takes memory and warm-up time).
- **Privacy boundary**: STT, TTS, and 60 Hz telemetry run entirely locally. With an online **LLM** enabled, only your question and compact processed race facts (or read-only SQL rows) are sent—**raw 60 Hz telemetry, SessionInfo YAML, microphone audio, and API keys never leave your machine**.

<details>
<summary><strong>View known limitations</strong></summary>

- Feature coverage does not guarantee every natural-language phrasing or mid-sentence self-correction is parsed accurately; specific-car queries, complex follow-ups, and repeat commands continue to improve.
- Missing, stale (`> 500 ms`), or low-sample data returns explicit unknown or provisional answers.
- Live tyre temperatures, tyre wear, and detailed mechanical damage diagnostics are not invented without supporting telemetry.
- Steering-wheel buttons, every audio device, and all live racing combinations have not been exhaustively verified; PitEngineer is an advisory aid and never replaces driver judgement.

</details>

---

## Contributing & License

- **Feedback & Issues**: Include app version, language, input mode, original question, expected vs. actual reply, and car/track context if possible. **Always redact API keys, tokens, or private logs first.**
- **Maintainer**: Developed and maintained by **antKal117**.
- **License**: Open-sourced under **GNU General Public License v3.0 or later (`GPL-3.0-or-later`)** — see [LICENSE](LICENSE). Third-party libraries, speech engines, and model weights remain under their respective licenses; see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
