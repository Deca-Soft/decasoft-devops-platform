# 25. Secret classifier spike (DOP-104)

Can a small classifier, running inside the app process on CPU, flag "possible secret in prose" for the layer that asks
the person before sending (DOP-81)? This spike trained three candidates on the repository's scanner corpora plus
synthetic text, ran them in .NET through ONNX Runtime and measured them. Spike only: nothing is wired into the app.

Measured on 2026-12-07 on an 8-core Zen 4 desktop (32 GB). Every number below comes from a run recorded in
§9. App Service B1 was not measured.

## 1. Answer

| Question | Answer |
| --- | --- |
| Go or no-go | **Go for the approach, no-go for this build.** An in-process classifier after the rules is promising and affordable on the desktop, but the model trained here asks too often to ship ("Why not ship it" below) |
| Model | Multilingual MiniLM-L12, int8: the only candidate that keeps its recall on held-out templates and in Spanish, the fastest and the smallest on disk. It is the largest of the three in memory (§6.5) |
| Threshold | 0.9. Its scores sit near 0 or 1, so 0.5 to 0.9 changes little; 0.9 asks least. Chosen on the test split, like the model (§6) |
| How to score a message | **Line by line**, keeping the highest line score. Scored as one 510-token window, a multi-line message hides its secret line: recall falls from 99.5 % to 18 % (§6.3) |
| What it gets right | 12 of 12 `ProseForAskLayerTests` rows; 399 of 405 prose secrets from held-out templates, English and Spanish, at least 41 of 45 on each of the 9 templates (225 of the 405 have their direct translation in training, §4); 4 of 522 held-out ordinary chat lines asked |
| Why not ship it | 115 of 360 held-out "about a secret, holds none" rows ask (a `sha256:` digest, "Clave: la misma que en qa", "user / (pedísela a Lucía)"). 14 of 199 ordinary 3-to-15-line messages ask, 7 %. Sent whole and scored line by line, 3 of the 4 noise samples ask |
| Cost on the desktop, one thread | 113 MB model, 16 MB tokenizer. About 310 MB more private memory than an empty process (arena off), about 140 MB of it the tokenizer; 376 MB peak working set while loading. 54 ms for 1 KB, 1.1 s for 16 KB, 4.9 s for 64 KB, line by line |
| Decisions for Sebs | The targets the next round must meet (§8, item 3): recall per held-out template, the share of ordinary messages that ask, the 12 `ProseForAskLayerTests` rows |
| Before DOP-81 wires it in | A second training round with more kinds of harmless look-alikes and with multi-line examples, judged on an untouched held-out set against those targets (§8); then the same probe on B1, as a gate |

## 2. The question and its limits

The rule-based scanner (`ISecretScanner`, docs/23 §9) withholds what it finds, so it is built for precision. It gives
up on prose that only might hold a password: a passphrase of plain words, a value before its keyword, a hint such as
"la clave es el nombre de mi perro + 2023". `ProseForAskLayerTests` keeps those shapes for DOP-81. A hosted
classifier would receive the text itself, so the model has to run in the app.

What this spike does not settle:

- **Real chat.** No real user text was used. Every positive outside the repository's corpora is generated from
  templates written for this spike, so the scores say how well a model learns those templates and their neighbours,
  not how it does on what people actually type.
- **B1.** Latency and memory are from a desktop CPU with one ONNX Runtime thread. B1 has one vCPU, likely slower than
  this desktop core; §6.4 gives the measured numbers only.
- **An untouched test set.** The model and the threshold were both chosen by reading the test split's results, so
  every number below is optimistic. No set exists that nobody trained on or looked at.
- **Attacks.** Nobody tried to slip a secret past the model.

## 3. Candidates

| Model | Hugging Face repository and revision | License | Parameters (from the fp32 ONNX file) | Languages |
| --- | --- | --- | --- | --- |
| Multilingual MiniLM-L12 | `sentence-transformers/paraphrase-multilingual-MiniLM-L12-v2` @ `e8f8c211` | Apache-2.0 | about 118 M | 50+, Spanish included |
| DeBERTa-v3-small | `microsoft/deberta-v3-small` @ `a36c7390` | MIT | about 142 M | English |
| ModernBERT-base | `answerdotai/ModernBERT-base` @ `8949b909` | Apache-2.0 | about 150 M | English and code |

Multilingual MiniLM replaces the English `MiniLM-L12` named in the ticket's example, because the chat is in Spanish
and English. Most of each model's parameters are its vocabulary embeddings (250 k tokens for MiniLM, 128 k for
DeBERTa), which int8 quantization shrinks.

Licences of what would ship with the Web host:

| Component | Licence |
| --- | --- |
| The model and its tokenizer files | The model repository's licence (table above): the tokenizer files ship in the same repository. MiniLM's SentencePiece model comes from XLM-R |
| The fine-tuned model | Fine-tuned MiniLM or ModernBERT is a derivative of Apache-2.0 work: it ships with the Apache-2.0 licence text and the upstream NOTICE file, when there is one |
| `Microsoft.ML.OnnxRuntime` (with `.Managed`) | MIT |
| `Microsoft.ML.Tokenizers` | MIT |

The Python tools are for development only and never ship: `torch`, `numpy` and `protobuf` are BSD-3-Clause;
`transformers`, `onnx`, `sentencepiece`, `huggingface-hub` and `safetensors` Apache-2.0; `onnxruntime`, `onnxscript`
and `py-spy` MIT.

## 4. Data

All files live outside the repository, under `%USERPROFILE%\DevopsApp-ml\data`. Only `generate_dataset.py` is in the
repository.

