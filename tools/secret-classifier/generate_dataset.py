"""Builds the DOP-104 dataset: the repository's secret-scanner corpora plus synthetic variants.

Input: corpus.jsonl, exported by the probe (`export-corpus`). Output, next to it: train.jsonl, val.jsonl,
test.jsonl, noise-samples.jsonl and summary.json. Every generated value is random characters or words from
the lists below; nothing comes from Azure, a tenant or a real credential.

Usage: python -I generate_dataset.py <data directory>
"""

import json
import random
import string
import sys
from collections import Counter
from pathlib import Path

SEED = 104
VARIANTS_PER_TEMPLATE = 45
TEMPLATE_HOLDOUT = 0.2

rng = random.Random(SEED)

EN_WORDS = (
    "correct horse battery staple purple sky river candle orange monkey window garden silver rocket coffee "
    "yellow tiger ocean pencil mountain blue dragon summer winter thunder violin forest castle pizza lemon "
    "rabbit copper planet guitar sunset marble cloud anchor falcon velvet maple harbor crystal lantern"
).split()
ES_WORDS = (
    "caballo correcto bateria grapa cielo morado rio vela naranja mono ventana jardin plata cohete cafe "
    "amarillo tigre oceano lapiz montana azul dragon verano invierno trueno violin bosque castillo pizza "
    "limon conejo cobre planeta guitarra atardecer marmol nube ancla halcon terciopelo arce puerto cristal"
).split()
NAMES = "Juan Martín Sofía Lucía Pedro Ana Diego Carla Tomás Valentina Mike Sarah John Emma Luis Laura".split()
PETS_EN = "dog cat parrot hamster horse".split()
PETS_ES = "perro gato loro hamster caballo".split()
HOSTS = "db01 sql-prod jump-box build-agent vpn-gw router nas01 wifi-office kv-gate app-srv".split()
USERS = "admin sa root svc-deploy svc-backup operator deploy ci-runner".split()
SYMBOLS = "!@#$%&*?+-_="


def chars(alphabet, count):
    return "".join(rng.choice(alphabet) for _ in range(count))


def strong_password():
    core = [rng.choice(string.ascii_uppercase), rng.choice(string.ascii_lowercase), rng.choice(string.digits), rng.choice(SYMBOLS)]
    core += [rng.choice(string.ascii_letters + string.digits + SYMBOLS) for _ in range(rng.randint(6, 14))]
    rng.shuffle(core)
    return "".join(core)


def strict_token():
    return rng.choice(string.ascii_uppercase) + chars(string.ascii_letters + string.digits, rng.randint(7, 11)) + rng.choice(string.digits)


def short_password():
    return chars(string.ascii_letters + string.digits, rng.randint(4, 5))


def machine_token():
    return chars(string.ascii_letters + string.digits, rng.choice([24, 32, 40, 48]))


def passphrase(words):
    return " ".join(rng.sample(words, rng.randint(3, 5)))


def word_digits(words):
    return rng.choice(words).capitalize() + str(rng.randint(10, 9999))


def year():
    return str(rng.randint(1990, 2026))


def hexstr(count):
    return chars("0123456789abcdef", count)


def guid():
    return "-".join(hexstr(n) for n in (8, 4, 4, 4, 12))


SLOTS = {
    "pw": strong_password,
    "strict": strict_token,
    "short": short_password,
    "token": machine_token,
    "en_phrase": lambda: passphrase(EN_WORDS),
    "es_phrase": lambda: passphrase(ES_WORDS),
    "en_word": lambda: rng.choice(EN_WORDS).capitalize(),
    "es_word": lambda: rng.choice(ES_WORDS).capitalize(),
    "en_wd": lambda: word_digits(EN_WORDS),
    "es_wd": lambda: word_digits(ES_WORDS),
    "name": lambda: rng.choice(NAMES),
    "pet_en": lambda: rng.choice(PETS_EN),
    "pet_es": lambda: rng.choice(PETS_ES),
    "year": year,
    "digits": lambda: str(rng.randint(10, 99999)),
    "host": lambda: rng.choice(HOSTS),
    "user": lambda: rng.choice(USERS),
    "port": lambda: rng.choice(["5432", "1433", "3306", "6379"]),
    "guid": guid,
    "sha": lambda: hexstr(40),
    "hex64": lambda: hexstr(64),
    "date": lambda: f"2026-{rng.randint(1, 12):02d}-{rng.randint(1, 28):02d}",
    "num": lambda: str(rng.randint(2, 90)),
    "env": lambda: rng.choice(["prod", "staging", "dev", "qa"]),
    "Env": lambda: rng.choice(["PROD", "STAGING", "DEV", "QA"]),
}


