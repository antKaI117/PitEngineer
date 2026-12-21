from __future__ import annotations

import argparse
import asyncio
import json
import re
import shutil
import subprocess
import tempfile
import wave
from dataclasses import replace
from pathlib import Path

from voice_server.semantic_intent import SemanticIntentService
from voice_server.services import (
    Settings,
    SherpaSpeechToTextService,
    SpeechSynthesisService,
    normalize_racing_transcript,
)


ROOT = Path(__file__).resolve().parent
MIXED_CASES = (
    ("P one 的 gap 還有多少", "ClassFieldQuery"),
    ("P two 上一圈 pace 是多少", "ClassFieldQuery"),
    ("car ahead 的 gap 是多少", "CarAhead"),
    ("car behind 正在 closing 嗎", "RelativePaceBehind"),
    ("現在 target pace 是多少", "PaceTarget"),
    ("fuel 還有多少", "FuelStatus"),
    ("pit window 是什麼時候", "PitWindow"),
    ("這一圈要不要 box", "BoxNow"),
    ("wet tyres 比 dry tyres 快多少", "TyrePaceComparison"),
    ("current stint 跑了多少圈", "StintStatus"),
    ("repair 還要多久", "Repairs"),
    ("headwind 會影響哪個彎", "Wind"),
    ("前車的 last lap 是多少", "CarAhead"),
    ("我們的 class position 是多少", "ClassPosition"),
    ("還有多少 laps remaining", "SessionRemaining"),
    ("後車是不是正在追近", "RelativePaceBehind"),
    ("我可以 stay out one more lap 嗎", "CanStayOut"),
    ("car ahead 哪些 corners 比我快", "CornersAhead"),
    ("car behind 哪些 corners 比我快", "CornersBehind"),
)

TRADITIONAL_TO_SIMPLIFIED = str.maketrans({
    "餘": "余", "勢": "势", "況": "况", "賽": "赛", "狀": "状", "個": "个",
    "車": "车", "現": "现", "麼": "么", "還": "还", "頭": "头", "離": "离",
    "這": "这", "數": "数", "濕": "湿", "氣": "气", "號": "号", "組": "组",
    "別": "别", "後": "后", "進": "进", "應": "应", "該": "该", "夠": "够",
})


def normalized(value: str) -> str:
    value = value.translate(TRADITIONAL_TO_SIMPLIFIED)
    return "".join(character.lower() for character in value if character.isalnum())


def similarity(expected: str, actual: str) -> float:
    left, right = normalized(expected), normalized(actual)
    if not left:
        return 1.0 if not right else 0.0
    if not right:
        return 0.0
    previous = list(range(len(right) + 1))
    for row, left_character in enumerate(left, start=1):
        current = [row]
        for column, right_character in enumerate(right, start=1):
            current.append(min(
                current[column - 1] + 1,
                previous[column] + 1,
                previous[column - 1] + (left_character != right_character),
            ))
        previous = current
    return max(0.0, 1.0 - previous[-1] / max(len(left), len(right)))


def select_round_robin(rows: list[tuple[str, str]], count: int) -> list[tuple[str, str]]:
    by_intent: dict[str, list[str]] = {}
    for intent, phrase in rows:
        by_intent.setdefault(intent, []).append(phrase)
    selected: list[tuple[str, str]] = []
    while len(selected) < count:
        added = False
        for intent in sorted(by_intent):
            phrases = by_intent[intent]
            if phrases:
                selected.append((phrases.pop(0), intent))
                added = True
                if len(selected) == count:
                    break
        if not added:
            raise ValueError(f"Not enough test phrases to select {count} cases")
    return selected


def build_cases() -> list[tuple[str, str, str]]:
    definitions = json.loads((ROOT / "voice_server" / "intent_examples.json").read_text(encoding="utf-8"))
    chinese: list[tuple[str, str]] = []
    english: list[tuple[str, str]] = []
    for definition in definitions:
        intent = str(definition["intent"])
        for phrase in definition["examples"]:
            target = chinese if re.search(r"[\u3400-\u9fff]", phrase) else english
            target.append((intent, str(phrase)))
    return [
        *((phrase, intent, "zh") for phrase, intent in select_round_robin(chinese, 40)),
        *((phrase, intent, "en") for phrase, intent in select_round_robin(english, 40)),
        *((phrase, intent, "mixed") for phrase, intent in MIXED_CASES),
    ]


