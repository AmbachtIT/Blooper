"""Score Blooper's chords and keys against the Isophonics Beatles reference annotations.

Usage (with the Blooper venv's Python, which has mir_eval):
    python eval_beatles.py --out D:/Data/Songs-Analyzed [--tag baseline] [--chords-file analysis.json]

Finds the analyzed songs in the library output whose title matches one of the 180
annotated Beatles album tracks, converts Blooper's chord labels to Harte syntax, and
scores them with mir_eval (duration-weighted chord symbol recall):
    root        root note right
    majmin      right as a major/minor triad (other chords in the reference are skipped)
    majmin_inv  majmin plus the bass note (inversions / slash chords)
    thirds      root and third right (all reference chords)
    sevenths    major/minor/seventh chords right
    mirex       at least three notes in common
and keys with the MIREX weighted score (1 right, 0.5 fifth, 0.3 relative, 0.2 parallel).

Each song is shifted by the time offset (within +-3 s) that maximizes majmin, because the
library's copies (often remasters or compilations) may start a little earlier or later
than the CDs that were annotated. Songs whose length differs from the annotation by more
than 5 s (fade-outs differ a little between masters), or whose best offset is at the edge
of the search, are reported but left out of the totals: probably another mix or edit.

Annotations: the Isophonics reference annotations (C. Harte, M. Mauch et al., Queen Mary
University of London), downloaded to %USERPROFILE%/.blooper/benchmarks/isophonics; they are
not stored in this repository.

With --dataset billboard the reference is the McGill Billboard annotations instead (J. A.
Burgoyne et al., ISMIR 2011; 740 chart songs 1958-1991), downloaded to
%USERPROFILE%/.blooper/benchmarks/billboard (index.csv and salami_chords.txt per song; see
README.md). Songs are matched on title and artist. Artists that are in the Isophonics data
(the Beatles, Queen, Carole King, Zweieck) are skipped: models such as BTC were trained on
those, and the point of this set is songs they have not seen. There is no key annotation
with a mode, so no key score.

Results are written to %USERPROFILE%/.blooper/benchmarks/results/<tag>.json; pass
--compare <tag> to print the difference with an earlier run.
"""
from __future__ import annotations

import argparse
import csv
import glob
import json
import os
import re
import sys
from pathlib import Path

import mir_eval
import numpy as np

HOME = Path(os.environ.get("BLOOPER_HOME", Path.home() / ".blooper"))
ANNOTATIONS = HOME / "benchmarks" / "isophonics"
BILLBOARD = HOME / "benchmarks" / "billboard"
ISOPHONICS_ARTISTS = ("beatles", "queen", "carole king", "zweieck")
RESULTS = HOME / "benchmarks" / "results"
METRICS = ["root", "majmin", "majmin_inv", "thirds", "sevenths", "mirex"]
MAX_LENGTH_DIFF = 5.0
MAX_OFFSET = 3.0
NOTES = {"C": 0, "D": 2, "E": 4, "F": 5, "G": 7, "A": 9, "B": 11}
# Blooper chord suffix -> Harte quality
QUALITIES = {
    "": "maj", "m": "min", "7": "7", "maj7": "maj7", "m7": "min7", "6": "maj6", "m6": "min6",
    "dim": "dim", "dim7": "dim7", "m7b5": "hdim7", "aug": "aug", "sus4": "sus4", "sus2": "sus2",
    "9": "9", "5": "5",
}
INTERVALS = ["1", "b2", "2", "b3", "3", "4", "b5", "5", "b6", "6", "b7", "7"]


def norm(title: str) -> str:
    return re.sub(r"[^a-z0-9]", "", title.lower())


def pitch(name: str) -> int:
    p = NOTES[name[0]]
    for c in name[1:]:
        p += 1 if c == "#" else -1 if c == "b" else 0
    return p % 12


