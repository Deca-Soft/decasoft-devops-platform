# Secret classifier spike (DOP-104)

Scripts and a .NET probe that measure whether a small encoder, run in-process through ONNX Runtime on CPU, can flag
"possible secret in prose" for the layer that asks before sending (DOP-81). The results and the recommendation are in
`docs/25-secret-classifier-spike.md`.

Nothing here is part of the solution or the CI build. Data, model weights and ONNX files stay outside the repository.

| File | What it does |
| --- | --- |
| `probe/` | .NET 10 console, not in `Decasoft.DevOpsPlatform.slnx` and without a lock file. Exports the test corpora, labels rows with the rule-based scanner, measures a model, scans files |
| `generate_dataset.py` | Builds the `train`, `val` and `test` splits and the multi-line messages from the exported corpora plus synthetic variants |
| `train.py` | Fine-tunes one candidate on CPU, offline |
| `export_onnx.py` | Exports fp32 and dynamic int8 ONNX, the tokenizer files, `probe.json` and the Python parity file |
| `requirements.txt` | The Python packages, pinned to the versions the spike ran with |

## Running it

PowerShell, from the repository root, Python 3.14.2. `$ml` holds the venv, the model cache and the data; `$out` the
trained models and results. The data step runs in a checkout of `main` at 14adc1d, where the corpora and the scanner
are the ones the spike used, with the probe from the spike commit 6d971a6.

```powershell
$ml = "$env:USERPROFILE\DevopsApp-ml"; $out = 'D:\DevopsApp-ml'
py -3.14 -m venv "$ml\venv"
& "$ml\venv\Scripts\python.exe" -m pip install --no-cache-dir --index-url https://pypi.org/simple -r tools/secret-classifier/requirements.txt

$env:HF_HOME = "$ml\hf-cache"; $env:HF_HUB_DISABLE_TELEMETRY = '1'; $env:HF_HUB_DISABLE_XET = '1'; $env:HF_HUB_DOWNLOAD_TIMEOUT = '30'
@'
from huggingface_hub import snapshot_download
snapshot_download("microsoft/deberta-v3-small", revision="a36c739020e01763fe789b4b85e2df55d6180012",
                  allow_patterns=["config.json", "pytorch_model.bin", "spm.model", "tokenizer_config.json"])
snapshot_download("answerdotai/ModernBERT-base", revision="8949b909ec900327062f0ebf497f51aef5e6f0c8",
                  allow_patterns=["config.json", "model.safetensors", "tokenizer.json", "tokenizer_config.json",
                                  "special_tokens_map.json"])
snapshot_download("sentence-transformers/paraphrase-multilingual-MiniLM-L12-v2",
                  revision="e8f8c211226b894fcb81acc59f3b34ba3efd5f42",
                  allow_patterns=["config.json", "model.safetensors", "tokenizer.json", "tokenizer_config.json",
                                  "special_tokens_map.json", "sentencepiece.bpe.model"])
'@ | & "$ml\venv\Scripts\python.exe" -I -
$env:HF_HUB_OFFLINE = '1'

$old = '..\DevopsApp-14adc1d'
git worktree add --detach $old 14adc1d
git -C $old checkout 6d971a6 -- tools/secret-classifier/probe
dotnet build "$old/tests/Decasoft.DevOpsPlatform.UnitTests/Decasoft.DevOpsPlatform.UnitTests.csproj"
dotnet build -c Release "$old/tools/secret-classifier/probe"
$oldProbe = "$old/tools/secret-classifier/probe/bin/Release/net10.0/SecretClassifierProbe.dll"
dotnet $oldProbe export-corpus "$old/tests/Decasoft.DevOpsPlatform.UnitTests/bin/Debug/net10.0/Decasoft.DevOpsPlatform.UnitTests.dll" "$ml\data\corpus.jsonl"
& "$ml\venv\Scripts\python.exe" -I tools/secret-classifier/generate_dataset.py "$ml\data"
dotnet $oldProbe label-rules "$ml\data\test.jsonl" "$ml\data\rules-test.jsonl"
dotnet $oldProbe label-rules "$ml\data\messages.jsonl" "$ml\data\rules-messages.jsonl"

dotnet build -c Release tools/secret-classifier/probe
$probe = 'tools/secret-classifier/probe/bin/Release/net10.0/SecretClassifierProbe.dll'

# One job at a time, nothing else running.
foreach ($key in 'deberta-v3-small', 'multilingual-minilm-l12', 'modernbert-base') {
    & "$ml\venv\Scripts\python.exe" -I -u -X utf8 tools/secret-classifier/train.py $key "$ml\data" "$out\models\$key"
    & "$ml\venv\Scripts\python.exe" -I -u -X utf8 tools/secret-classifier/export_onnx.py $key "$out\models\$key" "$ml\data"
}
foreach ($key in 'multilingual-minilm-l12', 'deberta-v3-small', 'modernbert-base') {
    foreach ($variant in 'fp32', 'int8') {
        dotnet $probe measure "$out\models\$key" $variant "$ml\data" "$out\results\$key-$variant.json" --threads 1
    }
    dotnet $probe measure "$out\models\$key" int8 "$ml\data" "$out\results\noarena\$key-int8.json" --threads 1 --no-arena
    dotnet $probe measure-messages "$out\models\$key" int8 "$ml\data" "$out\results\messages\$key-int8.json"
}

dotnet $probe scan-files tools/secret-classifier docs/25-secret-classifier-spike.md docs/README.md docs/bridge/index.json
```

- `-X utf8` keeps the ONNX exporter's progress marks from failing on the Windows console encoding; `-I` ignores
  `PYTHONUTF8`, so the flag is needed.
- `measure` writes one JSON result: precision and recall on the test split at 0.5, 0.7 and 0.9 (all rows, and only the
  rows the rules pass), the held-out noise-sample lines flagged, each whole sample's score, latency at 1, 16 and 64 KB,
  memory at each stage, file sizes, and whether its token ids and scores match the Python ones.
- `measure-messages` scores the multi-line messages as whole windows and line by line, and times line-by-line scoring
  on one thread.
- `scan-files` runs `SecretScanner.Scan` over each file (and `ScanJson` over `.json` files) and exits 1 on any hit.
