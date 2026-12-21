"""Local persistent Melo worker and deterministic spoken-number preparation."""
from __future__ import annotations

import asyncio
import json
import os
import re
from pathlib import Path

_DIGITS = "零一二三四五六七八九"


def _integer(value: str) -> str:
    number = int(value)
    if number < 10:
        return _DIGITS[number]
    if number < 100:
        tens, ones = divmod(number, 10)
        return ("" if tens == 1 else _DIGITS[tens]) + "十" + (_DIGITS[ones] if ones else "")
    return "".join(_DIGITS[int(char)] for char in value)


def prepare_melo_text(text: str) -> str:
    # Expand complete lap forms before decimal normalization. Do not alter data
    # or the displayed/provider answer; only its equivalent spoken representation.
    def lap(match: re.Match) -> str:
        fraction = match.group(3)
        return (_integer(match.group(1)) + "分" + _integer(match.group(2)) +
                ("点" + "".join(_DIGITS[int(x)] for x in fraction) if fraction else "") + "秒")
    text = re.sub(r"(?<![\d:])([0-9]+):([0-5][0-9])(?:\.([0-9]{1,3}))?(?![\d.])", lap, text)
    text = re.sub(r"(?<![A-Za-z0-9_])P([0-9]+)(?![A-Za-z0-9_])", lambda m: "第" + _integer(m.group(1)) + "名", text,
                  flags=re.IGNORECASE)
    text = re.sub(r"(?<![A-Za-z0-9_])GT([0-9]+)(?![A-Za-z0-9_])", lambda m: "G T " + _integer(m.group(1)), text,
                  flags=re.IGNORECASE)
    text = re.sub(r"(?<![A-Za-z0-9_])ABS(?![A-Za-z0-9_])", "A B S", text, flags=re.IGNORECASE)
    text = re.sub(r"(?<![\d.])([0-9]+)\.([0-9]+)(?![\d.])",
                  lambda m: _integer(m.group(1)) + "点" + "".join(_DIGITS[int(x)] for x in m.group(2)), text)
    return text


from speech_runtime.melo_tts import MeloSpeechService  # generic worker compatibility; no race logic imported there
