"""Generic local text embeddings only. No intent labels, examples or race rules."""
import contextlib
import json
from pathlib import Path
import sys


def main():
    output = sys.stdout
    output.reconfigure(encoding="utf-8")
    sys.stdin.reconfigure(encoding="utf-8")
    sys.stdout = sys.stderr
    session = tokenizer = None
    while line := sys.stdin.readline(1024 * 1024 + 1):
        if len(line) > 1024 * 1024 or not line.endswith("\n"): break
        request_id = None
        operation = None
        try:
            request = json.loads(line)
            request_id = request.get("id")
            if set(request) != {"version", "id", "operation", "payload"} or request["version"] != "1.0":
                raise ValueError("Invalid envelope")
            operation, payload = request["operation"], request["payload"]
            result = {}
            if operation == "load_embeddings" and set(payload) == {"model_directory"}:
                import numpy as np
                import onnxruntime as ort
                from tokenizers import Tokenizer
                directory = Path(payload["model_directory"])
                options = ort.SessionOptions()
                options.intra_op_num_threads = 2
                options.inter_op_num_threads = 1
                options.graph_optimization_level = ort.GraphOptimizationLevel.ORT_ENABLE_BASIC
                session = ort.InferenceSession(str(directory / "model_quantized.onnx"), sess_options=options,
                                               providers=["CPUExecutionProvider"])
                tokenizer = Tokenizer.from_file(str(directory / "tokenizer.json"))
                tokenizer.enable_truncation(max_length=64)
                tokenizer.enable_padding(pad_id=tokenizer.token_to_id("<pad>") or 1, pad_token="<pad>")
            elif operation == "embed" and set(payload) == {"texts"}:
                texts = payload["texts"]
                if session is None or not isinstance(texts, list) or not 1 <= len(texts) <= 1024:
                    raise ValueError("Invalid batch")
                if any(not isinstance(text, str) or len(text) > 4096 for text in texts): raise ValueError("Invalid text")
                encoded = tokenizer.encode_batch(texts)
                ids = np.asarray([item.ids for item in encoded], dtype=np.int64)
                mask = np.asarray([item.attention_mask for item in encoded], dtype=np.int64)
                types = np.asarray([item.type_ids for item in encoded], dtype=np.int64)
                hidden = session.run(["last_hidden_state"], {"input_ids": ids, "attention_mask": mask, "token_type_ids": types})[0]
                expanded = mask[..., None].astype(np.float32)
                vectors = (hidden * expanded).sum(axis=1) / np.clip(expanded.sum(axis=1), 1e-9, None)
                vectors /= np.clip(np.linalg.norm(vectors, axis=1, keepdims=True), 1e-9, None)
                result = {"vectors": vectors.tolist()}
            elif operation == "close" and payload == {}:
                pass
            else:
                raise ValueError("Unsupported embedding operation")
            response = {"version": "1.0", "id": request_id, "ok": True, "result": result}
        except Exception as error:
            response = {"version": "1.0", "id": request_id, "ok": False, "error": type(error).__name__}
        output.write(json.dumps(response) + "\n")
        output.flush()
        if operation == "close": break


if __name__ == "__main__":
    main()
