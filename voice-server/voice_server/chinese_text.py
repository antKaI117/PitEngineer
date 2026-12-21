"""Windows simplified-Chinese presentation without changing race quantities."""
from __future__ import annotations

import ctypes
import os
from functools import lru_cache


@lru_cache(maxsize=1)
def _mapper():
    mapper = ctypes.WinDLL("kernel32", use_last_error=True).LCMapStringEx
    mapper.argtypes = [ctypes.c_wchar_p, ctypes.c_uint, ctypes.c_wchar_p, ctypes.c_int,
                      ctypes.c_wchar_p, ctypes.c_int, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_ssize_t]
    mapper.restype = ctypes.c_int
    return mapper


def simplified_radio_text(text: str, language: str) -> str:
    if not text or language.lower().startswith("en") or os.name != "nt":
        return text
    text = text.replace("乾燥", "干燥").replace("乾胎", "干胎").replace("乾地", "干地")
    mapper = _mapper()
    # LCMapStringEx lengths use UTF-16 code units, including non-BMP names.
    source_length = len(text.encode("utf-16-le")) // 2
    length = mapper("zh-CN", 0x02000000, text, source_length, None, 0, None, None, 0)
    if length <= 0:
        return text
    output = ctypes.create_unicode_buffer(length)
    return output.value if mapper("zh-CN", 0x02000000, text, source_length,
        output, length, None, None, 0) > 0 else text