# Blooper chord suffix -> chord tones above the root, lowest first (an inversion mark n puts the n-th in the bass)
TONES = {"": [4, 7], "m": [3, 7], "7": [4, 7, 10], "maj7": [4, 7, 11], "m7": [3, 7, 10],
         "sus4": [5, 7], "sus2": [2, 7], "dim": [3, 6], "aug": [4, 8], "5": [7]}
INVERSION_MARKS = "\u00b9\u00b2\u00b3"


def to_harte(label: str) -> str:
    """"Am" -> "A:min", "D/F#" -> "D:maj/3", "C\u00b9" (voiced with the 3rd lowest, no bass note) -> "C:maj/3", "N" -> "N"."""
    if label in ("N", "-", ""):
        return "N"
    m = re.fullmatch(r"([A-G][#b]?)([^/\u00b9\u00b2\u00b3]*)([\u00b9\u00b2\u00b3])?(?:/([A-G][#b]?))?", label)
    if not m or m.group(2) not in QUALITIES:
        raise ValueError(f"unknown chord label {label!r}")
    root, quality, mark, bass = m.groups()
    harte = f"{root}:{QUALITIES[quality]}"
    interval = 0
    if bass:  # the bass player's note is the lowest that sounds
        interval = (pitch(bass) - pitch(root)) % 12
    elif mark and quality in TONES and INVERSION_MARKS.index(mark) < len(TONES[quality]):
        interval = TONES[quality][INVERSION_MARKS.index(mark)]
    if interval:
        harte += "/" + INTERVALS[interval]
    return harte


def to_seconds(t: str) -> float:
    h, m, s = t.split(":")
    return int(h) * 3600 + int(m) * 60 + float(s)


def reference_index() -> dict[str, tuple[Path, Path | None]]:
    index = {}
    for lab in glob.glob(str(ANNOTATIONS / "chordlab" / "The Beatles" / "*" / "*.lab")):
        lab = Path(lab)
        title = re.sub(r"^(CD\d_-_)?\d+_-_", "", lab.stem).replace("_", " ")
        key = ANNOTATIONS / "keylab" / lab.relative_to(ANNOTATIONS / "chordlab")
        index[norm(title)] = (lab, key if key.exists() else None)
    return index


def matches(out: Path, index):
    catalog = json.loads((out / "catalog.json").read_text(encoding="utf-8"))
    for entry in catalog:
        if entry["Status"] != "ok" or "beatles" not in entry["Artist"].lower():
            continue
        ref = index.get(norm(entry["Title"]))
        if ref:
            yield entry, ref


def norm_artist(artist: str) -> str:
    return norm(re.sub(r"^the\s+", "", artist.lower().replace("&", "and")))


def billboard_index() -> dict[str, list[tuple[str, Path]]]:
    """norm(title) -> [(artist, salami_chords.txt)]."""
    index = {}
    with open(BILLBOARD / "index.csv", encoding="utf-8") as f:
        for row in csv.DictReader(f):
            path = BILLBOARD / "x" / "McGill-Billboard" / f"{int(row['id']):04d}" / "salami_chords.txt"
            if row["title"] and path.exists():
                index.setdefault(norm(row["title"].replace("&", "and")), []).append((row["artist"], path))
    return index


def billboard_matches(out: Path, index):
    catalog = json.loads((out / "catalog.json").read_text(encoding="utf-8"))
    for entry in catalog:
        artist = norm_artist(entry["Artist"])
        if entry["Status"] != "ok" or not artist or any(a in entry["Artist"].lower() for a in ISOPHONICS_ARTISTS):
            continue
        for ref_artist, path in index.get(norm(entry["Title"].replace("&", "and")), []):
            ref = norm_artist(ref_artist)
            if ref and (ref in artist or artist in ref):
                yield entry, (path, None)
                break


