from __future__ import annotations

import json
import os
import threading
import time
from dataclasses import dataclass
from pathlib import Path

import numpy as np


@dataclass(frozen=True)
class SemanticIntentResult:
    intent: str | None
    score: float
    margin: float
    accepted: bool
    elapsed_ms: float
    candidates: tuple[tuple[str, float], ...]


class SemanticIntentService:
    _decision_intents = {"BoxNow", "CanFinish", "CanStayOut", "ShouldPit"}

    def __init__(self, model_directory: str | None = None, examples_path: str | None = None) -> None:
        configured = model_directory or os.getenv("SEMANTIC_INTENT_MODEL", "models/multilingual-e5-small")
        self._directory = Path(configured)
        self._examples_path = Path(examples_path) if examples_path else Path(__file__).with_name("intent_examples.json")
        self._threshold = float(os.getenv("SEMANTIC_INTENT_THRESHOLD", "0.80"))
        # The runtime returns a permissive acceptance flag for backwards
        # compatibility; the app applies the stricter Top-K margin gate.
        self._margin_threshold = float(os.getenv("SEMANTIC_INTENT_MARGIN", "0.008"))
        self._lock = threading.Lock()
        self._session = None
        self._tokenizer = None
        self._labels: list[str] = []
        self._example_embeddings: np.ndarray | None = None
        self._load_error: str | None = None

    @property
    def available(self) -> bool:
        return self._session is not None and self._example_embeddings is not None

    @property
    def status(self) -> str:
        if self.available:
            return "ready"
        return self._load_error or "not_loaded"

    def warmup(self) -> None:
        with self._lock:
            if self.available or self._load_error is not None:
                return
            try:
                import onnxruntime as ort
                from tokenizers import Tokenizer

                model_path = self._directory / "model_quantized.onnx"
                tokenizer_path = self._directory / "tokenizer.json"
                examples_path = self._examples_path
                if not model_path.is_file() or not tokenizer_path.is_file():
                    raise FileNotFoundError(f"semantic model assets are missing from {self._directory}")

                options = ort.SessionOptions()
                options.intra_op_num_threads = max(1, min(2, int(os.getenv("SEMANTIC_INTENT_THREADS", "2"))))
                options.inter_op_num_threads = 1
                options.graph_optimization_level = ort.GraphOptimizationLevel.ORT_ENABLE_BASIC
                self._session = ort.InferenceSession(str(model_path), sess_options=options,
                                                     providers=["CPUExecutionProvider"])
                self._tokenizer = Tokenizer.from_file(str(tokenizer_path))
                self._tokenizer.enable_truncation(max_length=64)
                pad_id = self._tokenizer.token_to_id("<pad>")
                self._tokenizer.enable_padding(pad_id=pad_id if pad_id is not None else 1, pad_token="<pad>")

                definitions = json.loads(examples_path.read_text(encoding="utf-8"))
                examples: list[str] = []
                labels: list[str] = []
                for definition in definitions:
                    intent = str(definition["intent"])
                    for example in definition["examples"]:
                        labels.append(intent)
                        examples.append(f"passage: {example}")
                self._labels = labels
                self._example_embeddings = self._embed(examples)
            except Exception as exc:  # Optional feature: failure must not stop STT/TTS.
                self._session = None
                self._tokenizer = None
                self._example_embeddings = None
                self._load_error = f"{type(exc).__name__}: {str(exc)[:180]}"

    def classify(self, question: str) -> SemanticIntentResult:
        started = time.perf_counter()
        if not self.available:
            self.warmup()
        if not self.available or not question.strip():
            return SemanticIntentResult(None, 0.0, 0.0, False, _elapsed_ms(started), ())

        with self._lock:
            query = self._embed([f"query: {question.strip()}"])[0]
            similarities = self._example_embeddings @ query

        scores: dict[str, float] = {}
        for label, score in zip(self._labels, similarities, strict=True):
            scores[label] = max(scores.get(label, -1.0), float(score))
        ranked = sorted(scores.items(), key=lambda item: item[1], reverse=True)
        top_candidates = tuple(ranked[:3])
        best_intent, best_score = ranked[0]
        second_score = ranked[1][1] if len(ranked) > 1 else -1.0
        margin = best_score - second_score
        required_margin = max(self._margin_threshold, 0.025) if best_intent in self._decision_intents else self._margin_threshold
        accepted = best_score >= self._threshold and margin >= required_margin
        return SemanticIntentResult(best_intent if accepted else None, best_score, margin, accepted,
                                    _elapsed_ms(started), top_candidates)

    def _embed(self, texts: list[str]) -> np.ndarray:
        if self._session is None or self._tokenizer is None:
            raise RuntimeError("semantic intent model is not loaded")
        encoded = self._tokenizer.encode_batch(texts)
        input_ids = np.asarray([item.ids for item in encoded], dtype=np.int64)
        attention_mask = np.asarray([item.attention_mask for item in encoded], dtype=np.int64)
        token_type_ids = np.asarray([item.type_ids for item in encoded], dtype=np.int64)
        hidden = self._session.run(["last_hidden_state"], {
            "input_ids": input_ids,
            "attention_mask": attention_mask,
            "token_type_ids": token_type_ids,
        })[0]
        mask = attention_mask[..., None].astype(np.float32)
        pooled = (hidden * mask).sum(axis=1) / np.clip(mask.sum(axis=1), 1e-9, None)
        return pooled / np.clip(np.linalg.norm(pooled, axis=1, keepdims=True), 1e-9, None)


def _elapsed_ms(started: float) -> float:
    return (time.perf_counter() - started) * 1000.0
