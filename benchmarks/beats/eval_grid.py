"""Scores beat grids (`blooper grid` output) on two things:

1. Against the Isophonics Beatles beat annotations (beats with their position in the bar):
   beat F-measure, downbeat F-measure (mir_eval, 70 ms window), and how many bars of an odd
   length (meter changes) and how many tempo jumps the grid shows compared with the reference.
2. On the whole library (no ground truth): the share of bars with the song's usual beat count and
   the share of bars whose tempo is more than 10% off the bars around them.

The raw beat_this output (one <md5>.json per song: beats, downbeats, file, duration) is cached by
cache_beats.py; `blooper grid <cache> --out <grids>` builds the grids.

    PY="$USERPROFILE/.blooper/pyenv/Scripts/python.exe"
    $PY cache_beats.py D:/Data/Songs-Analyzed/catalog.json D:/Data/Songs ~/.blooper/cache/beats-raw
    blooper grid ~/.blooper/cache/beats-raw --out <grids>
    $PY eval_grid.py ~/.blooper/cache/beats-raw <grids> [--list]
"""
import json
import re
import statistics
import sys
import unicodedata
from pathlib import Path

import mir_eval
import numpy as np

ISO = Path.home() / ".blooper" / "benchmarks" / "isophonics" / "beat" / "The Beatles"
TEMPO_JUMP = 0.10
# offsets of the library's copies against the annotated CDs, as the chord benchmark found them
# (benchmarks/chords/eval_beatles.py --tag ...)
RESULTS = Path.home() / ".blooper" / "benchmarks" / "results"
CHORD_RESULTS = "voicing3-beatles.json"


def norm(title: str) -> str:
    title = unicodedata.normalize("NFKD", title).encode("ascii", "ignore").decode().lower()
    title = re.sub(r"\(.*?\)|\[.*?\]", " ", title)
    title = re.sub(r"\b(remaster(ed)?|mono|stereo|version|\d{4})\b", " ", title)
    return re.sub(r"[^a-z0-9]", "", title)


def reference_index():
    index = {}
    for f in ISO.glob("*/*.txt"):
        title = re.sub(r"^(CD\d_-_)?\d+_-_", "", f.stem).replace("_", " ")
        index[norm(title)] = f
    return index


def load_reference(path: Path):
    rows = [line.split() for line in path.read_text().splitlines() if line.strip()]
    times = np.array([float(r[0]) for r in rows])
    pos = [r[1] if len(r) > 1 else "" for r in rows]
    downs = np.array([t for t, p in zip(times, pos) if p == "1"])
    return times, downs


def bar_stats(starts, ends, counts):
    """(odd-count bars, tempo jumps) of a list of bars."""
    if len(counts) < 4:
        return 0, 0
    mode = statistics.mode(counts)
    odd = sum(1 for c in counts if c != mode)
    spb = [(e - s) / c for s, e, c in zip(starts, ends, counts)]
    jumps = 0
    for i, v in enumerate(spb):
        local = statistics.median(spb[max(0, i - 4):i + 5])
        if abs(v / local - 1) > TEMPO_JUMP:
            jumps += 1
    return odd, jumps


def reference_bars(downs, beats):
    starts, ends, counts = [], [], []
    for a, b in zip(downs, downs[1:]):
        starts.append(a)
        ends.append(b)
        counts.append(int(((beats >= a - 1e-3) & (beats < b - 1e-3)).sum()))
    return starts, ends, counts


