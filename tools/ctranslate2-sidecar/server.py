import argparse
import json
import os
import re
import sys
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

if os.name == "nt":
    _site_packages = os.path.join(os.path.dirname(sys.executable), "Lib", "site-packages")
    for _rel in (("nvidia", "cublas", "bin"), ("nvidia", "cuda_runtime", "bin")):
        _dll_dir = os.path.join(_site_packages, *_rel)
        if os.path.isdir(_dll_dir):
            try:
                os.add_dll_directory(_dll_dir)
            except OSError:
                pass

import ctranslate2
import sentencepiece as spm

FLORES_MAP = {
    "en": "eng_Latn",
    "tr": "tur_Latn",
    "de": "deu_Latn",
    "fr": "fra_Latn",
    "es": "spa_Latn",
    "ru": "rus_Cyrl",
    "ja": "jpn_Jpan",
    "ko": "kor_Hang",
    "zh": "zho_Hans",
    "zh-cn": "zho_Hans",
    "zh-tw": "zho_Hant",
    "pt": "por_Latn",
    "it": "ita_Latn",
    "pl": "pol_Latn",
    "uk": "ukr_Cyrl",
    "ar": "arb_Arab",
}


def to_flores(lang_code: str) -> str:
    key = (lang_code or "en").strip().lower()
    return FLORES_MAP.get(key, "eng_Latn" if key.startswith("en") else "tur_Latn" if key.startswith("tr") else lang_code)


class EngineState:
    def __init__(self, model_dir: str, model_type: str, device: str, compute_type: str, intra_threads: int):
        resolved_device = device
        if device == "auto":
            try:
                resolved_device = "cuda" if ctranslate2.get_cuda_device_count() > 0 else "cpu"
            except Exception:
                resolved_device = "cpu"

        self.model_dir = model_dir
        self.model_type = model_type
        self.model_name = os.path.basename(os.path.normpath(model_dir))
        self.device = resolved_device
        self.compute_type = compute_type
        self.intra_threads = intra_threads
        self._fallback_lock = threading.Lock()

        sp_path = os.path.join(model_dir, "sentencepiece.bpe.model")
        if not os.path.isfile(sp_path):
            sp_path = os.path.join(model_dir, "source.spm")
        if not os.path.isfile(sp_path):
            raise FileNotFoundError(f"SentencePiece model not found in '{model_dir}'.")

        self.sp = spm.SentencePieceProcessor()
        self.sp.Load(sp_path)

        self.translator = self._build_translator(resolved_device)
        if device == "auto" and resolved_device == "cuda":
            try:
                self._run_batch_internal(["Hello"], "en", "tr")
            except RuntimeError as ex:
                print(f"CUDA warmup failed ({ex}); falling back to CPU INT8.", file=sys.stderr)
                self.device = "cpu"
                self.translator = self._build_translator("cpu")

    def _build_translator(self, target_device: str):
        kwargs = {"device": target_device, "compute_type": self.compute_type}
        if target_device == "cpu" and self.intra_threads > 0:
            kwargs["intra_threads"] = self.intra_threads
        return ctranslate2.Translator(self.model_dir, **kwargs)

    def translate_batch(self, texts: list[str], src: str, tgt: str) -> list[str]:
        if not texts:
            return []

        try:
            return self._run_batch_internal(texts, src, tgt)
        except RuntimeError as ex:
            msg = str(ex).lower()
            if self.device == "cuda" and ("cublas" in msg or "cuda" in msg):
                with self._fallback_lock:
                    if self.device == "cuda":
                        print(f"CUDA runtime failed ({ex}); switching to CPU INT8.", file=sys.stderr)
                        self.device = "cpu"
                        self.translator = self._build_translator("cpu")
                return self._run_batch_internal(texts, src, tgt)
            raise

    def _run_batch_internal(self, texts: list[str], src: str, tgt: str) -> list[str]:
        if self.model_type == "nllb":
            src_code = to_flores(src)
            tgt_code = to_flores(tgt)
            tokenized = []
            target_prefixes = []
            sentence_counts = []
            for text in texts:
                sents = split_sentences(text)
                sentence_counts.append(len(sents))
                for sent in sents:
                    pieces = self.sp.EncodeAsPieces(sent)
                    tokenized.append([src_code] + pieces + ["</s>"])
                    target_prefixes.append([tgt_code])

            results = self.translator.translate_batch(
                tokenized,
                target_prefix=target_prefixes,
                max_batch_size=32,
                beam_size=2,
            )
            flat_outputs = []
            for res in results:
                hyp = res.hypotheses[0] if res.hypotheses else []
                if hyp and hyp[0] == tgt_code:
                    hyp = hyp[1:]
                flat_outputs.append(self.sp.DecodePieces(hyp).strip())

            outputs = []
            cursor = 0
            for count in sentence_counts:
                outputs.append(" ".join(s for s in flat_outputs[cursor:cursor + count] if s))
                cursor += count
            return outputs

        tokenized = [self.sp.EncodeAsPieces(t) + ["</s>"] for t in texts]
        results = self.translator.translate_batch(tokenized, max_batch_size=32, beam_size=2)
        return [self.sp.DecodePieces(r.hypotheses[0]).strip() if r.hypotheses else "" for r in results]