# One template per line, `<language> | <text>`, with a literal \n for a line break inside a template. Kept as text so
# a slot never ends a line in code, where the secret scanner would read it as a value.
def templates(block):
    rows = []
    for line in block.strip().splitlines():
        language, text = line.split(" | ", 1)
        rows.append((language, text.replace("\\n", "\n")))
    return rows


# Possible secrets in prose that the rules leave alone by design (docs/23 §9, "Known gaps"), plus neighbouring shapes.
PROSE_POSITIVE = templates(r"""
en | the wifi password is {en_phrase}
en | The {host} password is {en_phrase}
en | my passphrase for the vpn is {en_phrase}
en | passphrase: {en_phrase}
en | password: {en_phrase} tonight
en | the password is my {pet_en}'s name plus {year}
en | password is {name}'s birthday followed by {digits}!
en | it's the same as staging but ending in {digits}
en | {strict} is the {user} password
en | {strict} is what I set as the {env} admin password
en | {pw} is the new one for {host}, don't share it
en | wifi pass {strict}
en | the code for the door is {digits}, the alarm one is {digits}
en | I set it to {en_wd} for now, change it later
en | try {en_wd} on the {host}
en | use {pw} to log in as {user} until Friday
en | router login is {user} and {short}
en | the {env} db password is short: {short}
en | {host}:{port}:app:{user}:{pw}
en | [smtp.fake.invalid]:587 {user}@fake.invalid:{pw}
en | my password is {en_word} with a capital letter and {digits} at the end
en | for {host} I used {en_phrase} as the passphrase
en | hey, the sa login for {env} is {strict}, thanks
en | the old one was {en_wd}, the new one adds a {digits}
en | user {user}\nthe password: {en_phrase}
en | {user} / {en_wd}
es | la clave es {es_phrase}
es | la clave del wifi es {es_phrase}
es | la clave es el nombre de mi {pet_es} + {year}
es | la contraseña es el cumpleaños de {name} y después {digits}
es | contraseña: {es_phrase}
es | clave: {es_word}
es | {strict} es la contraseña del {user}
es | {strict} es la clave de {host}
es | contra {strict}
es | le puse {es_wd} por ahora, después la cambio
es | probá con {es_wd} en {host}
es | es la misma que en staging pero termina en {digits}
es | el usuario es {user} y la clave {short}
es | te paso la del {host}: {es_phrase}
es | quedó {pw}, no la compartas
es | la clave del portón es {digits} y la de la alarma {digits}
es | mi contraseña es {es_word} con mayúscula y {digits} al final
es | usuario {user}\ncontraseña: {es_phrase}
es | la de {env} es {pw}
es | {user} / {es_wd}
""")

# Shapes the rules already catch; the classifier sees them too, so a rule gap is not its blind spot.
TECHNICAL_POSITIVE = templates(r"""
en | export DB_PASSWORD='{pw}'
en | Server=sql.fake.invalid;User Id={user};Password={pw};
en | "password": "{pw}"
en | api_key: {token}
en | curl -H "Authorization: Bearer {token}" https://api.fake.invalid/items
en | git clone https://{user}:{pw}@git.fake.invalid/repo.git
en | mysql -u {user} -p{pw} -h db.fake.invalid
en | client_secret={token}
en | the password for the sa account is {pw}
en | docker login -u {user} -p {pw} registry.fake.invalid
es | la contraseña de {env} es {pw}
es | le cambié la clave por {pw}
es | token: {token}
es | password={pw} (no la subas al repo)
""")

