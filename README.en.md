<div align="center">

# PitEngineer

**An Open-Source AI Voice Race Engineer for iRacing**

Built-in **corner and landmark data for 260 tracks/layouts (2,283 records)**, pairing deterministic local strategy, **Race Intelligence**, Dual SQLite session history, and a replaceable **LLM** for bilingual radio Q&A, pit strategy, and event-driven automatic race reports.

[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](LICENSE)
[![Platform: Windows](https://img.shields.io/badge/Platform-Windows%2010%2F11-0078D6.svg)](#requirements-and-data-handling)
[![.NET 8](https://img.shields.io/badge/.NET-8.0%20WPF-512BD4.svg)](#option-2-build-from-source)
[![Dual SQLite v2](https://img.shields.io/badge/SQLite-In--Memory%20%2B%20WAL-003B57.svg)](#system-architecture--race-intelligence)

[简体中文](README.md) · **English** · [Interactive Architecture](https://antkai117.github.io/PitEngineer/diagrams/interactive/architecture-en.html) · [Releases](https://github.com/antKaI117/PitEngineer/releases)

</div>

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
  <a href="https://antkai117.github.io/PitEngineer/diagrams/interactive/architecture-en.html">Open interactive architecture diagram (zoom, node inspector, theme toggle & source links) ↗</a>
</p>

### Architectural Highlights

- **60 Hz Live Telemetry & Freshness Boundary**: Dynamically discovers iRacing shared-memory headers at runtime (no hard-coded offsets) and publishes immutable `RaceSnapshot` frames. `DataAge` tracks the last changed SDK tick; data older than `500 ms` cannot produce precise live advice, and once a real session snapshot is observed, disconnects never substitute simulated race facts.
- **Race Intelligence (`RaceIntelligenceStore` Hot Store)**: A bounded in-memory C# sliding window maintaining up to 50 recent laps per car, a 2-minute high-frequency car-state window, 60 Hz top-speed peaks, corner/sector deltas, weather, and pit/tyre events. Endurance car identity (`SubSessionID + CarIdx`) is separated from active driver identity (`UserID`), powering microsecond strategy lookups and 4 Hz automatic radio.
- **Dual SQLite Session History (In-Memory `:memory:` + Disk WAL `race.db`)**: A background channel asynchronously persists full endurance history to WAL-mode `race.db`. On query, disk history is mounted read-only (`ATTACH mode=ro`) into `:memory:` alongside live snapshot tables, exposing 16 read-only views (`v_race_state`, `v_player_laps`, `v_matched_corners`, `v_pit_stops`, `v_stints`, etc.) guarded by SQLite Authorizer (`200 ms`, `<= 100` rows, no writes, no forged constants).
- **1–2 Turn Bilingual Q&A & 4 Local Safety Gates**: All race-critical numbers are computed locally—the **LLM** never guesses or invents race math. Live questions finish in 1 turn from verified quick facts; historical queries execute one read-only SQL query for Turn 2 (playing a prewarmed *"Copy, checking."* cue if Turn 2 exceeds `300 ms`). Every spoken reply passes local numeric allow-list, pit-action authorization, adjacent-car anonymity, and freshness checks, falling back to verified local facts on any violation.
- **Fault Isolation & Local-First Privacy**: STT, LLM, TTS, or audio failures never interrupt 60 Hz telemetry capture. Raw 60 Hz telemetry, SessionInfo YAML, microphone audio, and API keys stay local.

| Layer | Project | Responsibilities & Boundaries |
|---|---|---|
| **Presentation** | `RaceEngineer.App` (WPF) | Driving view, tabbed Settings, global hotkeys, transparent subtitle overlay, and audio adapters; **zero race calculation logic** |
| **Application** | `RaceEngineer.Application` | `RaceInteractionCoordinator` entrypoint isolating PTT Q&A, report hotkey, and 4 Hz automatic radio; `RaceRadioQuery` + `SqlRadioEvidence` orchestrate two-turn SQL queries and 4 safety gates |
| **Domain & Core** | `RaceEngineer.Core` | Dynamic SDK schema reader, `RaceSnapshot`, `StrategyEngine`, `RaceIntelligenceStore`, `SituationReportEngine`, and safety policies |
| **Persistence** | `RaceEngineer.Persistence` | Native `winsqlite3` Disk WAL + In-Memory `:memory:` Dual SQLite, 16 read-only views, Authorizer sandbox, and closed-session archives |
| **Local Voice** | `voice-server` | Isolated Python speech & embedding workers (faster-whisper / Sherpa STT, MeloTTS / Piper / MOSS TTS, E5 vectors) with optional Intel E-Core affinity |

---

## Quick Start

### Option 1: Install from Releases

1. Download and launch PitEngineer from [Releases](https://github.com/antKaI117/PitEngineer/releases). In Settings, select your microphone, speech language, and push-to-talk key.
2. For online **LLM** replies, [set up your API key](#set-up-an-api-key-optional).
3. Start iRacing and wait for the telemetry connection and local speech models to be ready.
4. Hold push-to-talk (default **F9**) to ask a question, then release to hear the reply. You can also type a question or press the independent report hotkey (default **F10**).

#### Set up an API key (optional)

Local speech and core local replies do not require an API key. Online **LLM** features use your own provider account and key; installers do not include one.

1. Create an API key with any OpenAI-compatible provider (for example [OpenAI](https://platform.openai.com/api-keys) or [DeepSeek](https://platform.deepseek.com/api_keys)), or run a local OpenAI-compatible server such as Ollama.
2. In PitEngineer, open **Settings → AI Provider**, choose a preset or **OpenAI-Compatible**, and configure the Base URL (e.g., `https://api.openai.com/v1` or `https://api.deepseek.com`).
3. Enter a compatible **Chat Completions model ID** and your **API key**, enable **Use model for complex questions and report wording**, then click **Apply Settings**.

> API keys are kept for the current session only (never written to settings or logs). Re-enter after restarting and keep keys out of GitHub, screenshots, and feedback logs.

### Option 2: Build from Source

Prerequisites: Windows 10/11 (x64) and [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (plus Python 3.10+ and FFmpeg if running the local speech runtime).

```powershell
# Build the entire solution with warnings as errors
dotnet build iRacingRaceEngineer.sln -warnaserror

# Run all 100 deterministic smoke tests (SDK, strategy, Race Intelligence, Dual SQLite & safety guards)
dotnet run --project tests/RaceEngineer.SmokeTests/RaceEngineer.SmokeTests.csproj

# Launch the WPF desktop application
dotnet run --project src/RaceEngineer.App/RaceEngineer.App.csproj
```

Optional Python speech contract and safety tests (pretrained speech weights are not checked into Git; see `voice-server/README.md`):

```powershell
cd voice-server
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r requirements.txt
.\.venv\Scripts\python.exe -m unittest discover -s tests
```

---

## What Can You Ask?

> The questions below are examples, not rigid commands—both English and Chinese are supported. Whether a reply includes exact numbers depends on game data availability, connection freshness, accumulated valid observations, and whether an online LLM is configured.

### Examples During a Race

These flows come from driver feedback and regression cases. Each arrow represents a follow-up after receiving a reply—you do not need to ask everything at once. They illustrate intended usage rather than a guarantee that every arbitrary phrasing works in every scenario.

**Chasing the car ahead: check the gap, then the opportunity**

> "What's the gap to the car ahead?" → "Can I catch him?" → "At which corner am I slower than the car ahead?"

Gap, relative pace, and corner losses are separate pieces of information. The app checks live gaps and valid lap observations independently; a gap alone never promises a catch.

**Watching the car behind: more than just the gap**

> "What's the gap behind?" → "Is he closing on us?" → "At which corner does he have the biggest advantage?"

Follow-ups rely on recent topic context. When switching targets, saying "the car behind" explicitly is clearer than just "him".

**Deciding when to pit: more than checking fuel remaining**

> "Can we make the finish on this fuel?" → "Can I do one more lap before pitting?" → "How many litres do we need at the next stop?"

These are separate strategy queries requiring live fuel, clean consumption data, and race progress. Asking how much fuel to add never performs refuelling.

**Checking the effect of a tyre change: more than asking whether it is raining**

> "Are dry tyres still suitable?" → "Have we reached the dry-to-wet crossover?" → "Has anyone switched tyre type, and how is their pace after the stop?"

Assessing a tyre switch requires valid observed lap times. Rain or a single car pitting is not enough to establish a pace advantage.

**Asking about specific opponents: identify the comparison**

> "What is the gap between P1 and P2?"
>
> "Compare the last lap times of P1 and P12." → "And P12—how does that compare with his previous lap?"

In multiclass races, specify the class (e.g., *"the class leader"*). Mid-sentence self-corrections (such as *"first—no, second place"*) are still being improved and are not yet guaranteed reliable.

**Car feedback and setup follow-ups do not imply vehicle control**

> "The rear tyres are struggling."
>
> "What is my brake bias?" → "Adjust it for me."

Subjective feedback receives a brief acknowledgement without inventing tyre-temperature or wear diagnoses. Brake bias is read-only; requests to adjust it explain that the driver must make the change manually.

---

### Fuel and Pit Stops

| Query | Example Questions |
|---|---|
| Current fuel and estimated laps remaining | "How much fuel is left?" "How many laps can we do on this fuel?" |
| Whether fuel is sufficient to finish | "Can we finish on this fuel?" |
| Whether you can stay out for another lap | "Can we stay out one more lap?" |
| Whether a stop is needed now | "Should we pit now?" "Do we need to pit this lap?" |
| Pit window | "What is our pit window?" |
| Suggested fuel addition at the next stop | "How much fuel should we add?" |

Fuel range, refuel targets, and pit windows use clean-lap EWMA consumption and race progress (unreported all-zero spectator or teammate-driving fuel frames stay unknown rather than reporting `0.0 L`). When valid laps or pit-loss data are missing, advice stays conservative. Pit advice never executes pit services.

### Lap Times, Target Pace, and History

| Query | Example Questions |
|---|---|
| Suggested current race pace (Push / Race / Save) | "What is my target pace?" |
| Recent lap times compared with the target | "How far off target am I?" |
| Personal sector performance trends | "Which sector have I slowed down in recently?" "Are my sectors getting worse?" |
| Historical lap lists & cross-lap SQL queries | "List my last 3 completed laps including invalid laps." "Which of my last 3 laps was fastest?" |

Target pace and trends require valid historical samples (low-sample targets are explicitly marked provisional) and do not diagnose the root cause of a slowdown.

### Nearby Cars, Positions, and Catching Opponents

| Query | Example Questions |
|---|---|
| Your class position | "What is my class position?" |
| Gaps to the cars ahead and behind | "What's the gap ahead?" "What's the gap behind?" |
| Relative pace of nearby cars | "How much faster per lap is the car ahead?" "Is the car behind closing?" |
| Catch estimates based on gaps and valid pace | "Can I catch the car ahead?" "Will the car behind catch me?" |
| Corner performance compared with nearby cars | "At which corners am I slower than the car ahead?" "Where is the car behind gaining on me?" |
| Comparison at a specific corner | "How much slower am I than the car ahead at Turn 3?" |

A gap is not a pace difference. Generic front/rear queries keep opponents anonymous by default. Corner comparisons require matched track records and valid samples for both cars—loss locations are never invented.

### Corner Reports and Track Coverage

The built-in dataset contains **260 iRacing track/layout entries and 2,283 corner and landmark records**. Separate layouts at the same circuit count individually and do not imply live-race validation on every layout.

When the current layout matches and valid samples exist for both cars, the application can:

- Report major corner time losses relative to the car ahead or behind on demand (via 60 Hz landmarks and SQLite `v_matched_corners`).
- Name specific corner numbers or landmarks rather than only whole-lap deltas.
- Answer specific-corner queries such as *"How much slower am I than the car ahead at Turn 3?"* or *"Where am I losing time to the car ahead?"*
- Proactively announce significant corner losses when automatic reports are enabled and conditions are met.

Corner deltas reflect observed segment records, not next-lap predictions or confirmed braking/line/tyre causes.

### Specific Cars and Same-Class Opponents

You can query cars by class position, car number, or explicit identity:

- *"What was the class leader's last lap?"* / *"What was P2's last lap?"*
- *"What is the gap between P2 and me?"* / *"What is the gap between P1 and P2?"*
- *"Who is driving car number 12?"*
- *"Is the car ahead on dry or wet tyres?"* / *"Is third place in our class in the pits?"*

Supported fields include driver name, car number, class/overall position, last lap time, lap number, time/lap gap to player, pit status, known dry/wet tyre category, and pair gaps between two selected cars. Full opponent vehicle telemetry is not available.

### Weather, Track Surface, and Wind

| Query | Example Questions |
|---|---|
| Current weather and rainfall | "Is it raining now?" "How heavy is the rain?" |
| Track surface wetness | "How wet is the track?" "What are the track conditions?" |
| Air and track temperatures | "What is the track temperature?" "What is the air temperature?" |
| Wind speed, direction & car-relative wind | "How strong is the wind?" "Which direction is it coming from?" |

Replies use live available weather observations and do not forecast future rainfall or corner-by-corner instantaneous grip.

### Dry Tyres, Wet Tyres, and Post-Switch Performance

| Query | Example Questions |
|---|---|
| Current dry/wet tyre suitability | "Should we use dry or wet tyres now?" "Should we stay on slicks?" |
| Observed dry/wet tyre pace difference | "How much faster are wet tyres than dry tyres now?" |
| First observed same-class car to switch tyres | "Who switched to wet tyres first?" |
| Observed lap times after a tyre switch | "How are the cars that switched to wets performing?" |

Pace comparisons use valid observed laps only (skipping out-laps). Radio categories are normalized to Dry/Wet without unsupported wet-permission claims, and subjective sliding complaints are never turned into fake tyre-wear diagnoses.

### Car Setup, Top Speed, and Repairs

| Query | Example Questions |
|---|---|
| Brake bias | "What is my brake bias?" |
| Known rear wing setting or angle | "What is my rear wing setting?" |
| Top speed (current lap, previous lap, or session) | "What was my top speed last lap?" "What is my top speed so far this lap?" |
| Current vs. previous lap top speed | "How much higher is this lap's top speed than last lap's?" |
| Available damage and repair status | "Is there any damage that needs repairs?" |
| Remaining required/optional repair timers | "How long is left on required repairs?" "How long will optional repairs take?" |

Exposed setup channels vary by car; wing setting indexes are never converted to fake angles, and loaded setup values are labelled separately from live adjustments. Top speed is observed at 60 Hz across valid on-track running. Repair timers require pit-road presence, an active repair flag, and a valid timer. Missing oil/tyre temperatures, pressures, or component damage are never guessed.

### Session Progress, Stints, Debrief, and Incident Points

| Query | Example Questions |
|---|---|
| Current session type and lap number | "What session is this?" "What lap am I on?" |
| Race time or estimated laps remaining | "How much time is left?" "How many laps remain?" |
| Observed laps in the current stint | "How many laps have we done in this stint?" |
| Personal or car-total incident points | "How many incident points do I have?" "What is our car's total incident count?" |
| Remaining margin to a known incident limit | "How many incident points remain before the limit?" |
| Observed session summary | "Race debrief" |

Timed races report both formatted remaining time and estimated remaining laps. Personal and team incident counts remain separate; unknown penalty thresholds are never replaced with the disqualification limit.

---

## Follow-Ups, Feedback, and Conversation

Brief follow-ups work within the same topic window (45 seconds / 2 laps):

> "What's the gap ahead?" → "Is he faster than me?" → "What about the car behind?"

- Follow-up memory retains topic and target references only; every fact and number is recomputed from the latest snapshot or SQLite.
- For 30 seconds after a rear-pressure report, you can ask directly *"Where is he gaining?"* or *"How close is he?"*
- If a car target was misrecognized, you can say *"I meant P1"* or *"I meant the car behind"*.
- Subjective driving feedback (*"the rear is sliding"*, *"the car is understeering"*) is acknowledged concisely rather than treated as a telemetry diagnosis.
- PitEngineer is a focused race engineer, not a general-purpose trivia chatbot.

---

## Queries vs. Actions

Almost all capabilities are strictly read-only advice: asking how much fuel to add never refuels the car, and asking about brake bias never changes setup.

The sole permitted pit-service command is an opt-in experimental feature: **preparing dry or wet tyres for the next pit stop**.

### Preparing Dry/Wet Tyres for the Next Stop

Once explicitly enabled in Settings, you can say:

- *"Prepare dry tyres for the next stop."*
- *"Prepare wet tyres for the next stop."*

The engineer asks for confirmation first. Only after a second explicit confirmation—with fresh live telemetry and an eligible car/session state—does the app send the iRacing next-stop four-tyre broadcast command and record an audit entry. Automatic refuelling, fast repairs, steering, throttle, braking, and vehicle setup control remain completely outside scope.

---

## Ongoing Monitoring and Automatic Reports

When automatic reports are enabled in Settings, the app continuously evaluates race changes at 4 Hz alongside 60 Hz hazard monitors and speaks only when worthwhile changes occur—**without activating the microphone or STT**.

**Automatic reports are event-driven, not fixed-interval status readouts.** The radio stays quiet when nothing meaningful changes; press **F10** or ask *"How is the race going?"* anytime for an immediate summary.

### Events Eligible for Proactive Reporting

| Type | Changes That May Be Announced |
|---|---|
| Fuel risk | Fuel enters critical range or valid data shows insufficient fuel to finish |
| Catching the car ahead | Valid gap and pace records show significant progress toward the car ahead |
| Pressure from behind | The car behind closes significantly or creates sustained pace pressure |
| Changes to nearby cars | Confirmed change in the adjacent same-class car ahead or behind |
| Corner losses | Significant time loss relative to the car ahead or behind at matched corners |
| Sector pressure | Sustained or repeated gains by the car behind in official timing sectors |
| Position changes | Confirmed class-position gain or loss with the new position |
| Nearby pit activity | A nearby same-class opponent enters the pits or a pit-window pattern emerges |
| Pit-cycle situation | Estimated net class-position change when enough observations exist |
| Unusual opponent behaviour | Same-class opponent losing multiple positions (without asserting a crash or mechanical failure) |
| Multiclass traffic | Approaching faster-class traffic when determinable |
| Weather changes | Meaningful transitions such as rain starting, wetness shifts, or rain stopping |
| Dry/wet tyre pace changes | Valid records show a shift in dry vs. wet tyre pace advantage |
| Tyre changes | First observed same-class dry/wet switch and its first valid post-stop lap comparison |
| Repeated corner issues | Repeated off-tracks (3 consecutive laps), wet multi-car off-track corner risk, or repeated high-ABS braking (2 consecutive laps) |
| Incident-point reminders | Escalating warnings at 10 / 4 / 1 remaining points before a known session limit |
| Hazards ahead | 60 Hz detection of a stopped/slow vehicle (<5 m/s) roughly 2–18 seconds ahead |

### When Does It Speak, and When Does It Stay Quiet?

- **Races** enable the full event-reporting set; **Qualifying** allows selected weather, track-limit, and safety reminders; **Practice** keeps event reporting silent.
- All automatic events share a **60-second global cooldown** and duplicate suppression.
- Each report stays concise rather than reading out every telemetry channel.
- Active PTT or report interactions pause new automatic reports; automatic reporting never starts the mic.
- Yellow flags, pit lane, stale telemetry (`> 500 ms`), or insufficient samples suppress relevant alerts; corner ABS and track-limit reminders wait until off-brake / rejoined to avoid mid-corner distraction.
- Pit patterns, catch windows, and net positions are observation-based estimates, not guaranteed outcomes.

---

## Reports and Other Interface Features

- **Dedicated report hotkey (F10)**: Request a race summary without opening the microphone.
- **Automatic reports**: Event-driven monitoring under the scope and cooldown rules above.
- **Corner reports**: On-demand or proactive reporting of major corner losses when layout and samples match.
- **Radio log & subtitle overlay**: Full Q&A log on the driving screen plus an optional transparent, always-on-top, click-through subtitle overlay.
- **Practice pit-loss benchmark**: Optional practice-session recording of total pit time loss and fuel added after a clean reference lap.
- **Custom hotkeys**: Configure PTT and report keys independently.
- **Independent bilingual settings**: Separate UI, STT, and TTS/answer language controls.
- **Local recording, replay & SQLite history**: Replay recorded sessions with a seekable timeline and inspect/export anonymized closed-session SQLite archives.

---

## Model Services and Local Speech

- **Replaceable LLM**: Works with any OpenAI-compatible cloud or local model endpoint (OpenAI, DeepSeek, Qwen, Gemini, Ollama, etc.) depending on endpoint compatibility and JSON support.
- **Local speech runtime**: Default installers use **faster-whisper** (with optional streaming **Sherpa ONNX**) for STT, **MeloTTS** (and optional CPU ONNX **MOSS-TTS-Nano**) for Chinese TTS, **Piper** (or Kokoro) for English TTS, and **FFmpeg** for radio FX.
- **Online vs. offline boundary**: Local speech does not mean every feature runs offline—online LLM reasoning requires internet access and your own credentials (no API keys are bundled). Without network access or on provider timeout, local intent routing and templates take over cleanly.

---

## Requirements and Data Handling

- Windows 10 / 11 (x64) and a local installation of iRacing.
- Microphone and headphones or speakers for voice interaction.
- Initial local speech model loading takes memory and warm-up time; wait until ready.
- Fuel, pace, corner, and trend analytics require sufficient valid race observations.
- Speech recognition and synthesis run locally. When an online LLM is enabled, only the question and compact processed race facts (or read-only SQL rows) are sent—raw 60 Hz telemetry, SessionInfo YAML, and microphone audio never leave the machine.

---

## Known Limitations

- Feature coverage does not guarantee every natural-language phrasing is recognized accurately.
- Specific-car queries, mid-sentence spoken corrections, complex follow-ups, and repeat commands still have known edge cases.
- Missing, stale (`> 500 ms`), or insufficient data results in explicit unknown or provisional responses.
- Live tyre temperature, tyre wear, and detailed mechanical damage diagnostics are not provided without supporting telemetry.
- Subjective driver complaints are never treated as proof of tyre state or mechanical failure.
- Steering-wheel buttons, every audio device, and all live racing scenarios have not been exhaustively validated.
- PitEngineer provides advisory information only and does not replace driver judgement.

---

## Repository Layout

```text
PitEngineer/
├── src/
│   ├── RaceEngineer.App/          # WPF driving UI, hotkeys, subtitle overlay & local voice runtime
│   ├── RaceEngineer.Application/  # Coordinator, Dual SQLite v2 query engine, validation & 300ms cues
│   ├── RaceEngineer.Core/         # Dynamic SDK reader, RaceSnapshot, StrategyEngine & RaceIntelligenceStore
│   └── RaceEngineer.Persistence/  # winsqlite3 Dual SQLite (WAL + :memory:), 16 views & Authorizer guard
├── tests/
│   └── RaceEngineer.SmokeTests/   # 100 deterministic tests (strategy, SDK, Dual SQLite, safety)
├── voice-server/                  # Local STT / TTS / E5 embedding workers & Python safety tests
├── docs/
│   ├── diagrams/                  # Bilingual light/dark architecture SVGs & interactive HTML viewers
│   └── radio-reply-language-standard.md
├── scripts/                       # Track-landmark import script
├── THIRD_PARTY_NOTICES.md         # Third-party libraries and model notices
└── LICENSE                        # GNU General Public License v3.0
```

---

## Downloads, Feedback & License

- **Downloads**: Grab builds from [Releases](https://github.com/antKaI117/PitEngineer/releases) or build from source above.
- **Feedback**: When filing an issue, include app version, language, input mode, original question, expected vs. actual reply, plus car/track context if possible. Always redact API keys, tokens, or private logs first.
- **Maintenance & License**: PitEngineer is developed and maintained by **antKal117** and open-sourced under the **GNU General Public License v3.0 or later (`GPL-3.0-or-later`)** — see [LICENSE](LICENSE). Third-party libraries, speech engines, and model weights remain under their respective licenses; see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