def find_ffmpeg() -> Path:
    candidates = list((ROOT / ".venv" / "Lib" / "site-packages" / "imageio_ffmpeg" / "binaries").glob("ffmpeg-*.exe"))
    if candidates:
        return candidates[0]
    system_ffmpeg = shutil.which("ffmpeg")
    if system_ffmpeg:
        return Path(system_ffmpeg)
    raise FileNotFoundError("FFmpeg was not found in the Python runtime or system PATH")


def convert_to_stt_wave(source: Path, destination: Path, ffmpeg: Path) -> None:
    subprocess.run(
        [str(ffmpeg), "-hide_banner", "-loglevel", "error", "-y", "-i", str(source),
         "-ar", "16000", "-ac", "1", "-c:a", "pcm_s16le", str(destination)],
        check=True,
    )


async def synthesize_mixed_wave(
    tts: SpeechSynthesisService,
    phrase: str,
    destination: Path,
    work: Path,
    index: int,
    ffmpeg: Path,
) -> None:
    """Render code-switched text with the matching voice for each language span."""
    spans = [
        span.strip()
        for span in re.findall(r"[\u3400-\u9fff\uff0c\u3002\uff1f\u3001\u55ce]+|[^\u3400-\u9fff\uff0c\u3002\uff1f\u3001\u55ce]+", phrase)
        if span.strip()
    ]
    pcm_parts: list[bytes] = []
    silence = b"\x00\x00" * 640  # 40 ms at 16 kHz, mono PCM16
    for span_index, span in enumerate(spans):
        language = "zh-HK" if re.search(r"[\u3400-\u9fff]", span) else "en"
        raw_part = work / f"{index:03d}-part-{span_index}-raw.wav"
        pcm_part = work / f"{index:03d}-part-{span_index}-16k.wav"
        await tts.synthesize(span, str(raw_part), language)
        convert_to_stt_wave(raw_part, pcm_part, ffmpeg)
        with wave.open(str(pcm_part), "rb") as source:
            pcm_parts.append(source.readframes(source.getnframes()))

    with wave.open(str(destination), "wb") as output:
        output.setnchannels(1)
        output.setsampwidth(2)
        output.setframerate(16000)
        for part_index, pcm in enumerate(pcm_parts):
            if part_index:
                output.writeframes(silence)
            output.writeframes(pcm)


async def transcribe_streaming(service: SherpaSpeechToTextService, wav_path: Path) -> str:
    state = await service.start_stream(streaming=True)
    with wave.open(str(wav_path), "rb") as source:
        if source.getframerate() != 16000 or source.getnchannels() != 1 or source.getsampwidth() != 2:
            raise ValueError("STT fixture must be 16 kHz mono PCM16")
        while data := source.readframes(1600):
            await service.accept_pcm(state, data)
    return await service.finish_stream(state)


