"""Real local E5 observations for the bilingual application routing harness; no cloud calls."""
import argparse
import json
import time
from dataclasses import asdict
from pathlib import Path

from voice_server.semantic_intent import SemanticIntentService


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("questions", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--model", required=True)
    args = parser.parse_args()
    service = SemanticIntentService(args.model)
    started = time.perf_counter()
    service.warmup()
    if not service.available:
        raise RuntimeError(service.status)
    warmup_ms = (time.perf_counter() - started) * 1000
    questions = json.loads(args.questions.read_text(encoding="utf-8"))
    observations = {question: asdict(service.classify(question)) for question in dict.fromkeys(questions)}
    args.output.write_text(json.dumps({"warmup_ms": warmup_ms, "observations": observations}, ensure_ascii=False, indent=2), encoding="utf-8")
    print(f"Real E5 CPU classifications: {len(observations)}; model warmup {warmup_ms:.1f} ms")


if __name__ == "__main__":
    main()
