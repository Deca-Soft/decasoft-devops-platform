"""Exports a fine-tuned classifier to ONNX (fp32 and dynamic int8) with the files the .NET probe needs.

Writes model.onnx, model.int8.onnx, the tokenizer file(s), probe.json and parity.jsonl (the Python token ids and
ONNX Runtime scores of every test row, which the probe compares with its own) into the model directory.

Usage: python -I export_onnx.py <model key> <model directory> <data directory>
"""

import json
import shutil
import sys
from pathlib import Path

import numpy
import onnxruntime
import torch
from onnxruntime.quantization import QuantType, quantize_dynamic
from transformers import AutoModelForSequenceClassification, AutoTokenizer

MAX_LENGTH = 512
OPSET = 18


class Logits(torch.nn.Module):
    def __init__(self, model):
        super().__init__()
        self.model = model

    def forward(self, input_ids, attention_mask):
        return self.model(input_ids=input_ids, attention_mask=attention_mask).logits


def tokenizer_files(key, hf_directory, directory):
    if key in ("deberta-v3-small", "multilingual-minilm-l12"):
        shutil.copy(hf_directory / "tokenizer.json", directory / "tokenizer.json")
        return {"tokenizer": "sentencepiece-json", "tokenizerFile": "tokenizer.json", "mergesFile": None,
                "addedTokensFile": None}
    definition = json.loads((hf_directory / "tokenizer.json").read_text(encoding="utf-8"))
    model = definition["model"]
    (directory / "vocab.json").write_text(json.dumps(model["vocab"], ensure_ascii=False), encoding="utf-8")
    merges = [merge if isinstance(merge, str) else " ".join(merge) for merge in model["merges"]]
    (directory / "merges.txt").write_text("#version: 0.2\n" + "\n".join(merges) + "\n", encoding="utf-8")
    # ModernBERT matches its added tokens (runs of spaces among them) before the byte-level split.
    added = {token["content"]: token["id"] for token in definition["added_tokens"]}
    (directory / "added-tokens.json").write_text(json.dumps(added, ensure_ascii=False), encoding="utf-8")
    return {"tokenizer": "bpe-bytelevel", "tokenizerFile": "vocab.json", "mergesFile": "merges.txt",
            "addedTokensFile": "added-tokens.json"}


def chunks(ids, cls_id, sep_id):
    room = MAX_LENGTH - 2
    for start in range(0, max(len(ids), 1), room):
        yield [cls_id] + ids[start:start + room] + [sep_id]


def score(session, ids, cls_id, sep_id):
    best = 0.0
    for chunk in chunks(ids, cls_id, sep_id):
        array = numpy.array([chunk], dtype=numpy.int64)
        logits = session.run(["logits"], {"input_ids": array, "attention_mask": numpy.ones_like(array)})[0][0]
        best = max(best, float(1.0 / (1.0 + numpy.exp(logits[0] - logits[1]))))
    return best


def main():
    key, directory, data = sys.argv[1], Path(sys.argv[2]), Path(sys.argv[3])
    hf_directory = directory / "hf"
    tokenizer = AutoTokenizer.from_pretrained(hf_directory)
    model = AutoModelForSequenceClassification.from_pretrained(hf_directory, attn_implementation="eager", dtype=torch.float32).eval()

    sample = tokenizer(["export check", "a longer sentence for the export check"], padding=True, return_tensors="pt")
    batch, sequence = torch.export.Dim("batch"), torch.export.Dim("sequence", max=MAX_LENGTH)
    fp32 = directory / "model.onnx"
    torch.onnx.export(Logits(model), (sample["input_ids"], sample["attention_mask"]), str(fp32),
                      input_names=["input_ids", "attention_mask"], output_names=["logits"], opset_version=OPSET,
                      dynamo=True, external_data=False, verbose=False,
                      dynamic_shapes={"input_ids": {0: batch, 1: sequence}, "attention_mask": {0: batch, 1: sequence}})
    quantized = directory / "model.int8.onnx"
    quantize_dynamic(str(fp32), str(quantized), weight_type=QuantType.QInt8)

    card = {"name": key, **tokenizer_files(key, hf_directory, directory),
            "clsId": tokenizer.cls_token_id, "sepId": tokenizer.sep_token_id, "maxLength": MAX_LENGTH}
    (directory / "probe.json").write_text(json.dumps(card, indent=2), encoding="utf-8")

    sessions = {name: onnxruntime.InferenceSession(str(path), providers=["CPUExecutionProvider"])
                for name, path in (("fp32", fp32), ("int8", quantized))}
    # Not splitlines(): it also breaks at U+2028 and U+2029, which some corpus rows hold inside their text.
    rows = [json.loads(line) for line in (data / "test.jsonl").read_text(encoding="utf-8").split("\n") if line]
    torch_gap = 0.0
    with (directory / "parity.jsonl").open("w", encoding="utf-8") as handle:
        for index, row in enumerate(rows):
            ids = tokenizer(row["text"], add_special_tokens=False)["input_ids"]
            scores = {name: score(session, ids, card["clsId"], card["sepId"]) for name, session in sessions.items()}
            if index < 200 and len(ids) <= MAX_LENGTH - 2:
                with torch.no_grad():
                    tensor = torch.tensor([[card["clsId"]] + ids + [card["sepId"]]])
                    logits = model(input_ids=tensor, attention_mask=torch.ones_like(tensor)).logits[0]
                    torch_gap = max(torch_gap, abs(float(torch.softmax(logits, -1)[1]) - scores["fp32"]))
            handle.write(json.dumps({"id": row["id"], "ids": ids, "scoreFp32": scores["fp32"], "scoreQuantized": scores["int8"]}) + "\n")

    report = {"fp32Bytes": fp32.stat().st_size, "int8Bytes": quantized.stat().st_size, "torchVersusOnnxMaxGap": torch_gap}
    (directory / "export-log.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(report)


if __name__ == "__main__":
    main()
