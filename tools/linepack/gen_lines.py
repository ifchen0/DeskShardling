"""Generate DeskShardling's built-in line pack with the Claude Code CLI.

Usage: python gen_lines.py <lang> <out.jsonl> [rounds]
  lang: zh-Hant | zh-Hans | en

Each round asks for remarks on a few generic desk-life topics in many forms;
results are appended to out.jsonl as {"form", "tags", "say"} objects. Run
filter_lines.py afterwards to drop long, duplicate and weak lines.
"""
import json
import os
import random
import shutil
import subprocess
import sys
from concurrent.futures import ThreadPoolExecutor

# Runs in DeskShardling's own Claude folder: its settings keep CLAUDE.md and hooks out.
WORKDIR = os.path.join(os.environ["LOCALAPPDATA"], "DeskShardling", "claude")
MODEL = "sonnet"

LANGS = {
    "zh-Hant": ("Traditional Chinese as written in Taiwan", "25 characters, with full-width punctuation"),
    "zh-Hans": ("Simplified Chinese as written in mainland China", "25 characters, with full-width punctuation"),
    "en": ("English", "60 characters"),
}

TOPICS = [
    "Monday morning", "Friday afternoon", "the weekend coming", "lunch", "coffee or tea", "meetings",
    "the email inbox", "deadlines", "rebooting", "software updates", "bugs", "Wi-Fi", "the printer",
    "passwords", "keyboard and mouse", "too many browser tabs", "backups", "tangled cables",
    "low battery", "video calls and the mute button", "to-do lists", "procrastination",
    "working late at night", "rain", "summer heat", "cold weather", "spring", "autumn",
    "New Year", "Lunar New Year", "Christmas", "the afternoon slump", "a messy desk",
    "being a little glass cube with water inside", "the desktop and its icons", "notifications",
    "snacks", "posture and stretching", "the commute", "taking a day off", "the end of the day",
    "the screen's brightness", "the clock", "a cup going cold", "the chair", "loading spinners",
    "error messages", "the recycle bin", "copy and paste", "the cursor",
]

FORMS = """- jab: a dry, teasing jab;
- aside: a lesser-known fact or practical catch (only facts you are sure of);
- mutter: what a coworker at the next desk would mutter;
- news: a breaking-news flash, opening with a tag like 【快訊】 or "BREAKING:";
- ad: an advertising slogan;
- commit: a commit message ("fix: ...", "feat: ...");
- forecast: a weather forecast or a daily horoscope;
- notice: an official notice or a warning sticker;
- review: a product review opening with a star rating like ★★☆☆☆;
- trailer: a movie-trailer line;
- wanted: a lost-and-found or missing notice;
- advice: an advice column: a reader's short question and the answer;
- poem: a three-line short poem, the lines joined by " / ";
- voice: a thing on or around the desk speaking for itself, in the first person;
- toy: the toy's own first-person reaction, as a little glass cube with water inside, sitting on the desk;
- bet: a bet or a prediction;
- parody: a proverb, an idiom or an old public-domain saying reworded (never a line from a film, game, song or book still under copyright)."""

TAGS = ("mon, fri, weekend (Saturday or Sunday), morning, lunch, afternoon, evening, late (after 22:00), "
        "spring, summer, autumn, winter, newyear (1 January), lunarnewyear, xmas, "
        "rain (raining now), hot (a hot day, 30 °C or more), cold (a cold day, 15 °C or less)")


def prompt(lang: str, topics: list[str]) -> str:
    name, length = LANGS[lang]
    return f"""A tiny glass-cube desktop toy (water sloshes inside it) now and then says one short line in a speech bubble,
for anyone at a computer: office workers, students, people at home. Write lines for it about these topics:
{", ".join(topics)}.

Write 40 lines, spread over the topics, in these forms; use every form at least once and at most four times each:
{FORMS}

Prefer forms whose frame is recognised at a glance (a news tag, a star rating, "Wanted:", "Today's forecast:"),
so a line lands even on a skim; write the frame in the line's language. No jokes that need a pun on a technical term or special knowledge. Every line
must stand on its own: anyone should get it without context. Vary how lines are built; not the same pattern twice.

Write every line in {name}, at most {length}. No emoji, no greetings, no brands, products, companies or real
people; never mention being an AI. Nothing mean, crude, political or religious.

Tags say when a line fits: give a line tags only when it is about that time ({TAGS}); most lines need none.
A line with several tags is said only when all of them hold.

Reply with JSON only: [{{"form": "<form>", "tags": ["<tag>", ...], "say": "<line>"}}]"""


def first_array(text: str):
    dec = json.JSONDecoder()
    for i, c in enumerate(text):
        if c == "[":
            try:
                v, _ = dec.raw_decode(text[i:])
                if isinstance(v, list):
                    return v
            except json.JSONDecodeError:
                continue
    return None


def run(cli: str, lang: str, topics: list[str]):
    args = [cli, "-p", "--output-format", "json", "--model", MODEL, "--max-budget-usd", "0.5",
            "--system-prompt", "You write short lines for a desktop toy. Follow the requested output format exactly.",
            "--setting-sources", "project", "--no-session-persistence", "--strict-mcp-config", "--tools", ""]
    p = subprocess.run(args, input=prompt(lang, topics), capture_output=True, text=True, encoding="utf-8",
                       cwd=WORKDIR, timeout=300)
    env = json.loads(p.stdout)
    if env.get("is_error"):
        raise RuntimeError(env.get("result") or env.get("subtype"))
    items = first_array(env.get("result", "")) or []
    return [i for i in items if isinstance(i, dict) and isinstance(i.get("say"), str)], env.get("total_cost_usd", 0)


def main():
    lang, out = sys.argv[1], sys.argv[2]
    rounds = int(sys.argv[3]) if len(sys.argv) > 3 else 25
    cli = shutil.which("claude")
    if cli is None:
        sys.exit("claude not on PATH")
    rng = random.Random()
    batches = []
    for _ in range(rounds):
        batches.append(rng.sample(TOPICS, 4))
    total, cost = 0, 0.0
    with ThreadPoolExecutor(4) as pool, open(out, "a", encoding="utf-8") as f:
        for topics, fut in zip(batches, [pool.submit(run, cli, lang, b) for b in batches]):
            try:
                items, c = fut.result()
            except Exception as e:  # one failed round doesn't stop the rest
                print(f"failed ({', '.join(topics)}): {e}", file=sys.stderr)
                continue
            for i in items:
                tags = i.get("tags") if isinstance(i.get("tags"), list) else []
                f.write(json.dumps({"form": i.get("form", ""), "tags": tags, "say": i["say"].strip()},
                                   ensure_ascii=False) + "\n")
            total += len(items)
            cost += c or 0
            print(f"{len(items)} lines ({', '.join(topics)})", file=sys.stderr)
    print(f"{total} lines, {cost:.2f} USD", file=sys.stderr)


if __name__ == "__main__":
    main()
