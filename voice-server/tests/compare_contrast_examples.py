"""Compare fixed bilingual questions using real E5; no cloud or threshold changes."""
import argparse
import gc
import hashlib
import json
import re
from pathlib import Path
from voice_server.semantic_intent import SemanticIntentService


def normalize(text):
    return re.sub(r"[\W_]+", "", text.casefold())


def compatible(actual, expected):
    return actual == expected or (expected, actual) in {
        ("Damage", "Repairs"), ("Repairs", "Damage"), ("TrackState", "Weather")}


def evaluate(path, model, cases, additions):
    service = SemanticIntentService(str(model), str(path))
    service.warmup()
    if not service.available:
        raise RuntimeError(service.status)
    rows = []
    cache = {}
    for case in cases:
        text = case["question"]
        if text not in cache:
            cache[text] = service.classify(text)
        result = cache[text]
        top = result.candidates[0][0]
        threshold = .04 if top in {"BoxNow", "CanFinish", "CanStayOut", "ShouldPit"} else .03
        accepted = result.accepted and result.score >= .80 and result.margin >= threshold
        eligible = case["prior"] is None and case["fixture"] is None and case["expected"] not in {
            "Repeat", "Cancel", "IncidentStatus", "DriverFeedback"}
        rows.append(dict(id=case["Id"], language=case["language"], question=text,
                         expected=case["expected"], eligible=eligible, top=top,
                         accepted=accepted, correct=compatible(top, case["expected"]),
                         score=result.score, margin=result.margin, candidates=result.candidates,
                         overlaps_additions=normalize(text) in additions))
    summaries = {}
    for language in ("zh-CN", "en"):
        selected = [r for r in rows if r["language"] == language and r["eligible"]]
        summaries[language] = dict(count=len(selected),
            top1_correct=sum(r["correct"] for r in selected),
            correct_accepted=sum(r["accepted"] and r["correct"] for r in selected),
            wrong_accepted=sum(r["accepted"] and not r["correct"] for r in selected),
            deferred=sum(not r["accepted"] for r in selected))
    del service
    gc.collect()
    return dict(sha256=hashlib.sha256(path.read_bytes()).hexdigest(), summary=summaries, rows=rows)


def main():
    p = argparse.ArgumentParser()
    for name in ("before", "after", "cases", "model", "output"):
        p.add_argument("--" + name, required=True, type=Path)
    args = p.parse_args()
    before = json.loads(args.before.read_text(encoding="utf-8-sig"))
    after = json.loads(args.after.read_text(encoding="utf-8-sig"))
    texts = lambda entries: {normalize(t) for e in entries for t in e["examples"]}
    added = texts(after) - texts(before)
    cases = json.loads(args.cases.read_text(encoding="utf-8-sig"))["results"]
    output = {"scope": "Frozen text E5 comparison. Context-dependent and explicit bypass cases excluded from accuracy denominator; no provider/STT/TTS accuracy claim.",
              "added_examples": len(added), "test_rows": len(cases),
              "unique_questions": len({c["question"] for c in cases})}
    for name, path in (("before", args.before), ("after", args.after)):
        output[name] = evaluate(path, args.model, cases, added)
        print(name, json.dumps(output[name]["summary"]), flush=True)
    args.output.write_text(json.dumps(output, ensure_ascii=False, indent=2), encoding="utf-8")


if __name__ == "__main__":
    main()
