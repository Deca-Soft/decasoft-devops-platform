"""Fine-tunes one candidate encoder as a two-class "possible secret" classifier, locally, offline.

Usage: python -I train.py <model key> <data directory> <output directory>
Model keys: deberta-v3-small, modernbert-base, multilingual-minilm-l12.
Set HF_HOME to the model cache, HF_HUB_OFFLINE=1 and HF_HUB_DISABLE_TELEMETRY=1 first.
"""

import json
import math
import os
import random
import sys
import time
from pathlib import Path

import torch
from transformers import AutoModelForSequenceClassification, AutoTokenizer

MODELS = {
    "deberta-v3-small": ("microsoft/deberta-v3-small", "a36c739020e01763fe789b4b85e2df55d6180012", 3e-5),
    "modernbert-base": ("answerdotai/ModernBERT-base", "8949b909ec900327062f0ebf497f51aef5e6f0c8", 3e-5),
    "multilingual-minilm-l12": ("sentence-transformers/paraphrase-multilingual-MiniLM-L12-v2",
                                "e8f8c211226b894fcb81acc59f3b34ba3efd5f42", 5e-5),
}
EPOCHS = 3
BATCH = 16
MAX_LENGTH = 256
SEED = 104


def read(path):
    # Not splitlines(): it also breaks at U+2028 and U+2029, which some corpus rows hold inside their text.
    return [json.loads(line) for line in path.read_text(encoding="utf-8").split("\n") if line]


def batches(rows, tokenizer, shuffle):
    order = sorted(range(len(rows)), key=lambda index: len(rows[index]["text"]))
    groups = [order[start:start + BATCH] for start in range(0, len(order), BATCH)]
    if shuffle:
        random.shuffle(groups)
    for group in groups:
        encoded = tokenizer([rows[index]["text"] for index in group], truncation=True, max_length=MAX_LENGTH,
                            padding=True, return_tensors="pt")
        labels = torch.tensor([rows[index]["label"] for index in group])
        yield encoded, labels


def evaluate(model, rows, tokenizer):
    model.eval()
    correct = 0
    with torch.no_grad():
        for encoded, labels in batches(rows, tokenizer, shuffle=False):
            predictions = model(input_ids=encoded["input_ids"], attention_mask=encoded["attention_mask"]).logits.argmax(-1)
            correct += int((predictions == labels).sum())
    model.train()
    return correct / len(rows)


def main():
    if os.environ.get("HF_HUB_OFFLINE") != "1" or os.environ.get("HF_HUB_DISABLE_TELEMETRY") != "1":
        sys.exit("Set HF_HUB_OFFLINE=1 and HF_HUB_DISABLE_TELEMETRY=1.")
    key, data, output = sys.argv[1], Path(sys.argv[2]), Path(sys.argv[3])
    repository, revision, learning_rate = MODELS[key]
    random.seed(SEED)
    torch.manual_seed(SEED)
    torch.set_num_threads(8)

    tokenizer = AutoTokenizer.from_pretrained(repository, revision=revision)
    # deberta-v3-small is stored in float16; loading it as stored trains in float16 on CPU: slow, and the loss goes to NaN.
    model = AutoModelForSequenceClassification.from_pretrained(repository, revision=revision, num_labels=2, dtype=torch.float32)
    train, val = read(data / "train.jsonl"), read(data / "val.jsonl")

    steps = EPOCHS * math.ceil(len(train) / BATCH)
    warmup = steps // 10
    optimizer = torch.optim.AdamW(model.parameters(), lr=learning_rate, weight_decay=0.01)
    scheduler = torch.optim.lr_scheduler.LambdaLR(
        optimizer, lambda step: min((step + 1) / warmup, max(0.0, (steps - step) / (steps - warmup))))

    log = {"model": key, "repository": repository, "revision": revision, "epochs": EPOCHS, "batch": BATCH, "maxLength": MAX_LENGTH,
           "learningRate": learning_rate, "trainRows": len(train), "valRows": len(val), "device": "cpu", "epochLog": []}
    started = time.perf_counter()
    model.train()
    for epoch in range(EPOCHS):
        total = 0.0
        for step, (encoded, labels) in enumerate(batches(train, tokenizer, shuffle=True)):
            loss = model(input_ids=encoded["input_ids"], attention_mask=encoded["attention_mask"], labels=labels).loss
            loss.backward()
            torch.nn.utils.clip_grad_norm_(model.parameters(), 1.0)
            optimizer.step()
            scheduler.step()
            optimizer.zero_grad()
            total += loss.item()
            if step % 50 == 0:
                print(f"epoch {epoch} step {step} loss {loss.item():.4f} {time.perf_counter() - started:.0f}s", flush=True)
        accuracy = evaluate(model, val, tokenizer)
        log["epochLog"].append({"epoch": epoch, "meanLoss": total / (step + 1), "valAccuracy": accuracy,
                                "elapsedSeconds": round(time.perf_counter() - started)})
        print(log["epochLog"][-1], flush=True)

    log["trainSeconds"] = round(time.perf_counter() - started)
    output.mkdir(parents=True, exist_ok=True)
    model.save_pretrained(output / "hf")
    tokenizer.save_pretrained(output / "hf")
    (output / "train-log.json").write_text(json.dumps(log, indent=2), encoding="utf-8")
    print(f"trained in {log['trainSeconds']} s")


if __name__ == "__main__":
    main()