| Source | Rows | Label | Split |
| --- | --- | --- | --- |
| `EvasionCorpusTests.Rows` | 544 | possible secret | 20 % test |
| `ProseForAskLayerTests.Rows` (the ambiguous prose) | 12 | possible secret | all test |
| `NoiseCorpusTests.Rows` | 170 | not a secret | 20 % test |
| The four noise samples (`SampleLines` to `FourthSampleLines`) | 265, 246, 327, 174 | not a secret | 50 % of each sample's lines test |
| Generated prose positives (46 templates, 26 English, 20 Spanish) | 2,070 | possible secret | 9 templates held out for test |
| Generated technical positives (14 templates) | 630 | possible secret | 3 held out |
| Generated hard negatives: text about secrets that holds none (43 templates) | 1,935 | not a secret | 8 held out |
| Generated plain negatives (12 templates) | 540 | not a secret | 3 held out |

- **Corpus commit.** The corpora were exported from `main` at 14adc1d, the branch's base (§9).
- **`KnownGaps`.** `EvasionCorpusTests.KnownGaps` did not exist at 14adc1d; it is on `main` now, with 5 rows. Two of
  them (the `.pgpass` and `sasl_passwd` lines without their file name) were already in `ProseForAskLayerTests` at
  14adc1d and are counted there. The other three were never scored, an open item for the next round: r7, a single word
  in an array named `passwords`; r10, a name, type and value table with an empty type; r11, an env table row whose name
  fills its column.
- **Generated values** are random characters or random words from short lists in the script: passwords, tokens, hex
  hashes, GUIDs, dates. Never a real key, never data from Azure or a tenant.
- **Held out by template, per language.** A held-out template's variants are all in test, so the model never saw that
  wording. It may have seen the same sentence in the other language: 5 of the 9 held-out prose templates have their
  direct translation in training, 225 of the 405 held-out prose rows (pairs and recall in §6.1). Templates 0 and 27
  translate each other and were both held out.
- **Duplicates.** 25 training and validation rows that repeated a test text word for word were dropped: 19
  noise-sample lines, 5 `NoiseCorpusTests` rows and 1 hard negative (the table counts rows before the drop). 5 of the
  522 held-out noise-sample lines are still near-duplicates of training lines: four differ only in indentation (two
  closing braces, two YAML keys) and one only in the case of its value.
- **Splits.** Train 4,710 rows (2,368 positive), validation 478 (236), test 1,700 (652).
- **Caveat on the 12 real prose rows.** The prose templates were written after reading them, and some training
  templates are close siblings ("passphrase: {words}", "contra {token}"). Their 12/12 below is therefore optimistic; the
  held-out templates are the fairer test.
- **Rules first.** The probe ran the real `SecretScanner` over the test split: it withholds all 100 evasion rows and
  all 135 technical positives, and none of the prose or negative rows. The classifier only ever sees the other 1,465
  rows (417 positive), so §6.1 reports those.
- **Messages.** 400 multi-line messages built only from test rows: 3 to 15 consecutive held-out noise-sample lines,
  and in half of them one held-out prose positive on a line of its own (§6.3).

## 5. Training and export

- **CPU, not GPU.** PyPI only serves the CPU build of PyTorch for Windows (`torch 2.15.0+cpu`); the CUDA builds come
  from download.pytorch.org, which the ticket's "PyPI only" rule excludes. All training ran on the CPU, 8 threads.
- **Settings**, the same for the three: 3 epochs, batch 16, at most 256 tokens, AdamW with weight decay 0.01, 10 %
  warm-up then linear decay, learning rate 3e-5 (5e-5 for MiniLM), seed 104, fixed revisions, `HF_HUB_OFFLINE=1` and
  `HF_HUB_DISABLE_TELEMETRY=1`, no wandb.
- **DeBERTa is stored in float16.** Loaded as stored, it trained in float16 on the CPU: one step took about 60 s and
  the loss became NaN within 50 steps. That run was stopped after 77 minutes. Every model is now loaded in float32.

| Model | Training time (wall clock) | Validation accuracy after epoch 3 |
| --- | --- | --- |
| Multilingual MiniLM-L12 | 580 s (a trial run of the probe shared the CPU for its first minutes) | 99.6 % |
| DeBERTa-v3-small | 923 s | 99.6 % |
| ModernBERT-base | 921 s | 99.6 % |

Exports took about a minute each.

- **Export.** `torch.onnx.export` (dynamo, opset 18) with two inputs, `input_ids` and `attention_mask`, and one output,
  `logits`. ONNX Runtime's dynamic quantization (`quantize_dynamic`, int8 weights) makes the int8 variant.
- **Parity.** The export script records the Python token ids and ONNX Runtime scores of every test row. The .NET
  probe tokenizes with `Microsoft.ML.Tokenizers` 3.0.0 from the model's own `tokenizer.json` (or its vocabulary and
  merges for ModernBERT) and compares.

| Model | Test rows | Token ids that differ from Python | Largest score gap, .NET vs Python (fp32 / int8) | Largest gap, ONNX vs PyTorch (fp32, first 200 test rows only) |
| --- | --- | --- | --- | --- |
| Multilingual MiniLM-L12 | 1,700 | 1 (`evasion:220`) | 0.00006 / 0.00001 | 0.000006 |
| DeBERTa-v3-small | 1,700 | 1 (`evasion:220`) | 0.00013 / 0.00005 | 0.000005 |
| ModernBERT-base | 1,700 | 0 | 0.0000001 / 0.0000001 | 0.00012 |