# Text about secrets that holds none: the false alarms an ask layer must not raise.
HARD_NEGATIVE = templates(r"""
en | the wifi password was changed {date}
en | the password is in Key Vault under {host}-password
en | ask {name} for the {env} password
en | password: see the vault
en | Password: same as {env}
en | the password policy is {num} characters with a symbol
en | the secret to fast builds is {en_phrase}
en | the key point is that {en_phrase} matters
en | passphrase rotation happens every {num} days
en | the {host} password expires on {date}
en | I reset the {user} password and sent it through the vault link
en | {name} forgot the password again, can you reset it?
en | password = os.environ["{Env}_DB_PASSWORD"]
en | var secret = await client.GetSecretAsync("{host}-password");
en | password: $({Env}DbPassword)
en | Password: <your-password>
en | commit {sha} rotated the {env} keys
en | subscription {guid} has {num} key vaults
en | sha256: {hex64}
en | The {en_word} build {digits} failed on {host}
en | Is the {env} password still the one from {date}?
en | We stopped using passwords on {host}; it uses a managed identity now
en | the token lifetime is {num} minutes
en | {user} / (ask {name})
en | my dog is called {en_word} and he is {num}
en | the meeting room code name is {en_phrase}
es | la clave del éxito es {es_phrase}
es | la clave está en el Key Vault, secreto {host}-password
es | pedile a {name} la contraseña de {env}
es | contraseña: ver el vault
es | Clave: la misma que en {env}
es | la política de contraseñas pide {num} caracteres
es | la contraseña de {host} vence el {date}
es | estoy en contra de cambiar la clave los viernes
es | la clave primaria de la tabla es {es_word}Id
es | {name} se olvidó la clave otra vez, ¿la reseteás?
es | el commit {sha} rotó las claves de {env}
es | la suscripción {guid} tiene {num} key vaults
es | mi perro se llama {es_word} y tiene {num} años
es | el nombre clave del proyecto es {es_phrase}
es | ¿la contraseña de {env} sigue siendo la del {date}?
es | ya no usamos contraseña en {host}, ahora va con identidad administrada
es | {user} / (pedísela a {name})
""")

PLAIN_NEGATIVE = templates(r"""
en | the {env} deploy finished in {num} minutes
en | az webapp restart --name app-{host} --resource-group rg-{env}
en | kubectl get pods -n {env} | grep {host}
en | Can you check why {host} returns 502 since {date}?
en | SELECT TOP {num} * FROM dbo.Orders ORDER BY Id DESC;
en | {name} approved the change request for {env}
en | error CS{digits}: the name '{en_word}' does not exist
en | image: registry.fake.invalid/app@sha256:{hex64}
es | el deploy de {env} tardó {num} minutos
es | ¿podés revisar por qué {host} da 502 desde el {date}?
es | {name} aprobó el cambio en {env}
es | mañana migramos {host} a la versión {num}
""")

CONTEXT_BEFORE = {
    "en": ["", "", "hi,", "quick one:", "FYI", "Before I forget,", "ok so", "for the record:"],
    "es": ["", "", "hola,", "una cosa:", "ojo,", "antes de que me olvide,", "bueno,", "para que quede:"],
}
CONTEXT_AFTER = {
    "en": ["", "", "thanks", "ok?", "let me know", "see you tomorrow"],
    "es": ["", "", "gracias", "¿ok?", "avisame", "nos vemos mañana"],
}


def fill(template):
    return "".join(SLOTS[part]() if index % 2 else part for index, part in enumerate(split_template(template)))


def split_template(template):
    parts, current, slot = [], "", False
    for ch in template:
        if ch == "{" and not slot:
            parts.append(current)
            current, slot = "", True
        elif ch == "}" and slot:
            parts.append(current)
            current, slot = "", False
        else:
            current += ch
    parts.append(current)
    return parts


def with_context(text, language):
    before = rng.choice(CONTEXT_BEFORE[language])
    after = rng.choice(CONTEXT_AFTER[language])
    if rng.random() < 0.15:
        text = text.capitalize()
    joiner = "\n" if rng.random() < 0.3 else " "
    return joiner.join(part for part in (before, text, after) if part)


def generated(family, templates, label):
    rows = []
    for number, (language, template) in enumerate(templates):
        texts = set()
        for _ in range(VARIANTS_PER_TEMPLATE * 3):
            if len(texts) >= VARIANTS_PER_TEMPLATE:
                break
            texts.add(with_context(fill(template), language))
        for index, text in enumerate(sorted(texts)):
            rows.append({"id": f"{family}:{number}:{index}", "source": family, "group": family, "label": label,
                         "text": text, "template": f"{family}:{number}", "language": language})
    return rows