def load_salami(path: Path):
    """Intervals and Harte labels from a salami_chords.txt: each timed line's bars share its
    duration equally, and the chords in a bar share the bar ("." repeats the last chord);
    lines without bars (silence, end, talking) are N."""
    lines = []
    for line in path.read_text(encoding="utf-8").splitlines():
        if line.startswith("#") or "\t" not in line:
            continue
        t, content = line.split("\t", 1)
        lines.append((float(t), content))
    intervals, labels = [], []
    for (t0, content), (t1, _) in zip(lines, lines[1:]):
        if t1 <= t0:
            continue
        if "|" not in content:
            intervals.append([t0, t1]); labels.append("N")
            continue
        body = content[content.index("|"):content.rindex("|") + 1]
        repeat = re.match(r"\s*x(\d+)", content[content.rindex("|") + 1:])
        bars = [b.split() for b in body.strip("|").split("|")] * (int(repeat.group(1)) if repeat else 1)
        bar_len = (t1 - t0) / len(bars)
        last = "N"
        for i, bar in enumerate(bars):
            chords = []
            for token in bar:
                if token.startswith("("):
                    continue  # metre change, e.g. (3/4)
                last = last if token == "." else ("N" if token.startswith("&") or token == "*" else token)
                chords.append(last)
            chords = chords or [last]
            for j, chord in enumerate(chords):
                start = t0 + (i + j / len(chords)) * bar_len
                intervals.append([start, start + bar_len / len(chords)]); labels.append(chord)
    for prev, cur in zip(intervals, intervals[1:]):
        cur[0] = prev[1]  # contiguous: no overlaps from rounding
    return np.array(intervals), labels


def estimate(analysis: dict):
    intervals, labels = [], []
    for chapter in analysis["Chapters"]:
        for span in chapter["Chords"]:
            start, end = to_seconds(span["Start"]), to_seconds(span["End"])
            if end > start:
                intervals.append([start, end])
                labels.append(to_harte(span["Label"]))
    return np.array(intervals), labels


def score(ref_int, ref_lab, est_int, est_lab, offset):
    shifted = est_int + offset
    # mir_eval wants estimates covering the reference span: pad with N
    t0, t1 = ref_int[0, 0], ref_int[-1, 1]
    shifted = np.clip(shifted, t0, t1)
    keep = shifted[:, 1] > shifted[:, 0]
    shifted, labels = shifted[keep], [l for l, k in zip(est_lab, keep) if k]
    if len(shifted) == 0:
        return {m: 0.0 for m in METRICS}
    est_int2, est_lab2 = mir_eval.util.adjust_intervals(shifted, labels, t0, t1, "N", "N")
    return mir_eval.chord.evaluate(ref_int, ref_lab, est_int2, est_lab2)


def global_key(keylab: Path | None):
    if keylab is None:
        return None
    best, best_len = None, -1.0
    for line in keylab.read_text(encoding="utf-8").splitlines():
        parts = line.split()
        if len(parts) >= 4 and parts[2] == "Key":
            length = float(parts[1]) - float(parts[0])
            if length > best_len:
                best, best_len = parts[3], length
    if best is None:
        return None
    tonic, _, mode = best.partition(":")
    mode = "minor" if mode.lower().startswith("min") else "major"
    return f"{tonic} {mode}"


