"""Offline before/after real-E5 evaluation; never edits the catalogue or calls a provider."""
import argparse
import gc
import hashlib
import json
import time
from pathlib import Path

from voice_server.semantic_intent import SemanticIntentService


def normalized(text):
    return " ".join(text.casefold().split())


def evaluate(model, catalogue, cases):
    definitions = json.loads(catalogue.read_text(encoding="utf-8"))
    training = {normalized(text) for item in definitions for text in item["examples"]}
    overlap = [item["text"] for item in cases if normalized(item["text"]) in training]
    if overlap:
        raise ValueError(f"Holdout examples overlap catalogue: {overlap}")
    service = SemanticIntentService(str(model), str(catalogue))
    started = time.perf_counter()
    service.warmup()
    if not service.available:
        raise RuntimeError(service.status)
    warmup_ms = (time.perf_counter() - started) * 1000
    rows = []
    for case in cases:
        result = service.classify(case["text"])
        top = result.candidates[0][0]
        # Preserve the app's actual stricter gate, not just Python's acceptance flag.
        required = .04 if top in {"BoxNow", "CanFinish", "CanStayOut", "ShouldPit"} else .03
        accepted = result.accepted and result.score >= .80 and result.margin >= required
        rows.append({**case, "top1": top, "score": result.score, "margin": result.margin,
                     "app_accepted": accepted, "correct_top1": top == case["intent"],
                     "correct_accepted": accepted and top == case["intent"],
                     "wrong_accepted": accepted and top != case["intent"],
                     "candidates": result.candidates, "elapsed_ms": result.elapsed_ms})
    del service
    gc.collect()
    groups = {}
    for group in ("correction", "control"):
        selected = [row for row in rows if row["group"] == group]
        groups[group] = {"count": len(selected), "top1_correct": sum(row["correct_top1"] for row in selected),
                         "correct_accepted": sum(row["correct_accepted"] for row in selected),
                         "wrong_accepted": sum(row["wrong_accepted"] for row in selected),
                         "deferred": sum(not row["app_accepted"] for row in selected)}
    return {"catalogue_sha256": hashlib.sha256(catalogue.read_bytes()).hexdigest(),
            "example_count": sum(len(item["examples"]) for item in definitions),
            "warmup_ms": warmup_ms, "summary": groups, "rows": rows}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--before", type=Path, required=True)
    parser.add_argument("--after", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--model", type=Path, default=Path(__file__).parents[1] / "models/multilingual-e5-small")
    args = parser.parse_args()
    cases = json.loads((Path(__file__).with_name("data") / "intent_correction_holdout.json").read_text(encoding="utf-8"))
    result = {}
    for name, catalogue in (("before", args.before), ("after", args.after)):
        result[name] = evaluate(args.model, catalogue, cases)
        print(name, json.dumps(result[name]["summary"], ensure_ascii=False), flush=True)
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding="utf-8")


if __name__ == "__main__":
    main()
