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

## Running it

PowerShell, from the repository root. `$ml` holds the venv, the model cache and the data; `$out` the trained models
and results.

```powershell
$ml = '~\DevopsApp-ml'; $out = 'D:\DevopsApp-ml'
py -3.14 -m venv "$ml\venv"
& "$ml\venv\Scripts\python.exe" -m pip install --no-cache-dir --index-url https://pypi.org/simple torch numpy transformers sentencepiece protobuf onnx onnxruntime onnxscript

$env:HF_HOME = "$ml\hf-cache"; $env:HF_HUB_DISABLE_TELEMETRY = '1'; $env:HF_HUB_DISABLE_XET = '1'
# Download the files and revisions listed in the doc once, then work offline:
$env:HF_HUB_OFFLINE = '1'

dotnet build tests/Decasoft.DevOpsPlatform.UnitTests/Decasoft.DevOpsPlatform.UnitTests.csproj
dotnet build -c Release tools/secret-classifier/probe
$probe = 'tools/secret-classifier/probe/bin/Release/net10.0/SecretClassifierProbe.dll'
dotnet $probe export-corpus tests/Decasoft.DevOpsPlatform.UnitTests/bin/Debug/net10.0/Decasoft.DevOpsPlatform.UnitTests.dll "$ml\data\corpus.jsonl"
& "$ml\venv\Scripts\python.exe" -I tools/secret-classifier/generate_dataset.py "$ml\data"
dotnet $probe label-rules "$ml\data\test.jsonl" "$ml\data\rules-test.jsonl"
dotnet $probe label-rules "$ml\data\messages.jsonl" "$ml\data\rules-messages.jsonl"

# Per model key: multilingual-minilm-l12, deberta-v3-small, modernbert-base. One job at a time.
$key = 'multilingual-minilm-l12'
& "$ml\venv\Scripts\python.exe" -I -u -X utf8 tools/secret-classifier/train.py $key "$ml\data" "$out\models\$key"
& "$ml\venv\Scripts\python.exe" -I -u -X utf8 tools/secret-classifier/export_onnx.py $key "$out\models\$key" "$ml\data"
dotnet $probe measure "$out\models\$key" int8 "$ml\data" "$out\results\$key-int8.json" --threads 1
dotnet $probe measure "$out\models\$key" int8 "$ml\data" "$out\results\noarena\$key-int8.json" --threads 1 --no-arena
dotnet $probe measure-messages "$out\models\$key" int8 "$ml\data" "$out\results\messages\$key-int8.json"

dotnet $probe scan-files tools/secret-classifier docs/25-secret-classifier-spike.md docs/README.md
```

- `-X utf8` keeps the ONNX exporter's progress marks from failing on the Windows console encoding; `-I` ignores
  `PYTHONUTF8`, so the flag is needed.
- `measure` writes one JSON result: precision and recall on the test split at 0.5, 0.7 and 0.9 (all rows, and only the
  rows the rules pass), the held-out noise-sample lines flagged, each whole sample's score, latency at 1, 16 and 64 KB,
  memory at each stage, file sizes, and whether its token ids and scores match the Python ones.
- `measure-messages` scores the multi-line messages as whole windows and line by line, and times line-by-line scoring
  on one thread.
- `scan-files` runs `SecretScanner.Scan` over each file (and `ScanJson` over `.json` files) and exits 1 on any hit.