_SENTENCE_SPLIT_RE = re.compile(r"(?<=[.!?])\s+(?=[A-Z0-9\"'(\[])")
_NON_SPLIT_ABBREVS = (
    "dr.", "mr.", "mrs.", "ms.", "lt.", "ltn.", "sgt.", "gen.", "col.", "st.", "no.", "vs.", "e.g.", "i.e."
)


def split_sentences(text: str) -> list[str]:
    stripped = text.strip()
    if not stripped:
        return [text]

    raw_parts = _SENTENCE_SPLIT_RE.split(stripped)
    if len(raw_parts) <= 1:
        return [stripped]

    merged: list[str] = []
    for part in raw_parts:
        if not merged:
            merged.append(part)
            continue

        prev = merged[-1]
        prev_lower = prev.lower()
        is_abbrev = any(prev_lower.endswith(abbr) for abbr in _NON_SPLIT_ABBREVS)
        is_initial = len(prev) >= 2 and prev[-1] == "." and prev[-2].isalpha() and (len(prev) == 2 or prev[-3].isspace())
        if is_abbrev or is_initial:
            merged[-1] = f"{prev} {part}"
        else:
            merged.append(part)

    return merged


def make_handler(engine: EngineState):
    class SidecarHandler(BaseHTTPRequestHandler):
        def log_message(self, format, *args):
            return

        def _send_json(self, status_code: int, payload: dict):
            body = json.dumps(payload, ensure_ascii=False).encode("utf-8")
            self.send_response(status_code)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

        def do_GET(self):
            if self.path == "/health":
                self._send_json(200, {
                    "status": "ok",
                    "model": engine.model_name,
                    "device": engine.device,
                    "compute_type": engine.compute_type,
                })
                return
            self._send_json(404, {"error": "Not found"})

        def do_POST(self):
            length = int(self.headers.get("Content-Length", "0"))
            raw = self.rfile.read(length) if length > 0 else b"{}"
            try:
                data = json.loads(raw.decode("utf-8"))
            except Exception as ex:
                self._send_json(400, {"error": f"Invalid JSON: {ex}"})
                return

            try:
                if self.path == "/translate":
                    text = str(data.get("text", "")).strip()
                    src = str(data.get("src", "en"))
                    tgt = str(data.get("tgt", "tr"))
                    translated = engine.translate_batch([text], src, tgt)[0] if text else ""
                    self._send_json(200, {"translation": translated})
                    return

                if self.path == "/translate_batch":
                    texts = [str(t) for t in data.get("texts", [])]
                    src = str(data.get("src", "en"))
                    tgt = str(data.get("tgt", "tr"))
                    translations = engine.translate_batch(texts, src, tgt)
                    self._send_json(200, {"translations": translations})
                    return

                self._send_json(404, {"error": "Not found"})
            except Exception as ex:
                self._send_json(500, {"error": str(ex)})

    return SidecarHandler


def main():
    parser = argparse.ArgumentParser(description="VelcoTranslate CTranslate2 Local Sidecar")
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=5000)
    parser.add_argument("--model-dir", required=True)
    parser.add_argument("--model-type", default="nllb")
    parser.add_argument("--device", default="auto")
    parser.add_argument("--compute-type", default="int8")
    parser.add_argument("--intra-threads", type=int, default=0)
    args = parser.parse_args()

    if args.host not in ("127.0.0.1", "localhost", "::1"):
        print("Refusing non-loopback host binding.", file=sys.stderr)
        sys.exit(2)

    engine = EngineState(args.model_dir, args.model_type, args.device, args.compute_type, args.intra_threads)
    server = ThreadingHTTPServer((args.host, args.port), make_handler(engine))
    server.serve_forever()


if __name__ == "__main__":
    main()