In both SentencePiece models the one row with different ids is `r3 esc ( B inside a token`. It holds a terminal
escape sequence, and its score stays within the gaps above.
ModernBERT matches only because the probe also loads its added tokens (runs of 2 to 24 spaces among them) before
the byte-level split.

## 6. Results

Thresholds apply to the probability of "possible secret". A message longer than 510 tokens is cut into windows of 510
tokens plus the two framing tokens, and its score is the highest window score. Training cut every row at 256 tokens,
so no model saw an input as long as a full window.

The model and the threshold were chosen by reading these test results; there was no separate set to confirm them on.
Precision depends on the mix: 28 % of the rows the rules pass are positives, a share real chat will not have. The
numbers that decide are the share of ordinary messages that ask (7 %, §6.3) and recall per held-out template (n = 9,
§6.1).

### 6.1 Quality on the text the rules pass

1,465 test rows, 417 of them possible secrets.

| Model | Variant | Threshold | Precision | Recall | Asked, a secret | Asked, not a secret | Missed |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Multilingual MiniLM-L12 | fp32 | 0.5 | 74.1 % | 99.0 % | 413 | 144 | 4 |
| Multilingual MiniLM-L12 | fp32 | 0.7 | 75.2 % | 99.0 % | 413 | 136 | 4 |
| Multilingual MiniLM-L12 | fp32 | 0.9 | 76.3 % | 98.6 % | 411 | 128 | 6 |
| Multilingual MiniLM-L12 | int8 | 0.5 | 74.5 % | 99.0 % | 413 | 141 | 4 |
| Multilingual MiniLM-L12 | int8 | 0.7 | 75.5 % | 98.8 % | 412 | 134 | 5 |
| **Multilingual MiniLM-L12** | **int8** | **0.9** | **77.0 %** | **98.6 %** | **411** | **123** | **6** |
| DeBERTa-v3-small | fp32 | 0.5 | 73.4 % | 84.7 % | 353 | 128 | 64 |
| DeBERTa-v3-small | fp32 | 0.7 | 74.6 % | 83.2 % | 347 | 118 | 70 |
| DeBERTa-v3-small | fp32 | 0.9 | 77.1 % | 82.5 % | 344 | 102 | 73 |
| DeBERTa-v3-small | int8 | 0.5 | 70.0 % | 89.0 % | 371 | 159 | 46 |
| DeBERTa-v3-small | int8 | 0.7 | 71.0 % | 87.1 % | 363 | 148 | 54 |
| DeBERTa-v3-small | int8 | 0.9 | 74.0 % | 85.4 % | 356 | 125 | 61 |
| ModernBERT-base | fp32 | 0.5 | 72.2 % | 81.8 % | 341 | 131 | 76 |
| ModernBERT-base | fp32 | 0.7 | 74.3 % | 79.9 % | 333 | 115 | 84 |
| ModernBERT-base | fp32 | 0.9 | 77.4 % | 74.8 % | 312 | 91 | 105 |
| ModernBERT-base | int8 | 0.5 | 73.4 % | 75.5 % | 315 | 114 | 102 |
| ModernBERT-base | int8 | 0.7 | 74.7 % | 71.0 % | 296 | 100 | 121 |
| ModernBERT-base | int8 | 0.9 | 78.4 % | 62.8 % | 262 | 72 | 155 |

On all 1,700 rows, rules ignored, MiniLM int8 at 0.9 has 83.9 % precision and 98.3 % recall; the per-run JSON files
keep every combination.

By group, int8, flagged / rows:

| Model | Threshold | Real prose rows | Prose, held-out templates | About a secret, holds none | Plain negatives | `NoiseCorpus` rows | Noise-sample lines |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Multilingual MiniLM-L12 | 0.5 | 12/12 | 401/405 | 128/360 | 6/135 | 1/31 | 6/522 |
| Multilingual MiniLM-L12 | 0.9 | 12/12 | 399/405 | 115/360 | 3/135 | 1/31 | 4/522 |
| DeBERTa-v3-small | 0.5 | 12/12 | 359/405 | 142/360 | 0/135 | 1/31 | 16/522 |
| DeBERTa-v3-small | 0.9 | 12/12 | 344/405 | 112/360 | 0/135 | 1/31 | 12/522 |
| ModernBERT-base | 0.5 | 12/12 | 303/405 | 110/360 | 0/135 | 1/31 | 3/522 |
| ModernBERT-base | 0.9 | 11/12 | 251/405 | 69/360 | 0/135 | 1/31 | 2/522 |

- **Spanish**, int8 at 0.9. Of the 45 "la clave del wifi es …" rows, DeBERTa misses 29 and ModernBERT 12. Of the 45
  "la clave es el nombre de mi {mascota} + {año}" rows, the ticket's own example, DeBERTa misses 18 and ModernBERT 42.
  MiniLM misses none of either.
- **int8.** Quantization costs MiniLM nothing measurable. It moves DeBERTa's scores both ways and costs ModernBERT 49
  prose rows at 0.9.

Recall per held-out prose template, int8 at 0.9, 45 rows each. Templates are held out per language (§4), so 5 of
them have their direct translation in training:

