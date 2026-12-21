import unittest
import asyncio
from unittest.mock import AsyncMock, MagicMock
from voice_server.melo_tts import prepare_melo_text, MeloSpeechService


class MeloTextTests(unittest.TestCase):
    def test_mixed_words_survive(self):
        self.assertEqual(prepare_melo_text("gap 2.8 秒，pace 更快，不要 pit。"),
                         "gap 二点八 秒，pace 更快，不要 pit。")

    def test_lap_decimal_and_identifiers(self):
        self.assertEqual(prepare_melo_text("P1 上一圈 1:36.050，GT3 ABS。"),
                         "第一名 上一圈 一分三十六点零五零秒，G T 三 A B S。")

    def test_integer_zeros_and_sign(self):
        self.assertEqual(prepare_melo_text("-0.05 秒，P12"), "-零点零五 秒，第十二名")

    def test_identifiers_adjacent_to_chinese(self):
        self.assertEqual(prepare_melo_text("組別P1的GT3觸發ABS過多"), "組別第一名的G T 三觸發A B S過多")

    def test_worker_timeout_closes_before_reuse(self):
        service = MeloSpeechService("", "", "")
        service._process = MagicMock()
        service._process.returncode = None
        service._process.stdin.drain = AsyncMock()
        service._read = AsyncMock(side_effect=TimeoutError)
        service.close = AsyncMock()
        with self.assertRaises(TimeoutError):
            asyncio.run(service.synthesize("測試", "synthetic.wav"))
        service.close.assert_awaited_once()

    def test_missing_runtime_fails_explicitly(self):
        with self.assertRaisesRegex(RuntimeError, "not installed"):
            asyncio.run(MeloSpeechService("missing-python", "missing-source", "missing-data").warmup())


if __name__ == "__main__":
    unittest.main()
