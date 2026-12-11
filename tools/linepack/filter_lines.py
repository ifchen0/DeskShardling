"""Filter raw lines from gen_lines.py into a pack file the toy embeds.

Usage: python filter_lines.py <lang> <raw.jsonl> <out.txt>

Drops lines that are too long, carry emoji or unknown tags, or read too much like
another line; then Claude rates the rest and the weakest fifth goes. The pack is
one line each: comma-separated tags, a tab, the text (lines starting with # are
comments).
"""
import json
import os
import re
import shutil
import subprocess
import sys
from concurrent.futures import ThreadPoolExecutor

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from gen_lines import LANGS, WORKDIR, MODEL, first_array  # noqa: E402

TAG_SET = {"mon", "fri", "weekend", "morning", "lunch", "afternoon", "evening", "late",
           "spring", "summer", "autumn", "winter", "newyear", "lunarnewyear", "xmas",
           "rain", "hot", "cold"}
EMOJI = re.compile("[\\U0001F000-\\U0001FAFF\\u2600-\\u2604\\u2607-\\u26FF\\u2700-\\u27BF]")  # not U+2605/2606: star ratings
KEEP = 0.8          # share kept after rating


def width(s: str) -> int:
    return sum(2 if ord(c) >= 0x1100 and (ord(c) <= 0x115F or ord(c) >= 0x2E80) else 1 for c in s)


def grams(s: str, cjk: bool) -> set:
    s = re.sub(r"[\W_]+", "", s.lower())
    n = 2 if cjk else 4
    return {s[i:i + n] for i in range(max(1, len(s) - n + 1))}


def similar(a: set, b: set) -> bool:
    return len(a & b) / max(1, len(a | b)) >= 0.5


def rate(cli: str, lang: str, lines: list[str]) -> list[int]:
    listing = "\n".join(f"{i + 1}. {s}" for i, s in enumerate(lines))
    prompt = f"""These are speech-bubble lines for a tiny glass-cube desktop toy, in {LANGS[lang][0]}. Rate each
from 1 to 5: 5 = makes a reader smile on a glance; 3 = fine filler; 1 = flat, confusing, awkward wording, wrong
facts, or something that could offend. Judge as a native reader would.

{listing}

Reply with JSON only: [{{"n": <number>, "score": <1-5>}}]"""
    args = [cli, "-p", "--output-format", "json", "--model", MODEL, "--max-budget-usd", "0.5",
            "--system-prompt", "You rate short lines. Follow the requested output format exactly.",
            "--setting-sources", "project", "--no-session-persistence", "--strict-mcp-config", "--tools", ""]
    p = subprocess.run(args, input=prompt, capture_output=True, text=True, encoding="utf-8", cwd=WORKDIR, timeout=300)
    env = json.loads(p.stdout)
    scores = [3] * len(lines)           # unrated lines count as filler
    for item in first_array(env.get("result", "")) or []:
        if isinstance(item, dict) and isinstance(item.get("n"), int) and 1 <= item["n"] <= len(lines):
            scores[item["n"] - 1] = int(item.get("score", 3))
    return scores


def main():
    lang, raw, out = sys.argv[1], sys.argv[2], sys.argv[3]
    cjk = lang.startswith("zh")
    limit = 56 if cjk else 70           # display width: 28 CJK characters, 70 Latin
    items, seen = [], []
    stats = {"long": 0, "emoji": 0, "dup": 0}
    for line in open(raw, encoding="utf-8"):
        try:
            d = json.loads(line)
        except json.JSONDecodeError:
            continue
        say = " ".join(str(d.get("say", "")).split())
        if not say:
            continue
        if width(say) > limit:
            stats["long"] += 1
            continue
        if EMOJI.search(say):
            stats["emoji"] += 1
            continue
        g = grams(say, cjk)
        if any(similar(g, h) for h in seen):
            stats["dup"] += 1
            continue
        seen.append(g)
        tags = sorted({t for t in d.get("tags") or [] if t in TAG_SET})
        items.append((tags, say, str(d.get("form", ""))))
    print(f"{len(items)} kept before rating; dropped {stats}", file=sys.stderr)

    cli = shutil.which("claude")
    batches = [items[i:i + 80] for i in range(0, len(items), 80)]
    with ThreadPoolExecutor(4) as pool:
        results = list(pool.map(lambda b: rate(cli, lang, [s for _, s, _ in b]), batches))
    scored = [(score, it) for b, r in zip(batches, results) for it, score in zip(b, r)]
    scored.sort(key=lambda x: -x[0])
    keep = [it for score, it in scored[:int(len(scored) * KEEP)] if score >= 3]
    print(f"{len(keep)} kept after rating", file=sys.stderr)

    keep.sort(key=lambda it: (it[0], it[2]))
    with open(out, "w", encoding="utf-8", newline="\n") as f:
        f.write(f"# DeskShardling built-in lines ({lang}): tags<TAB>text. Made by tools/linepack.\n")
        for tags, say, _ in keep:
            f.write(f"{','.join(tags)}\t{say}\n")


if __name__ == "__main__":
    main()
