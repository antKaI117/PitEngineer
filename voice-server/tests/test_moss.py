import asyncio
from dataclasses import replace
import unittest
from unittest.mock import AsyncMock, MagicMock, patch

from voice_server.moss_tts import MossSpeechService
from voice_server.moss_worker import MossRuntime
from voice_server.services import Settings, SpeechSynthesisService


class MossTests(unittest.TestCase):
    def test_official_normalization_and_generation_contract(self):
        import sys
        runtime = MossRuntime.__new__(MossRuntime)
        runtime.runtime = MagicMock()
        runtime.normalizer = MagicMock()
        runtime.voice = "zh_1"
        runtime.prompt_path = "reference.wav"
        runtime.runtime.synthesize.return_value = {
            "waveform": [[0.1, 0.2]], "sample_rate": 48000, "chunk_results": [{"generated_frames": [[1]]}],
            "text_chunks": ["官方規範文字。"]}
        normalization = MagicMock()
        normalization.prepare_tts_request_texts.return_value = {"text": "官方規範文字。"}
        with patch.dict(sys.modules, {"text_normalization_pipeline": normalization}), \
                patch("voice_server.moss_worker.wave.open"):
            for _ in range(2):
                runtime.synthesize("P1 上一圈 1:36.050。", "unused.wav")
        self.assertEqual(2, runtime.runtime.synthesize.call_count)
        args = runtime.runtime.synthesize.call_args.kwargs
        self.assertEqual(1234, args["seed"])
        self.assertEqual(75, args["voice_clone_max_text_tokens"])
        self.assertEqual(375, args["max_new_frames"])
        self.assertEqual("官方規範文字。", args["text"])
        self.assertFalse(args["enable_wetext"])
        self.assertFalse(args["enable_normalize_tts_text"])
        normalization.prepare_tts_request_texts.assert_called_with(
            text="P1 上一圈 1:36.050。", enable_wetext=True,
            enable_normalize_tts_text=True, text_normalizer_manager=runtime.normalizer)
        runtime.runtime.synthesize.return_value["chunk_results"][0]["generated_frames"] = [[1]] * 375
        with patch.dict(sys.modules, {"text_normalization_pipeline": normalization}):
            with self.assertRaisesRegex(RuntimeError, "truncated"):
                runtime.synthesize("測試", "unused.wav")

    def test_missing_install_fails_without_download(self):
        with self.assertRaisesRegex(RuntimeError, "setup-moss"):
            asyncio.run(MossSpeechService("missing-model-directory").warmup())

    def test_timeout_and_cancellation_kill_worker(self):
        for error in (TimeoutError, asyncio.CancelledError):
            service = MossSpeechService("")
            service._start = AsyncMock()
            service._process = MagicMock()
            service._process.stdin.drain = AsyncMock()
            service._read = AsyncMock(side_effect=error)
            service.close = AsyncMock()
            with self.assertRaises(error):
                asyncio.run(service.synthesize("測試", "unused.wav"))
            service.close.assert_awaited_once()

    def test_chinese_only_english_unchanged(self):
        settings = replace(Settings.from_environment(), chinese_tts_engine="moss", english_tts_engine="kokoro")
        service = SpeechSynthesisService(settings)
        service._moss.synthesize = AsyncMock()
        service._client.invoke = AsyncMock()
        asyncio.run(service.synthesize("測試", "unused.wav", "zh-HK"))
        asyncio.run(service.synthesize("Test.", "unused.wav", "en"))
        service._moss.synthesize.assert_awaited_once_with("測試", "unused.wav")
        configure, synthesize = service._client.invoke.await_args_list
        self.assertEqual("kokoro", configure.args[1]["settings"]["english_tts_engine"])
        self.assertEqual("", configure.args[1]["settings"]["piper_model_zh"])
        self.assertEqual("synthesize", synthesize.args[0])
        self.assertEqual("en", synthesize.args[1]["language"])
        self.assertEqual("Test.", synthesize.args[1]["text"])

    def test_environment_preserves_english_engine_and_bounds_cpu(self):
        with patch.dict("os.environ", {"CHINESE_TTS_ENGINE": "moss", "ENGLISH_TTS_ENGINE": "piper", "MOSS_CPU_THREADS": "200"}):
            settings = Settings.from_environment()
        self.assertEqual("moss", settings.chinese_tts_engine)
        self.assertEqual("piper", settings.english_tts_engine)
        self.assertEqual(8, settings.moss_cpu_threads)
        self.assertEqual("zh_1", settings.moss_voice)

    def test_api_reports_actual_chinese_voice_without_changing_english(self):
        import app
        with patch.object(app, "settings", replace(app.settings, chinese_tts_engine="moss")), \
                patch.object(app, "pipeline") as pipeline:
            pipeline.english_tts_engine = "piper"
            self.assertEqual({"X-TTS-Engine": "moss", "X-TTS-Voice": "zh_1"}, app.speech_identity("zh-HK"))
            self.assertEqual({"X-TTS-Engine": "piper", "X-TTS-Voice": "configured-piper"}, app.speech_identity("en"))

    def test_startup_failure_still_closes_tts_worker(self):
        import app
        with patch.object(app, "pipeline") as pipeline:
            pipeline.warmup = AsyncMock(side_effect=RuntimeError("STT unavailable"))
            pipeline.close = AsyncMock()
            async def run():
                async with app.lifespan(app.app):
                    pass
            with self.assertRaises(RuntimeError):
                asyncio.run(run())
            pipeline.close.assert_awaited_once()


if __name__ == "__main__":
    unittest.main()