| Held-out template | Trained translation | MiniLM | DeBERTa | ModernBERT |
| --- | --- | --- | --- | --- |
| 7 "it's the same as staging but ending in {digits}" | 37 "es la misma que en staging pero termina en {digits}" | 44 | 36 | 14 |
| 13 "I set it to {en_wd} for now, change it later" | 35 "le puse {es_wd} por ahora, después la cambio" | 41 | 42 | 8 |
| 28 "la clave es el nombre de mi {pet_es} + {year}" | 5 "the password is my {pet_en}'s name plus {year}" | 45 | 27 | 3 |
| 40 "quedó {pw}, no la compartas" | 10 "{pw} is the new one for {host}, don't share it" | 45 | 45 | 43 |
| 43 "usuario {user}" and "contraseña: {es_phrase}" on two lines | 24, the same in English | 45 | 44 | 45 |
| **With a trained translation, 225 rows** | | **220 (97.8 %)** | **194 (86.2 %)** | **113 (50.2 %)** |
| 0 "the wifi password is {en_phrase}" | none (27, held out too) | 45 | 45 | 44 |
| 9 "{strict} is what I set as the {env} admin password" | none | 45 | 45 | 41 |
| 18 `{host}:{port}:app:{user}:{pw}` | none | 44 | 44 | 20 |
| 27 "la clave del wifi es {es_phrase}" | none (0, held out too) | 45 | 16 | 33 |
| **Without one, 180 rows** | | **179 (99.4 %)** | **150 (83.3 %)** | **138 (76.7 %)** |

MiniLM's recall does not rest on the trained translations: it misses 5 rows among the 225 that have one and 1 among
the 180 that do not.

### 6.2 The four noise samples

Each cell: held-out lines flagged at 0.5 / 0.7 / 0.9, then the score of the whole sample sent as one message and
scored in 510-token windows. Half of each sample's lines trained the model, so the whole-sample score is not a
held-out result.

| Model | Variant | Sample 1 (138 lines) | Sample 2 (134) | Sample 3 (167) | Sample 4 (83) | All four (522) |
| --- | --- | --- | --- | --- | --- | --- |
| Multilingual MiniLM-L12 | fp32 | 0 / 0 / 0; 0.99 | 0 / 0 / 0; 0.99 | 4 / 4 / 2; 1.00 | 2 / 2 / 2; 1.00 | 1.1 % / 1.1 % / 0.8 % |
| Multilingual MiniLM-L12 | int8 | 0 / 0 / 0; 0.99 | 0 / 0 / 0; 0.99 | 3 / 3 / 3; 1.00 | 3 / 2 / 1; 1.00 | 1.1 % / 1.0 % / 0.8 % |
| DeBERTa-v3-small | fp32 | 1 / 1 / 1; 0.00 | 2 / 2 / 2; 0.00 | 0 / 0 / 0; 0.00 | 10 / 10 / 8; 0.94 | 2.5 % / 2.5 % / 2.1 % |
| DeBERTa-v3-small | int8 | 1 / 1 / 1; 0.04 | 2 / 2 / 2; 0.06 | 3 / 2 / 1; 0.15 | 10 / 8 / 8; 0.96 | 3.1 % / 2.5 % / 2.3 % |
| ModernBERT-base | fp32 | 0 / 0 / 0; 0.32 | 0 / 0 / 0; 0.75 | 0 / 0 / 0; 0.44 | 5 / 5 / 3; 0.32 | 1.0 % / 1.0 % / 0.6 % |
| ModernBERT-base | int8 | 0 / 0 / 0; 0.06 | 0 / 0 / 0; 0.23 | 1 / 1 / 0; 0.21 | 2 / 2 / 2; 0.19 | 0.6 % / 0.6 % / 0.4 % |

Each whole sample scored line by line instead, every line included (training lines too), int8, lines at or above
0.5 / 0.7 / 0.9:

| Model | Sample 1 (265 lines) | Sample 2 (246) | Sample 3 (327) | Sample 4 (174) |
| --- | --- | --- | --- | --- |
| Multilingual MiniLM-L12 | 1 / 1 / 1 | 0 / 0 / 0 | 3 / 3 / 3 | 4 / 3 / 2 |
| DeBERTa-v3-small | 2 / 2 / 2 | 2 / 2 / 2 | 3 / 2 / 1 | 15 / 13 / 13 |
| ModernBERT-base | 0 / 0 / 0 | 0 / 0 / 0 | 1 / 1 / 0 | 4 / 3 / 2 |

Share of the four samples that would trigger "ask" when each is sent as one message, at 0.9:

| Model, int8 | Scored as one window set | Scored line by line |
| --- | --- | --- |
| Multilingual MiniLM-L12 | 4 of 4 | 3 of 4 (all but sample 2) |
| DeBERTa-v3-small | 1 of 4 (sample 4) | 4 of 4 |
| ModernBERT-base | 0 of 4 | 1 of 4 (sample 4) |

The samples are 174 to 327 lines long, far longer than a chat message, and a single asking line makes the whole
sample ask.

### 6.3 Multi-line messages

400 messages from test rows only (§4): 200 ordinary ones of 3 to 15 held-out noise-sample lines, and 200 with one
held-out prose secret added on a line of its own. They average 458 bytes, at most 1.1 KB. The rules withheld 3 of
them; the table counts the other 397 (199 ordinary). int8 variants.

| Model | Scored as | Threshold | Precision | Recall | Ordinary messages that would ask |
| --- | --- | --- | --- | --- | --- |
| Multilingual MiniLM-L12 | one message, 510-token windows | 0.9 | 72.0 % | 18.2 % | 14 of 199 (7.0 %) |
| Multilingual MiniLM-L12 | line by line | 0.5 | 90.8 % | 99.5 % | 20 of 199 (10.1 %) |
| Multilingual MiniLM-L12 | line by line | 0.7 | 91.2 % | 99.5 % | 19 of 199 (9.5 %) |
| **Multilingual MiniLM-L12** | **line by line** | **0.9** | **93.4 %** | **99.5 %** | **14 of 199 (7.0 %)** |
| DeBERTa-v3-small | one message, 510-token windows | 0.9 | 87.5 % | 31.8 % | 9 of 199 (4.5 %) |
| DeBERTa-v3-small | line by line | 0.9 | 82.1 % | 83.3 % | 36 of 199 (18.1 %) |
| ModernBERT-base | one message, 510-token windows | 0.9 | 100.0 % | 7.1 % | 0 of 199 (0.0 %) |
| ModernBERT-base | line by line | 0.9 | 94.1 % | 56.1 % | 7 of 199 (3.5 %) |