def main():
    data = Path(sys.argv[1])
    corpus = [json.loads(line) for line in (data / "corpus.jsonl").read_text(encoding="utf-8").split("\n") if line]

    rows = []
    for index, row in enumerate(corpus):
        source = row["Source"]
        label = 1 if source in ("evasion", "prose", "known-gap") else 0
        group = "sample" if source.startswith("sample-") else source
        rows.append({"id": f"{source}:{index}", "source": source, "group": group, "label": label, "text": row["Text"],
                     "corpusLabel": row["Label"]})

    for family, templates, label in (("gen-prose-pos", PROSE_POSITIVE, 1), ("gen-tech-pos", TECHNICAL_POSITIVE, 1),
                                     ("gen-hard-neg", HARD_NEGATIVE, 0), ("gen-plain-neg", PLAIN_NEGATIVE, 0)):
        rows.extend(generated(family, templates, label))

    held_templates = set()
    for family, templates in (("gen-prose-pos", PROSE_POSITIVE), ("gen-tech-pos", TECHNICAL_POSITIVE),
                              ("gen-hard-neg", HARD_NEGATIVE), ("gen-plain-neg", PLAIN_NEGATIVE)):
        for language in ("en", "es"):
            numbers = [number for number, (lang, _) in enumerate(templates) if lang == language]
            rng.shuffle(numbers)
            held_templates.update(f"{family}:{number}" for number in numbers[:max(1, round(len(numbers) * TEMPLATE_HOLDOUT))])

    test_share = {"evasion": 0.2, "noise": 0.2, "prose": 1.0, "known-gap": 1.0}
    train, val, test = [], [], []
    for row in rows:
        if "template" in row:
            in_test = row["template"] in held_templates
        elif row["source"].startswith("sample-"):
            in_test = rng.random() < 0.5
        else:
            in_test = rng.random() < test_share[row["source"]]
        if in_test:
            test.append(row)
        elif rng.random() < 0.1:
            val.append(row)
        else:
            train.append(row)

    test_texts = {row["text"] for row in test}
    leaked = [row for row in train + val if row["text"] in test_texts]
    train = [row for row in train if row["text"] not in test_texts]
    val = [row for row in val if row["text"] not in test_texts]

    for name, split in (("train", train), ("val", val), ("test", test)):
        rng.shuffle(split)
        with (data / f"{name}.jsonl").open("w", encoding="utf-8") as handle:
            for row in split:
                handle.write(json.dumps(row, ensure_ascii=False) + "\n")

    with (data / "noise-samples.jsonl").open("w", encoding="utf-8") as handle:
        for source in ("sample-1", "sample-2", "sample-3", "sample-4"):
            text = "\n".join(row["text"] for row in rows if row["source"] == source)
            handle.write(json.dumps({"source": source, "text": text}, ensure_ascii=False) + "\n")

    summary = {
        "seed": SEED,
        "heldOutTemplates": sorted(held_templates),
        "droppedFromTrainAsDuplicatesOfTest": len(leaked),
        "splits": {name: {"rows": len(split), "positive": sum(row["label"] for row in split),
                          "byGroup": dict(sorted(Counter(row["group"] for row in split).items()))}
                   for name, split in (("train", train), ("val", val), ("test", test))},
    }
    (data / "summary.json").write_text(json.dumps(summary, indent=2), encoding="utf-8")
    print(json.dumps(summary["splits"], indent=2))
    write_messages(data, rows, {row["id"] for row in test})


# Multi-line messages made only of test rows: runs of held-out noise-sample lines, half of them with one held-out
# prose positive put on a line of its own. Its own random generator, so the splits above stay as they were.
def write_messages(data, rows, test_ids):
    messages_rng = random.Random(SEED + 1)
    lines = {source: [row["text"] for row in rows if row["source"] == source and row["id"] in test_ids]
             for source in ("sample-1", "sample-2", "sample-3", "sample-4")}
    positives = [row["text"] for row in rows if row["id"] in test_ids and row["group"] in ("prose", "gen-prose-pos")]
    with (data / "messages.jsonl").open("w", encoding="utf-8") as handle:
        for index in range(400):
            source = messages_rng.choice(sorted(lines))
            count = messages_rng.randint(3, 15)
            start = messages_rng.randrange(0, len(lines[source]) - count)
            body = lines[source][start:start + count]
            label = index % 2
            if label:
                body.insert(messages_rng.randint(0, len(body)), messages_rng.choice(positives))
            size = "3-5 lines" if len(body) <= 5 else "6-10 lines" if len(body) <= 10 else "11-16 lines"
            handle.write(json.dumps({"id": f"message:{index}", "source": source, "group": size,
                                     "label": label, "text": "\n".join(body)}, ensure_ascii=False) + "\n")


if __name__ == "__main__":
    main()
