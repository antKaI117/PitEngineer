from __future__ import annotations

import argparse
import asyncio
import json
import shutil
import subprocess
import tempfile
import time
from datetime import datetime, timezone
from pathlib import Path

import numpy as np

from voice_server.contracts import (
    AllowedNumber,
    RaceContext,
    ToolResult,
    VoiceQueryTelemetry,
    VoiceToolBundle,
)
from voice_server.pipeline import VoicePipeline
from voice_server.services import Settings


ROOT = Path(__file__).resolve().parent
CASES = (
    ("short", "Fuel status?", "fuel"),
    ("short", "Gap ahead?", "car_ahead"),
    ("short", "Gap behind?", "car_behind"),
    ("short", "Target pace?", "pace_race"),
    ("short", "Pit window?", "pit_window"),
    ("short", "Is it raining?", "weather"),
    ("short", "Stay on slicks?", "tyres"),
    ("short", "Class position?", "position"),
    ("short", "Any damage?", "repairs"),
    ("short", "Who are you?", "identity"),
    ("long", "Give me the current fuel status and tell me roughly how many laps this tank should still cover.", "fuel"),
    ("long", "How far away is the car directly ahead of us, and what is the most important gap information right now?", "car_ahead"),
    ("long", "Check the car behind and tell me how much breathing room I currently have before I need to worry.", "car_behind"),
    ("long", "What race pace should I target through this part of the stint while keeping the car consistent and under control?", "pace_race"),
    ("long", "When does our expected pit window open and close based on the fuel information you currently have available?", "pit_window"),
    ("long", "Tell me what the weather is doing, whether rain is falling, and what the current track condition looks like.", "weather"),
    ("long", "Given the light rain and mostly dry surface, should I remain on the current slick tyres for the moment?", "tyres"),
    ("long", "Where are we currently running in our class, and which class position are we holding at this moment?", "position"),
    ("long", "Check the available damage and repair telemetry and tell me whether there is anything important that needs attention.", "repairs"),
    ("long", "Remind me who you are and what kind of race engineering information you can provide over the radio.", "identity"),
)


def number(identifier: str, value: float, unit: str, display: str, *forms: str) -> AllowedNumber:
    return AllowedNumber(id=identifier, value=value, unit=unit, display=display, accepted_forms=list(forms))


def bundle(intent: str, tool_name: str, fields: dict[str, object], allowed: list[AllowedNumber]) -> VoiceToolBundle:
    return VoiceToolBundle(
        intent=intent,
        tool_result=ToolResult(tool_name=tool_name, fields=fields, confidence=.9, warnings=[]),
        allowed_numbers=allowed,
    )


def telemetry(request_id: str) -> VoiceQueryTelemetry:
    tools = {
        "fuel": bundle("FuelStatus", "get_fuel_status", {
            "fuel_liters": 28.2, "estimated_laps": 11.3, "burn_liters_per_lap": 2.5,
        }, [
            number("fuel_liters", 28.2, "liters", "28.2", "28.2"),
            number("estimated_laps", 11.3, "laps", "11.3", "11.3"),
            number("burn_liters_per_lap", 2.5, "liters_per_lap", "2.5", "2.5"),
        ]),
        "car_ahead": bundle("CarAhead", "get_car_ahead", {
            "gap_seconds": 2.9, "car_number": "03", "same_class": True,
        }, [number("gap_seconds", 2.9, "seconds", "2.9", "2.9"), number("car_number", 3, "identifier", "03", "03", "3")]),
        "car_behind": bundle("CarBehind", "get_car_behind", {
            "gap_seconds": 2.4, "car_number": "06", "same_class": True,
        }, [number("gap_seconds", 2.4, "seconds", "2.4", "2.4"), number("car_number", 6, "identifier", "06", "06", "6")]),
        "pace_race": bundle("PaceTarget", "get_pace_target", {
            "target_lap_seconds": 96.207, "pace_mode": "race",
        }, [number("target_lap_seconds", 96.207, "lap_time", "1:36.207", "1:36.207")]),
        "pit_window": bundle("PitWindow", "get_pit_window", {
            "pit_window_open_lap": 49, "pit_window_close_lap": 51, "box_now": False,
        }, [number("pit_window_open_lap", 49, "lap", "49", "49"), number("pit_window_close_lap", 51, "lap", "51", "51")]),
        "weather": bundle("Weather", "get_weather", {
            "is_raining_on_track": True, "is_wet": False, "rain_intensity": "light",
            "track_wetness": "mostly_dry", "air_temperature_c": 20.4, "track_temperature_c": 31.2,
        }, [number("air_temperature_c", 20.4, "celsius", "20.4", "20.4"), number("track_temperature_c", 31.2, "celsius", "31.2", "31.2")]),
        "tyres": bundle("TyreRecommendation", "get_tyre_recommendation", {
            "recommended_tyre_type": "dry", "current_tyre_type": "dry", "should_change": False,
            "track_wetness": "mostly_dry", "rain_intensity": "light",
        }, []),
        "position": bundle("ClassPosition", "get_class_position", {
            "class_position": 25, "overall_position": 25, "class_name": "GT3",
        }, [number("class_position", 25, "position", "25", "25"), number("overall_position", 25, "position", "25", "25")]),
        "repairs": bundle("Repairs", "get_repairs", {
            "required_seconds": None, "optional_seconds": None, "remaining_seconds": None,
        }, []),
        "identity": bundle("EngineerIdentity", "get_engineer_identity", {
            "role": "AI race engineer", "capabilities": ["fuel", "pace", "traffic", "weather", "tyres", "repairs"],
        }, []),
    }
    return VoiceQueryTelemetry(
        schema_version="1.1",
        request_id=request_id,
        language="en",
        snapshot_timestamp_utc=datetime.now(timezone.utc).isoformat(),
        race_context=RaceContext(
            session_type="Race", session_phase="Racing", track_name="Latency Test Circuit",
            track_config_name="", current_lap=42, laps_remaining=73, time_remaining_seconds=4269.6,
            overall_position=25, class_position=25, player_class="GT3", on_pit_road=False, data_age_ms=0,
        ),
        tools=tools,
    )