def main(argv):
    raw_dir, grid_dir = Path(argv[0]), Path(argv[1])
    show = "--list" in argv
    index = reference_index()
    chord_results = json.loads((RESULTS / CHORD_RESULTS).read_text(encoding="utf-8"))["songs"]
    chord_offsets = {s["file"].replace("\\", "/"): s["offset"] for s in chord_results if s.get("included")}
    lib = {"bars": 0, "odd": 0, "jumps": 0, "songs": 0, "songs_odd": 0, "songs_jumps": 0}
    bea = {"n": 0, "beat_f": 0.0, "down_f": 0.0, "est_odd": 0, "ref_odd": 0, "est_jumps": 0, "ref_jumps": 0}
    rows = []
    for grid_file in sorted(grid_dir.glob("*.grid.json")):
        md5 = grid_file.name[:-len(".grid.json")]
        grid = json.loads(grid_file.read_text())
        raw = json.loads((raw_dir / f"{md5}.json").read_text(encoding="utf-8"))
        if "error" in grid:
            continue
        bars = grid["bars"]
        starts = [b["start"] for b in bars]
        ends = [b["end"] for b in bars]
        counts = [b["count"] for b in bars]
        odd, jumps = bar_stats(starts, ends, counts)
        lib["songs"] += 1
        lib["bars"] += len(bars)
        lib["odd"] += odd
        lib["jumps"] += jumps
        lib["songs_odd"] += odd > 0
        lib["songs_jumps"] += jumps > 0

        folder = raw.get("folder", "")
        artist, _, title = folder.replace("/", "\\").partition("\\")
        ref = index.get(norm(title)) if "beatles" in artist.lower() else None
        if ref is None:
            continue
        ref_beats, ref_downs = load_reference(ref)
        # The library's copy may start a little earlier or later than the annotated CD. The chord
        # benchmark found each song's offset from its chords (independent of the beats; a shift by a
        # whole beat would fit the beats as well); it is refined here within +-0.15 s on beat_this's
        # own beats, the same for every grid variant. Songs it left out (another mix or edit) are left out.
        chord = chord_offsets.get(raw.get("file", "").replace("\\", "/"))
        if chord is None:
            continue
        raw_beats = mir_eval.beat.trim_beats(np.array(raw["beats"]))
        trimmed_ref = mir_eval.beat.trim_beats(ref_beats)
        offsets = np.arange(chord - 0.15, chord + 0.15 + 1e-4, 0.01)
        offset = max(offsets, key=lambda d: mir_eval.beat.f_measure(trimmed_ref, raw_beats + d))
        # some copies run at a slightly different speed (another transfer or mix): fit
        # ref = scale * t + shift on the raw beats that land within 100 ms of a reference beat
        scale, shift = 1.0, offset
        for _ in range(4):
            mapped = scale * raw_beats + shift
            nearest = np.array([trimmed_ref[np.argmin(np.abs(trimmed_ref - m))] for m in mapped])
            ok = np.abs(nearest - mapped) < 0.1
            if ok.sum() < 8:
                break
            scale, shift = np.polyfit(raw_beats[ok], nearest[ok], 1)
        est_beats = scale * np.array(grid["beats"]) + shift
        est_downs = scale * np.array(starts) + shift
        bf = mir_eval.beat.f_measure(mir_eval.beat.trim_beats(ref_beats), mir_eval.beat.trim_beats(est_beats))
        df = mir_eval.beat.f_measure(mir_eval.beat.trim_beats(ref_downs), mir_eval.beat.trim_beats(est_downs))
        r_odd, r_jumps = bar_stats(*reference_bars(ref_downs, ref_beats))
        bea["n"] += 1
        bea["beat_f"] += bf
        bea["down_f"] += df
        bea["est_odd"] += odd
        bea["ref_odd"] += r_odd
        bea["est_jumps"] += jumps
        bea["ref_jumps"] += r_jumps
        rows.append((title, bf, df, odd, r_odd, jumps, r_jumps))

    print(f"library: {lib['songs']} songs, {lib['bars']} bars")
    print(f"  bars with an odd beat count: {lib['odd']} ({lib['odd'] / max(1, lib['bars']):.2%}), in {lib['songs_odd']} songs")
    print(f"  bars >{TEMPO_JUMP:.0%} off the local tempo: {lib['jumps']} ({lib['jumps'] / max(1, lib['bars']):.2%}), in {lib['songs_jumps']} songs")
    n = max(1, bea["n"])
    print(f"Beatles vs Isophonics: {bea['n']} songs")
    print(f"  beat F {bea['beat_f'] / n:.3f}, downbeat F {bea['down_f'] / n:.3f}")
    print(f"  odd-count bars: grid {bea['est_odd']}, reference {bea['ref_odd']}")
    print(f"  tempo jumps:    grid {bea['est_jumps']}, reference {bea['ref_jumps']}")
    if show:
        for t, bf, df, o, ro, j, rj in sorted(rows, key=lambda r: r[2]):
            print(f"  {t[:40]:40} beatF {bf:.2f} downF {df:.2f} odd {o:3}/{ro:3} jumps {j:3}/{rj:3}")


if __name__ == "__main__":
    main(sys.argv[1:])
