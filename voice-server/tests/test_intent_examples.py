import json
import unittest
from pathlib import Path


class IntentExampleCatalogueTests(unittest.TestCase):
    def test_correction_holdout_is_independent_of_examples(self):
        root = Path(__file__).parents[1]
        catalogue = json.loads((root / "voice_server/intent_examples.json").read_text(encoding="utf-8"))
        holdout = json.loads((Path(__file__).with_name("data") / "intent_correction_holdout.json").read_text(encoding="utf-8"))
        normalize = lambda value: " ".join(value.casefold().split())
        training = {normalize(text) for item in catalogue for text in item["examples"]}
        seen = set()
        for item in holdout:
            text = normalize(item["text"])
            self.assertNotIn(text, training, "Do not train on held-out correction questions")
            self.assertNotIn(text, seen)
            seen.add(text)
            self.assertIn(item["intent"], {entry["intent"] for entry in catalogue})
        corrections = [item for item in holdout if item["group"] == "correction"]
        self.assertEqual({"CarAhead", "CarBehind", "ClassFieldQuery"}, {item["intent"] for item in corrections})

    def test_catalogue_has_unique_bilingual_examples_and_intents(self):
        path = Path(__file__).parents[1] / "voice_server" / "intent_examples.json"
        catalogue = json.loads(path.read_text(encoding="utf-8"))
        intents = set()
        examples = set()
        for entry in catalogue:
            self.assertNotIn(entry["intent"], intents)
            intents.add(entry["intent"])
            self.assertTrue(any(any("\u4e00" <= c <= "\u9fff" for c in s) for s in entry["examples"]), entry["intent"])
            self.assertTrue(any(s.isascii() for s in entry["examples"]), entry["intent"])
            for sentence in entry["examples"]:
                normalized = " ".join(sentence.casefold().split())
                self.assertTrue(normalized)
                self.assertNotIn(normalized, examples, f"Duplicate across catalogue: {sentence}")
                examples.add(normalized)