def convert(source: Path, destination: Path, ffmpeg: str) -> None:
    subprocess.run([
        ffmpeg, "-hide_banner", "-loglevel", "error", "-y", "-i", str(source),
        "-ar", "16000", "-ac", "1", "-c:a", "pcm_s16le", str(destination),
    ], check=True)


def summarize(rows: list[dict[str, object]]) -> dict[str, object]:
    def group(name: str) -> dict[str, object]:
        selected = [row for row in rows if row["length"] == name]
        totals = np.array([float(row["totalMs"]) for row in selected])
        return {
            "cases": len(selected),
            "averageMs": round(float(np.mean(totals)), 1),
            "medianMs": round(float(np.median(totals)), 1),
            "p95Ms": round(float(np.percentile(totals, 95)), 1),
            "maxMs": round(float(np.max(totals)), 1),
            "averageStagesMs": {
                stage: round(float(np.mean([float(row["stagesMs"].get(stage, 0)) for row in selected])), 1)
                for stage in ("stt", "intent", "llm", "tts", "fx")
            },
        }

    totals = np.array([float(row["totalMs"]) for row in rows])
    return {
        "cases": len(rows),
        "averageMs": round(float(np.mean(totals)), 1),
        "medianMs": round(float(np.median(totals)), 1),
        "p95Ms": round(float(np.percentile(totals, 95)), 1),
        "maxMs": round(float(np.max(totals)), 1),
        "short": group("short"),
        "long": group("long"),
    }


async def run(args: argparse.Namespace) -> int:
    pipeline = VoicePipeline(Settings.from_environment())
    await pipeline.warmup()
    rows: list[dict[str, object]] = []
    with tempfile.TemporaryDirectory(prefix="race-engineer-e2e-") as temp:
        root = Path(temp)
        fixtures: list[Path] = []
        # Fixture generation is deliberately outside the timed pipeline.
        for index, (_, question, _) in enumerate(CASES, 1):
            raw = root / f"input-{index:02d}-raw.wav"
            wav = root / f"input-{index:02d}.wav"
            await pipeline._tts.synthesize(question, str(raw), "en")
            convert(raw, wav, args.ffmpeg)
            fixtures.append(wav)

        for index, ((length, question, expected_tool), wav) in enumerate(zip(CASES, fixtures), 1):
            output = root / f"result-{index:02d}"
            output.mkdir()
            started = time.perf_counter()
            result = await pipeline.process(str(wav), telemetry(f"e2e-{index:03d}-latency"), str(output))
            total_ms = round((time.perf_counter() - started) * 1000, 1)
            row = {
                "index": index,
                "length": length,
                "question": question,
                "transcript": result.transcript,
                "expectedTool": expected_tool,
                "answer": result.engineer_text,
                "stagesMs": result.timings_ms,
                "totalMs": total_ms,
                "playbackMeasurement": "reply WAV ready; playback call can start",
            }
            rows.append(row)
            print(json.dumps(row, ensure_ascii=False, separators=(",", ":")), flush=True)

    summary = summarize(rows)
    target = Path(args.output).resolve()
    target.parent.mkdir(parents=True, exist_ok=True)
    target.write_text(json.dumps({"summary": summary, "results": rows}, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps({"summary": summary}, ensure_ascii=False, separators=(",", ":")))
    return 0


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Benchmark STT start through TTS/radio audio becoming playback-ready.")
    parser.add_argument("--ffmpeg", required=True)
    parser.add_argument("--output", required=True)
    return parser.parse_args()


if __name__ == "__main__":
    raise SystemExit(asyncio.run(run(parse_args())))
