import os
import json
import unittest
from pathlib import Path

from voice_server.semantic_intent import SemanticIntentService


MODEL_DIRECTORY = Path(__file__).parents[1] / "models" / "multilingual-e5-small"


@unittest.skipUnless((MODEL_DIRECTORY / "model_quantized.onnx").is_file(), "semantic intent model is not installed")
class SemanticIntentTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        os.environ["SEMANTIC_INTENT_MODEL"] = str(MODEL_DIRECTORY)
        cls.service = SemanticIntentService()
        cls.service.warmup()
        if not cls.service.available:
            raise RuntimeError(cls.service.status)

    def assert_intent(self, expected: str, question: str) -> None:
        result = self.service.classify(question)
        self.assertTrue(result.accepted, f"classification rejected: {question} ({result})")
        self.assertEqual(expected, result.intent)
        self.assertGreaterEqual(len(result.candidates), 3)
        self.assertEqual(expected, result.candidates[0][0])
        self.assertLess(result.elapsed_ms, 250)

    def test_english_paraphrases(self) -> None:
        self.assert_intent("PitWindow", "Which nearby car is likely to stop soon?")
        self.assert_intent("FuelStatus", "How are we doing on gas?")
        self.assert_intent("RelativePaceBehind", "Is the car behind closing on me?")

    def test_chinese_paraphrases(self) -> None:
        self.assert_intent("PitWindow", "前面的車是不是快要入站？")
        self.assert_intent("FuelStatus", "油箱裡的油還可以撐多久？")
        self.assert_intent("RefuelAmount", "下一次停站要補幾多油？")
        self.assert_intent("CarAhead", "前車上一圈的圈速。")
        self.assert_intent("CarBehind", "後車剛才一圈跑多少？")
        self.assert_intent("SessionRemaining", "離比賽結束還有多少圈？")
        self.assert_intent("StintStatus", "這個 stint 跑了多少圈？")

    def test_adjacent_car_last_lap_paraphrases(self) -> None:
        self.assert_intent("CarAhead", "What was the front car's previous lap?")
        self.assert_intent("CarBehind", "What lap time did the car behind just do?")

    def test_refuel_amount_is_distinct_from_pit_decision(self) -> None:
        self.assert_intent("RefuelAmount", "How much fuel do you want at the next stop?")
        pit_decision = self.service.classify("Should we pit now?")
        self.assertNotEqual("RefuelAmount", pit_decision.intent)

    def test_ambiguous_question_is_rejected(self) -> None:
        result = self.service.classify("Anyone due for service?")
        self.assertFalse(result.accepted)
        self.assertIsNone(result.intent)

    def test_corrections_do_not_wrongly_lock_an_intent(self) -> None:
        cases = json.loads((Path(__file__).with_name("data") / "intent_correction_holdout.json").read_text(encoding="utf-8"))
        for case in cases:
            with self.subTest(question=case["text"]):
                result = self.service.classify(case["text"])
                top = result.candidates[0][0]
                required = .04 if top in {"BoxNow", "CanFinish", "CanStayOut", "ShouldPit"} else .03
                app_accepted = result.accepted and result.score >= .80 and result.margin >= required
                if app_accepted:
                    self.assertEqual(case["intent"], top, f"Wrong hard acceptance: {case['text']}")
        observed = self.service.classify("前车呢?不,第一名呢?")
        self.assertEqual("ClassFieldQuery", observed.candidates[0][0])


if __name__ == "__main__":
    unittest.main()
