#!/usr/bin/env python3
"""
SentinelPBX — KB Indexer
Indicizza i documenti markdown in docs/ e produce kb.json con gli embeddings,
usato dal servizio .NET per le citazioni RAG dell'agente RCA.

Zero dipendenze esterne: solo libreria standard + Ollama in locale.

Uso:
    python build_kb.py [--ollama http://localhost:11434] [--model nomic-embed-text]
"""
import argparse
import json
import re
import sys
import urllib.error
import urllib.request
from pathlib import Path

HERE = Path(__file__).parent
DOCS = HERE / "docs"
OUT = HERE / "kb.json"


def embed(base_url: str, model: str, text: str) -> list[float]:
    """Chiede a Ollama l'embedding di un testo."""
    payload = json.dumps({"model": model, "prompt": text}).encode()
    req = urllib.request.Request(
        f"{base_url}/api/embeddings",
        data=payload,
        headers={"Content-Type": "application/json"},
    )
    with urllib.request.urlopen(req, timeout=120) as resp:
        return json.load(resp)["embedding"]


def chunk_markdown(path: Path) -> list[tuple[str, str]]:
    """Divide un file markdown in (titolo, testo) per ogni sezione '## '."""
    text = path.read_text(encoding="utf-8")
    parts = re.split(r"^## ", text, flags=re.MULTILINE)
    chunks = []
    for part in parts[1:]:  # parts[0] = eventuale preambolo prima del primo '##'
        lines = part.splitlines()
        title = lines[0].strip()
        body = "\n".join(lines[1:]).strip()
        if body:
            chunks.append((f"{path.stem} — {title}", body))
    return chunks


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--ollama", default="http://localhost:11434")
    ap.add_argument("--model", default="nomic-embed-text")
    args = ap.parse_args()

    docs = sorted(DOCS.glob("*.md"))
    if not docs:
        print(f"Nessun documento in {DOCS}", file=sys.stderr)
        return 1

    entries = []
    for doc in docs:
        for title, body in chunk_markdown(doc):
            print(f"  embedding: {title[:70]}")
            try:
                vec = embed(args.ollama, args.model, f"{title}\n{body}")
            except urllib.error.URLError as exc:
                print(
                    f"ERRORE: Ollama non raggiungibile su {args.ollama} ({exc}).\n"
                    f"Avvia i container e scarica il modello: "
                    f"docker exec sentinel-ollama ollama pull {args.model}",
                    file=sys.stderr,
                )
                return 2
            entries.append(
                {
                    "id": f"kb-{len(entries):03d}",
                    "title": title,
                    "text": body,
                    "embedding": vec,
                }
            )

    OUT.write_text(json.dumps(entries, ensure_ascii=False), encoding="utf-8")
    print(f"OK: {len(entries)} voci scritte in {OUT}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