- Every model was trained on single lines, and scored as one window none of them finds a secret line among ordinary
  ones. Line by line, MiniLM finds 197 of 198.
- Ordinary messages that ask grow with length: MiniLM, line by line at 0.9, asks on 1 of 34 messages of 3 to 5
  lines, 6 of 81 of 6 to 10 lines and 7 of 85 of 11 to 15 lines (all 200 ordinary messages, the withheld one
  included).
- **A finding for the rules, not the classifier.** One of the three messages the rules withheld is ordinary: twelve
  clean `ThirdSampleLines` lines, among them a comma-separated header whose second column is named for a password's
  last change, followed by a data row. `NoiseCorpusTests` scans each sample line alone, so it never sees the pair.

### 6.4 Latency

One ONNX Runtime thread (`IntraOpNumThreads = 1`), sequential execution, tokenization included, one window or one line
at a time. The text is the four noise samples repeated up to the size. p50 / p95 over 100, 30 and 12 runs after two
warm-up runs; with 12 runs, the "p95" at 64 KB is the slowest of the 12. No other spike job ran during these runs.

| Model | Variant | Scored as | 1 KB | 16 KB | 64 KB | Tokens at 64 KB (windows) |
| --- | --- | --- | --- | --- | --- | --- |
| Multilingual MiniLM-L12 | fp32 | windows | 107 / 109 ms | 2.47 / 2.49 s | 10.2 / 12.7 s | 21,788 (43) |
| Multilingual MiniLM-L12 | int8 | windows | 53 / 56 ms | 1.33 / 1.62 s | 5.5 / 6.2 s | 21,788 (43) |
| **Multilingual MiniLM-L12** | **int8** | **line by line** | **54 / 57 ms** | **1.11 / 1.15 s** | **4.9 / 5.2 s** | |
| DeBERTa-v3-small | fp32 | windows | 195 / 269 ms | 4.92 / 6.23 s | 19.8 / 21.4 s | 19,882 (39) |
| DeBERTa-v3-small | int8 | windows | 108 / 112 ms | 3.03 / 3.31 s | 12.7 / 17.9 s | 19,882 (39) |
| DeBERTa-v3-small | int8 | line by line | 131 / 138 ms | 2.85 / 3.11 s | 12.0 / 16.0 s | |
| ModernBERT-base | fp32 | windows | 443 / 539 ms | 10.1 / 10.6 s | 41.2 / 44.6 s | 20,493 (41) |
| ModernBERT-base | int8 | windows | 169 / 173 ms | 4.26 / 6.11 s | 18.9 / 21.2 s | 20,493 (41) |
| ModernBERT-base | int8 | line by line | 196 / 211 ms | 3.85 / 4.06 s | 15.7 / 21.8 s | |

The line-by-line rows come from `measure-messages`, which runs a second, one-thread session for them.

The chat's user text is at most 4,000 characters by default and 16,000 at the ceiling (docs/23 §10), so the realistic
range is between the 1 KB and 16 KB columns. Interpolated between them, not measured, the default cap is roughly
250 ms line by line on this desktop core.

### 6.5 Memory and size

Private bytes of the probe process on Windows, a .NET console holding nothing else: 7 MB at start. "After 64 KB" is
after the whole test split and every latency run. The arena is ONNX Runtime's CPU memory arena
(`EnableCpuMemArena`, on by default); "off" is a separate run of the int8 variant with it disabled. With the arena
off, p50 was at most 8 % slower (MiniLM at most 5 %). p95 was up to 23 % slower for MiniLM at 16 KB and 37 % for
DeBERTa at 1 KB.

| Model | Variant | Model file | Tokenizer files | Load | After the tokenizer | After the session | After 64 KB, arena on | After 64 KB, arena off | Peak working set |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Multilingual MiniLM-L12 | fp32 | 450 MB | 16.3 MB | 1.6 s | 148 MB | 619 MB | 724 MB | | 986 MB |
| **Multilingual MiniLM-L12** | **int8** | **113 MB** | **16.3 MB** | **1.2 s** | **148 MB** | **285 MB** | **389 MB** | **317 MB** | **376 MB** |
| DeBERTa-v3-small | fp32 | 543 MB | 8.3 MB | 1.4 s | 81 MB | 660 MB | 956 MB | | 1,033 MB |
| DeBERTa-v3-small | int8 | 158 MB | 8.3 MB | 0.9 s | 81 MB | 277 MB | 571 MB | 308 MB | 510 MB |
| ModernBERT-base | fp32 | 573 MB | 1.3 MB | 0.9 s | 36 MB | 634 MB | 788 MB | | 808 MB |
| ModernBERT-base | int8 | 145 MB | 1.3 MB | 0.5 s | 36 MB | 210 MB | 362 MB | 232 MB | 344 MB |

- MiniLM's tokenizer alone takes about 140 MB, nearly all of it managed: `SentencePieceTokenizer.CreateFromTokenizerJson`
  over a 250,000-piece vocabulary. Loading its 5 MB `sentencepiece.bpe.model` instead may cost less; not measured.
