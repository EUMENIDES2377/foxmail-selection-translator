import json
import os
import re
import sys
from pathlib import Path

root = Path(__file__).resolve().parent
os.chdir(root)
sys.path.insert(0, str(root / "vendor"))

import ctranslate2
import langid
import sentencepiece

routes = {"en": ("en_zh",), "ru": ("ru_en", "en_zh"), "es": ("es_en", "en_zh")}
models = {}


class BpeTokenizer:
    def __init__(self, path):
        from sacremoses import MosesDetokenizer, MosesPunctNormalizer, MosesTokenizer
        from subword_nmt.apply_bpe import BPE

        self.tokenizer = MosesTokenizer("es")
        self.detokenizer = MosesDetokenizer("en")
        self.normalizer = MosesPunctNormalizer("es")
        with path.open(encoding="utf-8") as codes:
            self.bpe = BPE(codes)

    def encode(self, text, out_type=str):
        return self.bpe.segment_tokens(self.tokenizer.tokenize(self.normalizer.normalize(text)))

    def decode(self, tokens):
        return self.detokenizer.detokenize(" ".join(tokens).replace("@@ ", "").split())


def translate_text(text, route):
    for step in route:
        if step not in models:
            folder = Path("models") / ("translate-" + step + "-1_9")
            model_path = folder / "sentencepiece.model"
            tokenizer = (
                sentencepiece.SentencePieceProcessor(model_proto=model_path.read_bytes())
                if model_path.exists() else BpeTokenizer(folder / "bpe.model")
            )
            models[step] = (
                tokenizer,
                ctranslate2.Translator(str(folder / "model"), device="cpu", intra_threads=2),
            )
        pieces, model = models[step]
        tokens = pieces.encode(text, out_type=str)
        if not tokens:
            return text
        if len(tokens) > 450:
            pos = len(text) // 2
            space = text.rfind(" ", pos // 2, pos)
            split = space + 1 if space >= 0 else pos
            return translate_text(text[:split], route[route.index(step):]) + translate_text(
                text[split:], route[route.index(step):]
            )
        result = model.translate_batch([tokens], beam_size=3)[0]
        text = pieces.decode(result.hypotheses[0]).replace("▁", " ").strip()
    return text


def translate_line(line, route):
    text, spans = line["text"], line["spans"]
    if not text.strip():
        return text
    if not spans:
        return translate_text(text, route)

    # Translate the sentence together when the model retains the placeholders.
    parts, values = [], []
    last = 0
    for index, span in enumerate(spans):
        start, end = span["start"], span["end"]
        parts.extend((text[last:start], " ZXQ%04dQXZ " % index))
        values.append(text[start:end])
        last = end
    parts.append(text[last:])
    translated = translate_text("".join(parts), route)
    marker = r"Z\s*X\s*Q\s*((?:\d\s*){4})Q\s*X\s*Z"
    seen = [int(re.sub(r"\s", "", m)) for m in re.findall(marker, translated, re.I)]
    if sorted(seen) == list(range(len(values))):
        return re.sub(marker, lambda m: values[int(re.sub(r"\s", "", m[1]))], translated, flags=re.I)

    # Preserve the original spelling even when the model rewrites markers.
    output = []
    for index, part in enumerate(parts):
        if index % 2:
            output.append(values[index // 2])
        elif part.strip():
            leading = part[:len(part) - len(part.lstrip())]
            trailing = part[len(part.rstrip()):]
            output.append(leading + translate_text(part.strip(), route) + trailing)
        else:
            output.append(part)
    return "".join(output)


def translate_lines(lines):
    raw = "\n".join(item["text"] for item in lines)
    language, _ = langid.classify(raw)
    route = routes.get(language)
    if not route:
        return {"language": language}
    return {
        "language": language,
        "translation": "\r\n".join(line.get("prefix", "") + translate_line(line, route) for line in lines),
    }


def write_result(result):
    sys.stdout.buffer.write(json.dumps(result, ensure_ascii=False).encode("utf-8") + b"\n")
    sys.stdout.buffer.flush()


if __name__ == "__main__":
    if "--worker" in sys.argv:
        for request in sys.stdin.buffer:
            lines = json.loads(request)
            if lines is None:
                if "en_zh" not in models:
                    langid.load_model()
                    translate_text("Hello.", routes["en"])
                write_result({})
            else:
                write_result(translate_lines(lines))
    else:
        write_result(translate_lines(json.loads(sys.stdin.buffer.read())))