async def run(args: argparse.Namespace) -> int:
    model_root = ROOT / "models"
    base = Settings.from_environment()
    settings = replace(
        base,
        stt_engine="sherpa-onnx",
        sherpa_model_dir=str(model_root / "sherpa-onnx-x-asr-480ms-streaming-zipformer-transducer-zh-en-punct-int8-2026-06-05"),
        sherpa_hotwords_path=str(ROOT / "racing-hotwords.txt"),
        sherpa_hotwords_score=2.0,
        sherpa_cpu_threads=args.threads,
        stt_diagnostics_path="",
        english_tts_engine="piper",
        piper_model_zh=str(model_root / "zh_CN-huayan-medium.onnx"),
        piper_model_en=str(model_root / "en_US-kusal-medium.onnx"),
        ffmpeg_executable=args.ffmpeg or str(find_ffmpeg()),
    )
    tts = SpeechSynthesisService(settings)
    stt = SherpaSpeechToTextService(settings)
    semantic = SemanticIntentService(str(model_root / "multilingual-e5-small"))
    await stt.warmup()
    await asyncio.to_thread(semantic.warmup)

    results: list[dict[str, object]] = []
    with tempfile.TemporaryDirectory(prefix="race-engineer-stt-suite-") as directory:
        work = Path(directory)
        for index, (phrase, expected_intent, category) in enumerate(build_cases(), start=1):
            raw_wave = work / f"{index:02d}-raw.wav"
            stt_wave = work / f"{index:02d}-16k.wav"
            if category == "mixed":
                await synthesize_mixed_wave(
                    tts, phrase, stt_wave, work, index, Path(settings.ffmpeg_executable)
                )
            else:
                await tts.synthesize(phrase, str(raw_wave), "en" if category == "en" else "zh-HK")
                convert_to_stt_wave(raw_wave, stt_wave, Path(settings.ffmpeg_executable))
            transcript = await transcribe_streaming(stt, stt_wave)
            intent = await asyncio.to_thread(semantic.classify, normalize_racing_transcript(transcript))
            clean_intent = await asyncio.to_thread(semantic.classify, normalize_racing_transcript(phrase))
            diagnostic = stt.last_diagnostic or {}
            selected = intent.intent if intent.accepted else None
            result = {
                "phrase": phrase,
                "category": category,
                "transcript": transcript,
                "match": round(similarity(phrase, transcript), 4),
                "audioMs": diagnostic.get("audioDurationMs"),
                "sttMs": diagnostic.get("streamingTotalElapsedMs"),
                "finalizationMs": diagnostic.get("finalizationElapsedMs"),
                "realTimeFactor": diagnostic.get("realTimeFactor"),
                "expectedIntent": expected_intent,
                "selectedIntent": selected,
                "intentCorrect": selected == expected_intent,
                "intentMargin": round(intent.margin, 4),
                "top3": [{"intent": name, "score": round(score, 4)} for name, score in intent.candidates],
                "cleanTextSelectedIntent": clean_intent.intent if clean_intent.accepted else None,
                "cleanTextIntentCorrect": clean_intent.intent == expected_intent if clean_intent.accepted else False,
                "cleanTextTop3": [{"intent": name, "score": round(score, 4)} for name, score in clean_intent.candidates],
            }
            results.append(result)
            print(json.dumps(result, ensure_ascii=False, separators=(",", ":")), flush=True)

    def category_summary(category: str) -> dict[str, object]:
        category_results = [item for item in results if item["category"] == category]
        return {
            "cases": len(category_results),
            "exactTranscripts": sum(item["match"] == 1.0 for item in category_results),
            "matchAtLeast80Percent": sum(float(item["match"]) >= .8 for item in category_results),
            "averageMatch": round(sum(float(item["match"]) for item in category_results) / len(category_results), 4),
            "correctIntents": sum(bool(item["intentCorrect"]) for item in category_results),
            "averageFinalizationMs": round(sum(float(item["finalizationMs"] or 0) for item in category_results) / len(category_results), 1),
        }

    summary: dict[str, object] = {
        "cases": len(results),
        "exactTranscripts": sum(item["match"] == 1.0 for item in results),
        "matchAtLeast80Percent": sum(float(item["match"]) >= .8 for item in results),
        "averageMatch": round(sum(float(item["match"]) for item in results) / len(results), 4),
        "correctIntents": sum(bool(item["intentCorrect"]) for item in results),
        "correctCleanTextIntents": sum(bool(item["cleanTextIntentCorrect"]) for item in results),
        "averageSttMs": round(sum(float(item["sttMs"] or 0) for item in results) / len(results), 1),
        "averageFinalizationMs": round(sum(float(item["finalizationMs"] or 0) for item in results) / len(results), 1),
        "averageRealTimeFactor": round(sum(float(item["realTimeFactor"] or 0) for item in results) / len(results), 3),
        "byCategory": {category: category_summary(category) for category in ("zh", "en", "mixed")},
    }
    if args.output:
        output_path = Path(args.output).resolve()
        output_path.parent.mkdir(parents=True, exist_ok=True)
        output_path.write_text(
            json.dumps({"results": results, "summary": summary}, ensure_ascii=False, indent=2),
            encoding="utf-8",
        )
    print(json.dumps({"summary": summary}, ensure_ascii=False, separators=(",", ":")))
    return 0 if summary["matchAtLeast80Percent"] == summary["cases"] else 1


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Generate known race-radio phrases locally and test Sherpa STT plus semantic Top-3.")
    parser.add_argument("--threads", type=int, default=4, choices=range(1, 9))
    parser.add_argument("--output", default="")
    parser.add_argument("--ffmpeg", default="")
    return parser.parse_args()


if __name__ == "__main__":
    raise SystemExit(asyncio.run(run(parse_args())))
