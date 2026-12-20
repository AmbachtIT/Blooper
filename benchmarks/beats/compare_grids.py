"""Per song, odd-count bars and tempo jumps of two grid sets (`blooper grid` output), to see which
songs a change of the beat-grid repair made better or worse.

    $PY compare_grids.py <raw beats dir> <grids A> <grids B> [--top 15] [--song <text>]

--song prints the bars of the songs whose folder contains the text, in both sets, side by side.
"""
import json
import sys
from pathlib import Path

from eval_grid import bar_stats


def load(grid_dir: Path, md5: str):
    g = json.loads((grid_dir / f"{md5}.grid.json").read_text())
    return None if "error" in g else g


def stats(g):
    bars = g["bars"]
    return bar_stats([b["start"] for b in bars], [b["end"] for b in bars], [b["count"] for b in bars])


def main(argv):
    raw_dir, a_dir, b_dir = map(Path, argv[:3])
    top = int(argv[argv.index("--top") + 1]) if "--top" in argv else 15
    song = argv[argv.index("--song") + 1].lower() if "--song" in argv else None
    rows = []
    for f in sorted(raw_dir.glob("*.json")):
        raw = json.loads(f.read_text(encoding="utf-8"))
        a, b = load(a_dir, f.stem), load(b_dir, f.stem)
        if a is None or b is None:
            continue
        if song and song in raw["folder"].lower():
            print(raw["folder"])
            for side, g in (("A", a), ("B", b)):
                print(f" {side}: " + " ".join(f"{x['start']:.1f}:{x['count']}" for x in g["bars"]))
        (ao, aj), (bo, bj) = stats(a), stats(b)
        rows.append((raw["folder"], len(a["bars"]), ao, bo, aj, bj))
    if song:
        return
    print("worse (odd + jumps):")
    for r in sorted(rows, key=lambda r: (r[2] + r[4]) - (r[3] + r[5]))[:top]:
        print(f"  {r[0][:55]:55} bars {r[1]:4} odd {r[2]:3} -> {r[3]:3}  jumps {r[4]:3} -> {r[5]:3}")
    print("better:")
    for r in sorted(rows, key=lambda r: (r[3] + r[5]) - (r[2] + r[4]))[:top]:
        print(f"  {r[0][:55]:55} bars {r[1]:4} odd {r[2]:3} -> {r[3]:3}  jumps {r[4]:3} -> {r[5]:3}")


if __name__ == "__main__":
    main(sys.argv[1:])
