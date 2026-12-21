import unittest
import sys
import tempfile
import wave
import json
import asyncio
import time
from dataclasses import replace
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import AsyncMock, MagicMock, patch

sys.modules.setdefault("httpx", MagicMock())

from voice_server.contracts import AllowedNumber, ConversationTurn, ToolResult, VoiceToolBundle
from voice_server.safety import safe_fallback, select_top_speed_bundle, select_follow_up_tool_key, select_tool_key, validate_answer_numbers, validate_decision_consistency
from voice_server.services import FireRedAsr2CtcSpeechToTextService, Settings, SenseVoiceSpeechToTextService, SherpaSpeechToTextService, SpeechSynthesisService, SpeechToTextService, LlmService, create_speech_to_text_service, normalize_racing_transcript, prepare_english_tts_text, racing_initial_prompt, resolve_stt_language
from voice_server.pipeline import VoicePipeline
from voice_server.chinese_text import simplified_radio_text
from app import validate_wav


class SafetyTests(unittest.TestCase):
    def test_weather_permission_words_are_suppressed(self) -> None:
        weather = VoiceToolBundle(intent="Weather", toolResult=ToolResult(
            toolName="get_weather", fields={"is_raining_on_track": True}, confidence=0.9, warnings=[]), allowedNumbers=[])
        for answer in ("已允许使用雨胎。", "已允許使用雨胎。", "Wet tyres are permitted.", "Rain tires are now allowed."):
            self.assertFalse(validate_decision_consistency(answer, weather), answer)
        for answer in ("Light rain, but the track is mostly dry.", "赛道正在下小雨，路面大致干燥。", "建议使用雨胎。"):
            self.assertTrue(validate_decision_consistency(answer, weather), answer)

    def test_simplified_chinese_radio_text(self) -> None:
        if sys.platform != "win32":
            self.skipTest("Windows script presentation adapter")
        self.assertEqual("赛道仍大致干燥，P1 1:36.050 2.8 秒 😀", simplified_radio_text(
            "賽道仍大致乾燥，P1 1:36.050 2.8 秒 😀", "zh-CN"))
        self.assertEqual("Dry track.", simplified_radio_text("Dry track.", "en"))
    def test_top_speed_scope_and_fallback(self) -> None:
        fields = {"session_top_speed_kph": 280.0, "current_top_speed_kph": 259.2,
                  "previous_top_speed_kph": 252.0, "comparison_difference_kph": 7.2,
                  "comparison_direction": "higher", "previous_lap_complete": False}
        numbers = [AllowedNumber(id=key, value=value, unit="km/h", display=str(value), acceptedForms=[str(value)])
                   for key, value in fields.items() if key.endswith("_kph")]
        bundle = VoiceToolBundle(intent="TopSpeed", toolResult=ToolResult(
            toolName="get_top_speed", fields=fields, confidence=0.9, warnings=[]), allowedNumbers=numbers)
        for question in ("Top speed last lap?", "上一圈最高尾速多少？"):
            self.assertEqual("top_speed", select_tool_key(question))
            selected = select_top_speed_bundle(bundle, question)
            self.assertEqual("previous", selected.tool_result.fields["scope"])
            self.assertEqual(["previous_top_speed_kph"], [n.id for n in selected.allowed_numbers])
            self.assertIn("252.0", safe_fallback(selected, "en"))
            self.assertIn("已記錄", safe_fallback(selected, "zh-HK"))
        compared = select_top_speed_bundle(bundle, "Compare this lap's top speed with last lap")
        self.assertFalse(validate_decision_consistency("This lap is 7.2 km/h lower.", compared))
        for question in ("Car ahead top speed?", "P1 top speed?", "Kemmel straight top speed?"):
            selected = select_top_speed_bundle(bundle, question)
            self.assertEqual([], selected.allowed_numbers)
            self.assertNotIn("280", safe_fallback(selected, "en"))

    def test_bilingual_pit_timing_prompt(self) -> None:
        bundle = VoiceToolBundle(intent="PitWindow", toolResult=ToolResult(
            toolName="get_pit_window", fields={}, confidence=0.9, warnings=[]), allowedNumbers=[])
        for language in ("en", "zh-HK"):
            service = LlmService(SimpleNamespace())
            service._complete = AsyncMock(return_value="Fuel timing unavailable.")
            telemetry = SimpleNamespace(language=language, conversation_context=[],
                race_context=SimpleNamespace(model_dump=lambda **kwargs: {}))
            # The mocked completion resolves immediately; no network/event loop
            # is needed to inspect the exact outbound prompt.
            call = service.answer("When should we pit?", telemetry, bundle)
            with self.assertRaises(StopIteration):
                call.send(None)
            prompt = service._complete.call_args.args[0]
            self.assertIn("not pit-lane access or an official service deadline", prompt)
            self.assertIn("Based on fuel range", prompt)
            self.assertIn("按剩余燃油估算", prompt)

    def test_intent_routing(self) -> None:
        self.assertEqual("car_ahead", select_tool_key("Front car distance"))
        self.assertEqual("car_ahead", select_tool_key("How far is the car in front?"))
        self.assertEqual("car_ahead", select_tool_key("What's the front gap?"))
        self.assertEqual("car_ahead", select_tool_key("前車現在甚麼 pace"))
        self.assertEqual("pace_save", select_tool_key("Give me a save pace"))
        self.assertEqual("identity", select_tool_key("Who are you?"))
        self.assertEqual("tyres", select_tool_key("我應該用哪種輪胎"))
        self.assertEqual("tyres", select_tool_key("Should I use wet tyres?"))
        self.assertEqual("tyre_pace", select_tool_key("How much faster are the wet tyre cars?"))
        self.assertEqual("wind", select_tool_key("Is this a headwind or tailwind?"))
        self.assertEqual("wind", select_tool_key("現在是左側風嗎？"))
        self.assertEqual("pit_window", select_tool_key("When is the pit window?"))
        self.assertEqual("corners_ahead", select_tool_key("Which corners is the car ahead faster?"))
        self.assertEqual("corners_behind", select_tool_key("後車在哪些彎比我快？"))
        self.assertEqual("relative_pace_behind", select_tool_key("Is the car behind catching me?"))
        self.assertEqual("can_finish", select_tool_key("Can we finish on this fuel?"))
        self.assertEqual("can_stay_out", select_tool_key("Can I stay out one more lap?"))
        self.assertEqual("relative_pace_behind", select_tool_key("Should I defend from the car behind?"))
        self.assertEqual("should_pit", select_tool_key("Should I pit now?"))

    def test_allowed_number(self) -> None:
        allowed = [AllowedNumber(id="gap", value=2.8, unit="seconds", display="2.8", acceptedForms=["2.8"])]
        self.assertTrue(validate_answer_numbers("Gap is 2.8 seconds.", allowed)[0])
        self.assertFalse(validate_answer_numbers("Catch in 7 laps.", allowed)[0])
        self.assertFalse(validate_answer_numbers("預計七圈追上。", allowed)[0])

    def test_short_follow_up_context(self) -> None:
        weather = ConversationTurn(
            topic="weather",
            previousIntent="Weather",
            previousToolName="get_weather",
            suggestedToolKey="tyres",
        )
        self.assertEqual("tyres", select_follow_up_tool_key("What should I do now?", [weather]))
        self.assertEqual("tyres", select_follow_up_tool_key("我現在該怎麼辦？", [weather]))
        self.assertIsNone(select_follow_up_tool_key("How much fuel remains?", [weather]))
        behind = ConversationTurn(
            topic="car_behind",
            previousIntent="CarBehind",
            previousToolName="get_car_behind",
            suggestedToolKey="car_behind",
            targetCarIndex=12,
            targetReference="car_behind",
        )
        self.assertEqual("relative_pace_behind", select_follow_up_tool_key("Is he faster?", [behind]))

    def test_decision_reversal_is_rejected(self) -> None:
        bundle = VoiceToolBundle(
            intent="CanFinish",
            toolResult=ToolResult(
                toolName="decide_can_finish",
                fields={"decision": "can_finish"},
                confidence=0.9,
                warnings=[],
            ),
            allowedNumbers=[],
        )
        self.assertTrue(validate_decision_consistency("Yes, we can finish.", bundle))
        self.assertFalse(validate_decision_consistency("No, we cannot finish.", bundle))

    def test_local_voice_settings_and_language_models(self) -> None:
        environment = {
            "STT_MODEL": "small",
            "STT_CPU_THREADS": "20",
            "STT_BEAM_SIZE": "3",
            "STT_TIMEOUT_SECONDS": "20",
            "PIPER_MODEL_ZH": r"C:\voices\zh.onnx",
            "PIPER_MODEL_EN": r"C:\voices\en.onnx",
        }
        with patch.dict("os.environ", environment, clear=True):
            settings = Settings.from_environment()
        self.assertEqual("small", settings.stt_model)
        self.assertEqual(20, settings.stt_cpu_threads)
        self.assertEqual(3, settings.stt_beam_size)
        self.assertEqual(20, settings.stt_timeout_seconds)
        self.assertEqual("kokoro", settings.english_tts_engine)
        self.assertEqual(1.04, settings.kokoro_speed)
        synthesis = SpeechSynthesisService(settings)
        self.assertEqual(environment["PIPER_MODEL_ZH"], synthesis._select_model("zh-HK"))
        self.assertEqual(environment["PIPER_MODEL_EN"], synthesis._select_model("en"))

    def test_english_decimal_pronunciation(self) -> None:
        spoken = prepare_english_tts_text("Car ahead is 3.1 seconds away, 0.13 seconds faster per lap.")
        self.assertEqual(
            "Car ahead is three point one seconds away, zero point one three seconds faster per lap.",
            spoken,
        )
        self.assertEqual(
            "Last lap was two minutes nineteen point six one zero.",
            prepare_english_tts_text("Last lap was 2:19.610."),
        )
        self.assertEqual(
            "Last lap was one minute thirty six.",
            prepare_english_tts_text("Last lap was 1:36."),
        )

    def test_racing_initial_prompts_cover_radio_terms(self) -> None:
        english = racing_initial_prompt("en")
        chinese = racing_initial_prompt("zh")
        for term in ("P1", "car number", "pace", "fuel", "gap", "pit", "headwind"):
            self.assertIn(term, english)
        for term in ("P1", "車號", "圈速", "油量", "差距", "進站", "逆風"):
            self.assertIn(term, chinese)

    def test_stt_language_can_auto_detect_mixed_speech(self) -> None:
        self.assertIsNone(resolve_stt_language("auto"))
        self.assertIsNone(resolve_stt_language("mixed"))
        self.assertEqual("zh", resolve_stt_language("zh-HK"))
        self.assertEqual("en", resolve_stt_language("en"))
        prompt = racing_initial_prompt("auto")
        self.assertIn("P1", prompt)
        self.assertIn("圈速", prompt)

    def test_racing_homophones_are_normalized_before_intent_routing(self) -> None:
        self.assertEqual("雨势情况", normalize_racing_transcript("女士情况"))
        self.assertEqual("雨势现在如何", normalize_racing_transcript("浴室现在如何"))
        self.assertEqual("雨势情况", normalize_racing_transcript("近战时机"))
        self.assertEqual("雨勢情況", normalize_racing_transcript("雨勢情況"))
        self.assertEqual("油量检测", normalize_racing_transcript("流量检测"))
        self.assertEqual("report track temperature", normalize_racing_transcript("report trap temperature"))
        self.assertEqual("stint 跑了多少圈", normalize_racing_transcript("steam 跑了多少圈"))
        self.assertEqual("第一名圈速是多少", normalize_racing_transcript("第一名勸蘇軾多少"))
        self.assertEqual("P1 圈速是多少", normalize_racing_transcript("P1 券數是多少"))
        self.assertEqual("前車剛才的圈速是多少", normalize_racing_transcript("前車剛才的圈蘇軾多少"))
        self.assertEqual("第一名圈數是多少", normalize_racing_transcript("第一名圈數是多少"))
        self.assertEqual("還剩多少圈", normalize_racing_transcript("還剩多少圈"))
        self.assertEqual("蘇軾是誰", normalize_racing_transcript("蘇軾是誰"))
        self.assertEqual("雨胎比乾胎每圈快多少", normalize_racing_transcript("语态比干态每圈快多少"))
        self.assertEqual("雨胎比乾胎每圈快多少", normalize_racing_transcript("与胎比干苔每圈快多少"))

    def test_sherpa_streaming_bilingual_settings_and_racing_hotwords(self) -> None:
        environment = {
            "STT_ENGINE": "sherpa-onnx",
            "SHERPA_MODEL_DIR": r"C:\models\sherpa-zh-en",
            "SHERPA_HOTWORDS_PATH": r"C:\models\racing-hotwords.txt",
            "SHERPA_HOTWORDS_SCORE": "2.5",
            "SHERPA_CPU_THREADS": "4",
        }
        with patch.dict("os.environ", environment, clear=True):
            settings = Settings.from_environment()
        service = create_speech_to_text_service(settings)
        self.assertIsInstance(service, SherpaSpeechToTextService)
        self.assertTrue(service.supports_streaming)
        self.assertEqual("sherpa-onnx", settings.stt_engine)
        self.assertEqual(environment["SHERPA_MODEL_DIR"], settings.sherpa_model_dir)
        self.assertEqual(environment["SHERPA_HOTWORDS_PATH"], settings.sherpa_hotwords_path)
        self.assertEqual(2.5, settings.sherpa_hotwords_score)
        self.assertEqual(4, settings.sherpa_cpu_threads)

        hotwords = (Path(__file__).parents[1] / "racing-hotwords.txt").read_text(encoding="utf-8")
        for term in ("P1", "pit window", "car ahead", "圈速", "前車", "雨勢情況", "剩餘油量", "剩余油量"):
            self.assertIn(term, hotwords)

    def test_sensevoice_uses_full_utterance_and_shared_racing_vocabulary(self) -> None:
        environment = {
            "STT_ENGINE": "sensevoice-onnx",
            "SENSEVOICE_MODEL_DIR": r"C:\models\sensevoice-small-int8",
            "SHERPA_HOTWORDS_PATH": r"C:\models\racing-hotwords.txt",
            "SHERPA_CPU_THREADS": "4",
        }
        with patch.dict("os.environ", environment, clear=True):
            settings = Settings.from_environment()
        service = create_speech_to_text_service(settings)
        self.assertIsInstance(service, SenseVoiceSpeechToTextService)
        self.assertFalse(service.supports_streaming)
        self.assertEqual("sensevoice-onnx", settings.stt_engine)
        self.assertEqual(environment["SENSEVOICE_MODEL_DIR"], settings.sensevoice_model_dir)
        self.assertEqual(environment["SHERPA_HOTWORDS_PATH"], settings.sherpa_hotwords_path)

    def test_fire_red_asr2_ctc_uses_full_utterance_and_shared_racing_vocabulary(self) -> None:
        environment = {
            "STT_ENGINE": "fire-red-asr2-ctc-int8",
            "FIRE_RED_ASR2_CTC_MODEL_DIR": r"C:\models\fire-red-asr2-ctc-int8",
            "SHERPA_HOTWORDS_PATH": r"C:\models\racing-hotwords.txt",
            "SHERPA_CPU_THREADS": "4",
        }
        with patch.dict("os.environ", environment, clear=True):
            settings = Settings.from_environment()
        service = create_speech_to_text_service(settings)
        self.assertIsInstance(service, FireRedAsr2CtcSpeechToTextService)
        self.assertFalse(service.supports_streaming)
        self.assertEqual("fire-red-asr2-ctc-int8", settings.stt_engine)
        self.assertEqual(environment["FIRE_RED_ASR2_CTC_MODEL_DIR"], settings.fire_red_asr2_ctc_model_dir)
        self.assertEqual(environment["SHERPA_HOTWORDS_PATH"], settings.sherpa_hotwords_path)

    def test_stt_diagnostics_are_persisted_without_audio_or_transcript(self) -> None:
        directory = Path(tempfile.mkdtemp())
        wav_path = directory / "sample.wav"
        diagnostics_path = directory / "stt-diagnostics.jsonl"
        with wave.open(str(wav_path), "wb") as output:
            output.setnchannels(1)
            output.setsampwidth(2)
            output.setframerate(16000)
            output.writeframes(bytes(16000 * 2))

        with patch.dict("os.environ", {"STT_DIAGNOSTICS_PATH": str(diagnostics_path)}, clear=True):
            settings = Settings.from_environment()
        service = SpeechToTextService(settings)

        class FakeModel:
            @staticmethod
            def transcribe(*_args, **_kwargs):
                segments = [SimpleNamespace(text=" front gap ", no_speech_prob=0.1, avg_logprob=-0.2)]
                info = SimpleNamespace(language="en", language_probability=0.97, duration_after_vad=0.8)
                return iter(segments), info

        service._model = FakeModel()
        self.assertEqual("front gap", asyncio.run(service.transcribe(str(wav_path), "auto")))
        record = json.loads(diagnostics_path.read_text(encoding="utf-8").strip())
        self.assertEqual("success", record["outcome"])
        self.assertEqual("en", record["detectedLanguage"])
        self.assertEqual(1000.0, record["audioDurationMs"])
        self.assertIn("elapsedMs", record)
        self.assertIn("confidenceApprox", record)
        self.assertNotIn("transcript", record)
        self.assertNotIn("audio", record)

    def test_stt_timeout_poison_prevents_overlapping_inference(self) -> None:
        directory = Path(tempfile.mkdtemp())
        wav_path = directory / "sample.wav"
        with wave.open(str(wav_path), "wb") as output:
            output.setnchannels(1)
            output.setsampwidth(2)
            output.setframerate(16000)
            output.writeframes(bytes(16000 * 2))

        with patch.dict("os.environ", {}, clear=True):
            settings = replace(Settings.from_environment(), stt_timeout_seconds=0.01)
        service = SpeechToTextService(settings)

        class SlowModel:
            @staticmethod
            def transcribe(*_args, **_kwargs):
                time.sleep(0.05)
                segments = [SimpleNamespace(text=" front gap ", no_speech_prob=0.1, avg_logprob=-0.2)]
                info = SimpleNamespace(language="en", language_probability=0.97, duration_after_vad=0.8)
                return iter(segments), info

        service._model = SlowModel()
        with self.assertRaises(TimeoutError):
            asyncio.run(service.transcribe(str(wav_path), "auto"))
        self.assertTrue(service.requires_restart)
        with self.assertRaisesRegex(RuntimeError, "restart required"):
            asyncio.run(service.transcribe(str(wav_path), "auto"))

    def test_pipeline_warmup_loads_tts_and_stt(self) -> None:
        with patch.dict("os.environ", {}, clear=True):
            pipeline = VoicePipeline(Settings.from_environment())
        pipeline._tts.warmup = AsyncMock()
        pipeline._stt.warmup = AsyncMock()
        asyncio.run(pipeline.warmup())
        pipeline._tts.warmup.assert_awaited_once()
        pipeline._stt.warmup.assert_awaited_once()

    def test_radio_fx_accepts_piper_22050_hz_pcm(self) -> None:
        wav_path = Path(tempfile.mkdtemp()) / "piper.wav"
        with wave.open(str(wav_path), "wb") as output:
            output.setnchannels(1)
            output.setsampwidth(2)
            output.setframerate(22050)
            output.writeframes(bytes(22050 * 2))
        validate_wav(str(wav_path), max_seconds=2.0, allowed_sample_rates={16000, 22050, 24000})

    def test_radio_fx_accepts_moss_48000_hz_stereo_pcm(self) -> None:
        wav_path = Path(tempfile.mkdtemp()) / "moss.wav"
        with wave.open(str(wav_path), "wb") as output:
            output.setnchannels(2)
            output.setsampwidth(2)
            output.setframerate(48000)
            output.writeframes(bytes(48000 * 2 * 2))
        validate_wav(str(wav_path), max_seconds=2.0,
                     allowed_sample_rates={16000, 22050, 24000, 48000}, allowed_channels={1, 2})

    def test_stt_rejects_moss_stereo_pcm(self) -> None:
        wav_path = Path(tempfile.mkdtemp()) / "moss.wav"
        with wave.open(str(wav_path), "wb") as output:
            output.setnchannels(2)
            output.setsampwidth(2)
            output.setframerate(48000)
            output.writeframes(bytes(48000 * 2 * 2))
        with self.assertRaisesRegex(ValueError, "16 kHz, 16-bit, mono"):
            validate_wav(str(wav_path), max_seconds=2.0)


if __name__ == "__main__":
    unittest.main()