- **The largest in memory.** With the arena off, MiniLM ends at 317 MB, DeBERTa at 308 MB and ModernBERT at 232 MB.
  MiniLM is the smallest on disk but the largest in memory, because of its tokenizer.
- **B1.** A B1 instance has 1 core and 1.75 GB
  ([App Service FAQ](https://learn.microsoft.com/azure/app-service/wordpress-faq)). docs/23 §2 puts the Web and Agents
  hosts on one Linux B1 plan, so they share that memory with each other and the operating system. MiniLM int8 with the
  arena off adds about 310 MB to the Web host: 17 % of the instance's total memory, and a larger share of what both
  hosts leave free, which nobody has measured. While loading, the probe's working set peaked at 376 MB. Linux and B1
  were not measured.

### 6.6 Rows it gets wrong

Multilingual MiniLM-L12, int8, threshold 0.9, on the 1,465 rows the rules let through. It asks on 123 harmless rows
and misses 6 secrets. Every `ProseForAskLayerTests` row scores 0.98 or more.

| Asks on harmless text | Rows | Source |
| --- | --- | --- |
| `sha256: ` followed by a 64-character hex digest | 45 of 45 | held-out template |
| "Clave: la misma que en {entorno}" | 33 of 45 | held-out template |
| "{usuario} / (pedísela a {nombre})" | 24 of 45 | held-out template |
| "my dog is called {word} and he is {n}" | 13 of 45 | held-out template |
| `kubectl get pods -n {env} \| grep {host}` | 3 of 45 | held-out template |
| `cd src && pwd`, `rabbitmqctl list_users`, "Te comparto el link del ticket: DOP-77" | 3 | `ThirdSampleLines` |
| A lock file's `"sha512"` value | 1 | `FourthSampleLines` |
| A 51-letter lower-case run (`letters-only base32 run`) | 1 | `NoiseCorpusTests.Rows` |

| Missed secrets | Rows | Source |
| --- | --- | --- |
| "I set it to {Word}{digits} for now, change it later" | 4 of 45 | held-out template |
| "it's the same as staging but ending in {digits}" (score 0.73) | 1 of 45 | held-out template |
| A `.pgpass` line without its file name | 1 of 45 | held-out template |

The pattern: the model learned surface cues of the training templates (a password keyword, a token-shaped string,
a pet's name) more than whether a value is being shared. A digest, a pointer to another environment, a "who to ask"
note and a dog's name look like secrets to it because no training template taught otherwise.

## 7. Integration sketch (written only, not wired in)

### 7.1 Where it runs

The classifier runs in the Web host on the text a person typed, after `ISecretScanner.Scan`, and only when the rules
found nothing. The rules keep their job: a hit withholds, as docs/23 §9 says.

| Step | What happens |
| --- | --- |
| 1 | `ISecretScanner.Scan` on the decoded text. A hit withholds it, as today |
| 2 | No hit: the classifier scores each non-blank line (a line over 510 tokens in windows) and keeps the highest score. Lines break at every line break the scanner recognises (`\r\n`, `\n`, `\r`, U+0085, U+2028, U+2029), not only `\n` |
| 3 | Below the threshold: the text is stored and sent |
| 4 | At or above it: nothing is stored or sent yet. The person sees "This may contain a password or key. Send it anyway?" with **Send** and **Edit**. Send stores and sends the text; Edit puts it back in the box |

Tool results and model output have no person to ask, so the classifier does not run on them; the rules alone guard
those paths.

### 7.2 Score to action

| Result | Action |
| --- | --- |
| Rules hit | Withhold, unchanged |
| Highest line score below the threshold | Send |
| Highest line score at or above it | Ask |
| Classifier error, cancellation past its time budget, or text over the size the host scores | Ask: the layer fails towards the person, as a scanner timeout counts as a hit (and its refusal says the scan ran out of time, `ScanLimit.OutOfTime`, DOP-140) |

The classifier never withholds on its own. A false withhold would block ordinary text on a reason nobody can read; a
false ask costs one click, and the person is the only one who knows whether "el nombre de mi perro + 2023" is a
password.

A score below the threshold is not a clearance: it is never logged or shown as "checked clean", and it never relaxes
another control. The ask is a courtesy prompt, not a security boundary. docs/12 must not count it as one, and it is
trivially evaded, for example by splitting a value across lines.

The ask and its answer are audited (for example `agent.secret_asked` with Send or Edit): the score, the model version
and the threshold, never the text (invariant 11).

### 7.3 One model, loaded once

- An Application port, for example `IProseSecretClassifier`, with one method that takes the text and a
  `CancellationToken` and returns the highest line score. The ONNX Runtime adapter lives in a new infrastructure
  project that only the Web host references, so Application gets no native package (invariant 1).
- The adapter is a **Singleton** holding the `InferenceSession` and the tokenizer: loading takes about 1.2 s and
  285 MB, so it happens once, at start-up. A load failure stops the host, like a failed options validation.
- A `SemaphoreSlim(1)` inside it scores one message at a time. B1 has one core, so two messages at once gain no
  throughput and would double the working memory; and the session never sees two `Run` calls at once.
- Session options as measured: `IntraOpNumThreads = 1`, `InterOpNumThreads = 1`, sequential execution, and
  `EnableCpuMemArena = false`, which saved 72 MB after a 64 KB text, with p50 at most 5 % slower and p95 up to 23 %
  slower (§6.5).
- **Time budget.** `session.Run` is synchronous and CPU-bound. On the desktop core, the default 4,000-character cap is
  roughly 250 ms and the 16,000-character ceiling about 1.1 s (§6.4); a B1 vCPU is slower. While it scores, that core
  serves no other circuit, and the semaphore makes a second message wait for the first. Scoring runs off the circuit's
  synchronization context under a time budget, and past the budget the layer asks (§7.2). The budget is set from the
  B1 measurement (§8, item 4).

### 7.4 Versioning

- The model file is named for its version (`secret-classifier-<model>-v<n>.int8.onnx`). The host's configuration
  names the version and the file's SHA-256, and the host refuses to start when the hash differs.
- The threshold belongs to a model version, as `Agent:Model` belongs to a red-team run (docs/23 §8): changing either
  means running the evaluation again.
- The evaluation is a `LocalOnly` test that runs the held-out split, the messages and `ProseForAskLayerTests` through
  the real model file and fails below the agreed numbers.
- The model file is not committed. It ships with the build from a private feed, pinned by version and hash; which feed
  is DOP-81's decision.
- Each ask records the version, so a later version's numbers can be compared on the same kind of traffic.

### 7.5 Memory on B1

| Item | Measured on the desktop (Windows) |
| --- | --- |
| Tokenizer | about 140 MB |
| Session, int8 weights | about 137 MB |
| Working memory after a 64 KB text, arena off | about 32 MB |
| Total over an empty process | about 310 MB: 17 % of a B1 instance's total 1.75 GB, which the Web host shares with the Agents host and the operating system. Of the memory both hosts leave free, the share is larger and unknown |
| Peak working set while loading | 376 MB |

Not measured: Linux, B1, and what the Web and Agents hosts already use there. Measuring both hosts on B1 with the
classifier loaded is a gate before DOP-81 wires it in (§8, item 4).

## 8. Recommendation

**Go for the approach, with Multilingual MiniLM-L12 int8, threshold 0.9, scored line by line. No-go for wiring in the
model trained here.**

Why this model:

- It is the only candidate that keeps its recall on held-out templates: 98.6 % after the rules, at least 41 of 45 on
  each held-out prose template, 99.5 % on multi-line messages line by line, every Spanish template included. It keeps
  it on the 180 held-out rows with no trained translation (179). DeBERTa and ModernBERT drop to 85 % and 63 % and miss
  the ticket's own example.
- It is the fastest, about 54 ms for a 1 KB message on one desktop thread, and the smallest on disk, 113 MB. It is
  the largest in memory: about 310 MB over an empty process, against about 300 MB for DeBERTa and 225 MB for
  ModernBERT, mostly its tokenizer (§6.5).
- int8 costs it nothing measurable, so fp32 has no reason to ship.

These numbers are optimistic: the model and the threshold were chosen on the test split, and 225 of the 405 held-out
prose rows have their direct translation in training (§4).

Why not this build:

- On held-out harmless templates it asks too often: a third of the "about a secret, holds none" rows, and 7 % of
  ordinary multi-line messages. Every one of those numbers comes from templates written for this spike; on real chat
  it is unknown.
- It was trained on single lines only.

What the next round needs, in DOP-81 or a ticket before it:

1. More kinds of harmless look-alikes in training: digests and hashes, "same as {env}", "ask {person}", user and pointer
   pairs, ordinary sentences about pets and names, shell commands. Then a new held-out set nobody has trained on or
   looked at: templates held out together with their translations, the threshold chosen on validation, and the
   held-out set scored once, at the end.
2. Multi-line training examples, so the model also learns a secret line among ordinary ones.
3. Targets set by Sebs before that run. A proposal: recall on held-out prose templates at least 95 %, reported per template, ordinary
   multi-line messages asking at most 2 %, the 12 `ProseForAskLayerTests` rows all asked. Precision is not a target:
   it follows the share of positives in the synthetic mix.
4. **Gate:** the same probe on B1, latency and both hosts' memory with the classifier loaded. DOP-81 wires nothing in
   until the time budget (§7.3) and the memory fit there. The smaller tokenizer load of §6.5 is measured in the same run.
5. The three `KnownGaps` rows not yet scored (§4).

Training is cheap enough to iterate: about 10 minutes for MiniLM on the CPU.

## 9. Commands used

Git Bash, from the worktree root, in this order. `tools/secret-classifier/README.md` has the same steps for
PowerShell. Python 3.14.2. The corpora and the rules that labelled them are `main`'s at 14adc1d, the branch's base:
on a later `main` the corpora hold `KnownGaps` and the scanner has changed, so the data step runs in a checkout of
14adc1d with the spike's probe (6d971a6) added.

```sh
ML="$USERPROFILE/DevopsApp-ml"
py -3.14 -m venv "$ML/venv"
PIP_NO_CACHE_DIR=1 "$ML/venv/Scripts/python.exe" -m pip install --index-url https://pypi.org/simple \
  -r tools/secret-classifier/requirements.txt

# Downloads, once: the files and revisions of §10
export HF_HOME="$ML/hf-cache" HF_HUB_DISABLE_TELEMETRY=1 HF_HUB_DISABLE_XET=1 HF_HUB_DOWNLOAD_TIMEOUT=30
"$ML/venv/Scripts/python.exe" -I - <<'EOF'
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
EOF

# Data, from main at 14adc1d
OLD=../DevopsApp-14adc1d
git worktree add --detach $OLD 14adc1d
git -C $OLD checkout 6d971a6 -- tools/secret-classifier/probe
dotnet build $OLD/tests/Decasoft.DevOpsPlatform.UnitTests/Decasoft.DevOpsPlatform.UnitTests.csproj
dotnet build -c Release $OLD/tools/secret-classifier/probe
OLD_PROBE="dotnet $OLD/tools/secret-classifier/probe/bin/Release/net10.0/SecretClassifierProbe.dll"
$OLD_PROBE export-corpus $OLD/tests/Decasoft.DevOpsPlatform.UnitTests/bin/Debug/net10.0/Decasoft.DevOpsPlatform.UnitTests.dll "$ML/data/corpus.jsonl"
"$ML/venv/Scripts/python.exe" -I tools/secret-classifier/generate_dataset.py "$ML/data"
$OLD_PROBE label-rules "$ML/data/test.jsonl" "$ML/data/rules-test.jsonl"
$OLD_PROBE label-rules "$ML/data/messages.jsonl" "$ML/data/rules-messages.jsonl"

# The probe of this checkout, for measurement and the file scan
dotnet build -c Release tools/secret-classifier/probe
PROBE="dotnet tools/secret-classifier/probe/bin/Release/net10.0/SecretClassifierProbe.dll"

# Training and export, one model at a time
export HF_HUB_OFFLINE=1
for model in deberta-v3-small multilingual-minilm-l12 modernbert-base; do
  "$ML/venv/Scripts/python.exe" -I -u -X utf8 tools/secret-classifier/train.py $model "$ML/data" "$ML/models/$model"
  "$ML/venv/Scripts/python.exe" -I -u -X utf8 tools/secret-classifier/export_onnx.py $model "$ML/models/$model" "$ML/data"
done

# Measurement, one process at a time, nothing else running
for model in multilingual-minilm-l12 deberta-v3-small modernbert-base; do
  for variant in fp32 int8; do
    $PROBE measure "$ML/models/$model" $variant "$ML/data" "$ML/results/$model-$variant.json" --threads 1
  done
  $PROBE measure "$ML/models/$model" int8 "$ML/data" "$ML/results/noarena/$model-int8.json" --threads 1 --no-arena
  $PROBE measure-messages "$ML/models/$model" int8 "$ML/data" "$ML/results/messages/$model-int8.json"
done

# The scanner over every committed file of the spike
$PROBE scan-files tools/secret-classifier docs/25-secret-classifier-spike.md docs/README.md docs/bridge/index.json
```

## 10. Downloads

All public, none needed a login. Model files came from the models' own Hugging Face organisations over HTTPS
(`HF_HUB_DISABLE_XET=1` after the Xet transfer stalled), into `%USERPROFILE%\DevopsApp-ml\hf-cache`.

| What | Source | Size |
| --- | --- | --- |
| `microsoft/deberta-v3-small`: `config.json`, `pytorch_model.bin`, `spm.model`, `tokenizer_config.json` | huggingface.co, revision `a36c739020e01763fe789b4b85e2df55d6180012` | 286 MB (`pytorch_model.bin`; the repository has no safetensors file, so it is read with PyTorch's weights-only loader) |
| `answerdotai/ModernBERT-base`: `config.json`, `model.safetensors`, `tokenizer.json`, `tokenizer_config.json`, `special_tokens_map.json` | huggingface.co, revision `8949b909ec900327062f0ebf497f51aef5e6f0c8` | 599 MB + 2 MB |
| `sentence-transformers/paraphrase-multilingual-MiniLM-L12-v2`: `config.json`, `model.safetensors`, `tokenizer.json`, `tokenizer_config.json`, `special_tokens_map.json`, `sentencepiece.bpe.model` | huggingface.co, revision `e8f8c211226b894fcb81acc59f3b34ba3efd5f42` | 471 MB + 14 MB |
| Python 3.14.2 packages, pinned in `tools/secret-classifier/requirements.txt`: `torch` 2.15.0 (CPU), `transformers` 5.26.0, `tokenizers` 0.23.3, `huggingface-hub` 2.6.0, `onnx` 1.23.2, `onnxruntime` 1.32.0, `onnxscript` 0.7.2, `numpy` 2.5.5, `sentencepiece` 0.2.3, `protobuf` 7.36.2, `safetensors` 0.8.0 and their dependencies (not pinned); `py-spy` 0.4.4, not in the file, to find the float16 problem | pypi.org (`--index-url https://pypi.org/simple`) | venv 1.1 GB installed (`torch` 557 MB, `transformers` 132 MB, `onnxruntime` 54 MB) |
| NuGet: `Microsoft.ML.OnnxRuntime` 1.32.0 (with `.Managed`), `Microsoft.ML.Tokenizers` 3.0.0 | nuget.org, the repository's only package source | 184 MB + 1 MB + 0.3 MB (packages) |

`datasets` and `optimum` were not needed. The trained models, ONNX files, logs and results are on
a second drive (`$ML` pointed there for those steps), because the system drive had 5 GB free during the run.

## Reviews

- **Round 1, 2026-12-07.** Fixed: MiniLM called the smallest in memory (it is the largest, §6.5); held-out templates
  whose translation was trained, now split out with recall per template (§4, §6.1); model and threshold chosen on the
  test split, and precision tied to the synthetic mix (§2, §6); `KnownGaps` and the corpus commit (§4, §9); pinned
  packages, download calls and Python version (§9, §10); B1 cores, shared memory, load peak, time budget and the B1
  gate (§6.5, §7.3, §8); licences (§3); a low score is no clearance (§7.2); line breaks (§7.1, probe); arena p95,
  the 12-run p95, the 200-row parity, the 256-token training cut, noise near-duplicates, the hard-negative count;
  README steps; comments in the probe.
- **Round 2, 2026-12-07.** A fresh fix check found all 14 round 1 findings fixed, rebuilt the per-template recall table
  from the result files, and scanned the committed files clean. The B1 figures (one core, 1.75 GB) were checked on
  Learn: https://learn.microsoft.com/azure/app-service/wordpress-faq. Ready for Sebs.
