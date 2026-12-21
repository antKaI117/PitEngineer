from __future__ import annotations

import argparse
import asyncio
import json
import tempfile
from dataclasses import replace
from pathlib import Path

from voice_server.semantic_intent import SemanticIntentService
from voice_server.services import (
    Settings,
    SpeechSynthesisService,
    SpeechToTextService,
    normalize_racing_transcript,
)


ROOT = Path(__file__).resolve().parent
CASES = (
    ("前車現在是什麼 pace", "zh-HK", "RelativePaceAhead"),
    ("後車是不是正在逼近", "zh-HK", "RelativePaceBehind"),
    ("賽道開始下雨了嗎", "zh-HK", "Weather"),
    ("雨胎現在快多少", "zh-HK", "TyrePaceComparison"),
    ("what pace is the car ahead running", "en", "RelativePaceAhead"),
    ("is the car behind closing", "en", "RelativePaceBehind"),
    ("has it started raining", "en", "Weather"),
    ("are wet tyres faster now", "en", "TyrePaceComparison"),
    ("P one 的 gap 還有多少", "zh-HK", "ClassFieldQuery"),
    ("前車 pit window 是什麼時候", "zh-HK", "PitWindow"),
)

TRADITIONAL_TO_SIMPLIFIED = str.maketrans({
    "車": "车", "現": "现", "麼": "么", "後": "后", "逼": "逼", "近": "近",
    "賽": "赛", "道": "道", "開": "开", "嗎": "吗", "雨": "雨", "胎": "胎",
    "還": "还", "多": "多", "少": "少", "時": "时", "候": "候",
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


async def run(args: argparse.Namespace) -> int:
    models = ROOT / "models"
    base = Settings.from_environment()
    settings = replace(
        base,
        stt_engine="faster-whisper",
        stt_model=args.model,
        stt_cpu_threads=args.threads,
        stt_beam_size=args.beam_size,
        stt_diagnostics_path="",
        english_tts_engine="piper",
        piper_model_en=str(models / "en_US-kusal-medium.onnx"),
        piper_model_zh=str(models / "zh_CN-huayan-medium.onnx"),
    )
    stt = SpeechToTextService(settings)
    tts = SpeechSynthesisService(settings)
    semantic = SemanticIntentService(str(models / "multilingual-e5-small"))
    await stt.warmup()
    await asyncio.to_thread(semantic.warmup)

    results: list[dict[str, object]] = []
    with tempfile.TemporaryDirectory(prefix="race-engineer-faster-whisper-") as directory:
        work = Path(directory)
        for index, (phrase, tts_language, expected_intent) in enumerate(CASES, start=1):
            wav_path = work / f"{index:02d}.wav"
            await tts.synthesize(phrase, str(wav_path), tts_language)
            transcript = await stt.transcribe(str(wav_path), "auto")
            intent = await asyncio.to_thread(semantic.classify, normalize_racing_transcript(transcript))
            diagnostic = stt.last_diagnostic or {}
            match = similarity(phrase, transcript)
            result = {
                "case": index,
                "phrase": phrase,
                "transcript": transcript,
                "match": round(match, 4),
                "detectedLanguage": diagnostic.get("detectedLanguage"),
                "languageProbability": diagnostic.get("languageProbability"),
                "audioMs": diagnostic.get("audioDurationMs"),
                "sttMs": diagnostic.get("elapsedMs"),
                "realTimeFactor": diagnostic.get("realTimeFactor"),
                "confidenceApprox": diagnostic.get("confidenceApprox"),
                "expectedIntent": expected_intent,
                "selectedIntent": intent.intent if intent.accepted else None,
                "intentCorrect": intent.accepted and intent.intent == expected_intent,
                "intentTop3": [
                    {"intent": name, "score": round(score, 4)} for name, score in intent.candidates
                ],
            }
            results.append(result)
            print(json.dumps(result, ensure_ascii=False, separators=(",", ":")), flush=True)

    summary = {
        "cases": len(results),
        "exact": sum(item["match"] == 1.0 for item in results),
        "matchAtLeast80Percent": sum(float(item["match"]) >= 0.8 for item in results),
        "averageMatch": round(sum(float(item["match"]) for item in results) / len(results), 4),
        "averageSttMs": round(sum(float(item["sttMs"] or 0) for item in results) / len(results), 1),
        "averageRealTimeFactor": round(sum(float(item["realTimeFactor"] or 0) for item in results) / len(results), 3),
        "correctIntents": sum(bool(item["intentCorrect"]) for item in results),
    }
    print(json.dumps({"summary": summary}, ensure_ascii=False, separators=(",", ":")))
    return 0 if summary["matchAtLeast80Percent"] == summary["cases"] else 1


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Generate bilingual radio phrases and benchmark faster-whisper locally.")
    parser.add_argument("--model", default="small")
    parser.add_argument("--threads", type=int, default=8, choices=range(1, 65))
    parser.add_argument("--beam-size", type=int, default=1, choices=range(1, 6))
    return parser.parse_args()


if __name__ == "__main__":
    raise SystemExit(asyncio.run(run(parse_args())))