def main(argv):
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--out", required=True, help="Library output folder (with catalog.json).")
    ap.add_argument("--tag", default=None, help="Save results as results/<tag>.json.")
    ap.add_argument("--chords-file", default="analysis.json",
                    help="File in each song folder to read chords from (default analysis.json).")
    ap.add_argument("--dataset", choices=["beatles", "billboard"], default="beatles",
                    help="Reference annotations: Isophonics Beatles (default) or McGill Billboard.")
    ap.add_argument("--compare", default=None, help="Tag of an earlier run to compare with.")
    args = ap.parse_args(argv)

    out = Path(args.out)
    billboard = args.dataset == "billboard"
    found = billboard_matches(out, billboard_index()) if billboard else matches(out, reference_index())
    rows = []
    for entry, (lab, keylab) in found:
        folder = out / entry["OutputFolder"]
        chords_path = folder / args.chords_file
        if not chords_path.exists():
            continue
        analysis = json.loads(chords_path.read_text(encoding="utf-8"))
        ref_int, ref_lab = load_salami(lab) if billboard else mir_eval.io.load_labeled_intervals(str(lab))
        est_int, est_lab = estimate(analysis)
        if len(est_int) == 0:
            continue
        offsets = np.arange(-MAX_OFFSET, MAX_OFFSET + 1e-4, 0.05)
        best = max(offsets, key=lambda d: score(ref_int, ref_lab, est_int, est_lab, d)["majmin"])
        scores = score(ref_int, ref_lab, est_int, est_lab, best)

        ref_key = global_key(keylab)
        est = analysis["Scales"][0]["Scale"] if analysis.get("Scales") else None
        est_key = f"{est['Tonic']} {est['Mode']}" if est else None
        key_score = (mir_eval.key.weighted_score(ref_key, est_key)
                     if ref_key and est_key and est["Mode"] in ("major", "minor") else None)

        length = entry["LengthSeconds"]
        ref_length = float(ref_int[-1, 1])
        rows.append({
            "file": entry["FileName"], "reference": str(lab.relative_to(BILLBOARD if billboard else ANNOTATIONS)),
            "offset": round(float(best), 2), "length": length, "ref_length": ref_length,
            "included": bool(abs(length - ref_length) <= MAX_LENGTH_DIFF and abs(best) < MAX_OFFSET - 0.01),
            "duration": ref_length, "scores": scores,
            "key": est_key, "ref_key": ref_key, "key_score": key_score,
        })

    if not rows:
        print("No analyzed songs match the annotations.")
        return 1

    included = [r for r in rows if r["included"]]
    total = sum(r["duration"] for r in included)
    overall = {m: sum(r["scores"][m] * r["duration"] for r in included) / total for m in METRICS}
    keys = [r["key_score"] for r in included if r["key_score"] is not None]
    overall["key"] = float(np.mean(keys)) if keys else None

    print(f"{'song':52} {'off':>5} " + " ".join(f"{m[:10]:>10}" for m in METRICS) + "  key")
    for r in sorted(rows, key=lambda r: r["file"]):
        name = os.path.basename(r["file"])[:50] + ("" if r["included"] else " *")
        print(f"{name:52} {r['offset']:5.2f} " + " ".join(f"{r['scores'][m]:10.3f}" for m in METRICS)
              + f"  {r['key'] or '-'} / {r['ref_key'] or '-'}")
    excluded = [r for r in rows if not r["included"]]
    if excluded:
        print(f"* left out of the totals (length differs from the annotation by > {MAX_LENGTH_DIFF:.0f} s, "
              f"or no alignment within {MAX_OFFSET:.0f} s): "
              + ", ".join(f"{os.path.basename(r['file'])} ({r['length']:.0f} vs {r['ref_length']:.0f} s)" for r in excluded))
    print(f"\nOVERALL ({len(included)} songs, {total / 60:.0f} min, duration-weighted)")
    print("  " + "  ".join(f"{m}={overall[m]:.3f}" for m in METRICS)
          + (f"  key={overall['key']:.3f}" if overall["key"] is not None else ""))

    if args.compare:
        before = json.loads((RESULTS / f"{args.compare}.json").read_text(encoding="utf-8"))["overall"]
        print(f"  vs {args.compare}: " + "  ".join(
            f"{m}={overall[m] - before[m]:+.3f}" for m in METRICS + ["key"]
            if overall.get(m) is not None and before.get(m) is not None))

    if args.tag:
        RESULTS.mkdir(parents=True, exist_ok=True)
        (RESULTS / f"{args.tag}.json").write_text(
            json.dumps({"overall": overall, "songs": rows}, indent=2), encoding="utf-8")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
