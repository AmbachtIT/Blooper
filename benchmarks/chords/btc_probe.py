"""Research: can BTC's large-vocabulary output add 7ths and sus chords to Blooper's chords
without making them wrong?

Usage (Blooper venv Python):
    python btc_probe.py --out D:/Data/Songs-Analyzed [--write-tag TAG --threshold P]

For each benchmark Beatles song (as in eval_beatles.py), runs BTC on the mix and on the sum of
the exported non-vocal stems (cached in ~/.blooper/benchmarks/cache/btc_<md5>_<variant>.npz).
Then, for each of Blooper's chord spans, averages BTC's probabilities over the span and
proposes an extension (7, maj7, m7, sus2, sus4) when BTC's most likely chord in the span has
the same root and a compatible quality and its probability is at least the threshold.
Prints, per threshold and variant, how much time gets an extension and how much of that is
right against the reference (precision), per extension type.

With --write-tag, writes analysis-<tag>.json next to each song's analysis.json with the
extensions applied (for eval_beatles.py --chords-file).
"""
from __future__ import annotations

import argparse
import json
import subprocess
import sys
from pathlib import Path

import mir_eval
import numpy as np

sys.path.insert(0, str(Path(__file__).parent))
import eval_beatles as ev  # noqa: E402

SCRIPT = Path(__file__).parents[2] / "src" / "Blooper.Analyzer" / "scripts" / "btc_chords.py"
CACHE = ev.HOME / "benchmarks" / "cache"
LIBRARY = Path("D:/Data/Songs")
# extension -> (BTC quality, Blooper suffix, base triad it extends: "maj"/"min"/None for sus)
EXTENSIONS = {
    "7": ("7", "7", "maj"), "maj7": ("maj7", "maj7", "maj"), "m7": ("min7", "m7", "min"),
    "sus4": ("sus4", "sus4", None), "sus2": ("sus2", "sus2", None),
}
ROOTS = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"]


def btc(entry, folder: Path, variant: str):
    path = CACHE / f"btc_{entry['Md5']}_{variant}.npz"
    if not path.exists():
        if variant == "mix":
            audio = [str(LIBRARY / entry["FileName"])]
        else:
            audio = [str(p) for p in sorted((folder / "stems").glob("*.wav"))
                     if p.stem != "vocals" and not p.stem.startswith("drums_")]
        if not audio:
            return None
        subprocess.run([sys.executable, str(SCRIPT), str(path), "--audio", *audio], check=True)
    d = np.load(path)
    return d["probs"], float(d["frame_seconds"]), [str(x) for x in d["labels"]]


def parse(label: str):
    """Blooper "C#m" -> (1, "min"), "N" -> None."""
    if label in ("N", "-", ""):
        return None
    root = label[:2] if len(label) > 1 and label[1] in "#b" else label[:1]
    return ev.pitch(root), ("min" if label[len(root):] == "m" else "maj")


def proposals(analysis, probs, frame, labels):
    """[(start, end, root, triad, best_label, best_prob, ext or None)] per chord span."""
    times = (np.arange(len(probs)) + 0.5) * frame
    out = []
    for chapter in analysis["Chapters"]:
        for span in chapter["Chords"]:
            p = parse(span["Label"])
            s, e = ev.to_seconds(span["Start"]), ev.to_seconds(span["End"])
            if p is None or e <= s:
                continue
            sel = (times >= s) & (times < e)
            if not sel.any():
                continue
            mean = probs[sel].mean(axis=0)
            best = int(mean.argmax())
            lab = labels[best]
            ext = None
            if ":" in lab:
                r, q = lab.split(":")
                if ROOTS.index(r) == p[0]:
                    for name, (bq, _, base) in EXTENSIONS.items():
                        if q == bq and (base is None or base == p[1]):
                            ext = name
            out.append((s, e, p[0], p[1], lab, float(mean[best]), ext))
    return out


def reference_at(ref_int, ref_lab, t):
    i = np.searchsorted(ref_int[:, 0], t, side="right") - 1
    return ref_lab[i] if 0 <= i < len(ref_lab) and ref_int[i, 0] <= t < ref_int[i, 1] else "N"


def right(ext: str, root: int, ref: str) -> bool:
    """Is the extension right? Root must match; 7/maj7/m7 must match the reference's seventh
    chord type (mir_eval 'sevenths'); sus must be that sus chord."""
    if ref in ("N", "X"):
        return False
    rroot, bitmap, _ = mir_eval.chord.encode(ref)
    if rroot != root:
        return False
    q = ref.split(":")[1].split("/")[0] if ":" in ref else "maj"
    want = {"7": ("7", "9", "11", "13"), "maj7": ("maj7", "maj9"), "m7": ("min7", "min9", "min11"),
            "sus4": ("sus4", "sus4(b7)"), "sus2": ("sus2",)}[ext]
    return q.split("(")[0] in want or q in want


def main(argv):
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--out", required=True)
    ap.add_argument("--write-tag", default=None)
    ap.add_argument("--variant", default="stems")
    ap.add_argument("--threshold", type=float, default=0.8)
    args = ap.parse_args(argv)
    out = Path(args.out)
    index = ev.reference_index()
    results = {v: [] for v in ("mix", "stems")}
    base_time = 0.0
    for entry, (lab, _) in ev.matches(out, index):
        folder = out / entry["OutputFolder"]
        analysis = json.loads((folder / "analysis.json").read_text(encoding="utf-8"))
        ref_int, ref_lab = mir_eval.io.load_labeled_intervals(str(lab))
        est_int, est_lab = ev.estimate(analysis)
        if len(est_int) == 0 or abs(entry["LengthSeconds"] - ref_int[-1, 1]) > ev.MAX_LENGTH_DIFF:
            continue
        offsets = np.arange(-ev.MAX_OFFSET, ev.MAX_OFFSET + 1e-4, 0.05)
        offset = max(offsets, key=lambda d: ev.score(ref_int, ref_lab, est_int, est_lab, d)["majmin"])
        if abs(offset) >= ev.MAX_OFFSET - 0.01:
            continue
        # how much reference time is a 7th / sus chord (what we could gain)
        base_time += float((ref_int[:, 1] - ref_int[:, 0]).sum())
        for variant in results:
            r = btc(entry, folder, variant)
            if r is None:
                continue
            props = proposals(analysis, *r)
            for s, e, root, triad, blab, bp, ext in props:
                # duration-weighted correctness, sampled every 0.1 s
                ts = np.arange(s, e, 0.1) + offset
                refs = [reference_at(ref_int, ref_lab, t) for t in ts]
                results[variant].append({
                    "song": entry["FileName"], "dur": e - s, "ext": ext, "p": bp, "blab": blab,
                    "right": {x: float(np.mean([right(x, root, rr) for rr in refs])) for x in EXTENSIONS},
                    "ref7": float(np.mean([any(right(x, root, rr) for x in EXTENSIONS) for rr in refs])),
                })
            if args.write_tag and variant == args.variant:
                changed = 0
                for chapter in analysis["Chapters"]:
                    for span in chapter["Chords"]:
                        p = parse(span["Label"])
                        s, e = ev.to_seconds(span["Start"]), ev.to_seconds(span["End"])
                        hit = next((x for x in props if abs(x[0] - s) < 1e-6 and abs(x[1] - e) < 1e-6), None)
                        if p and hit and hit[6] and hit[5] >= args.threshold:
                            root = span["Label"][:2] if len(span["Label"]) > 1 and span["Label"][1] in "#b" else span["Label"][:1]
                            span["Label"] = root + EXTENSIONS[hit[6]][1]
                            changed += 1
                (folder / f"analysis-{args.write_tag}.json").write_text(json.dumps(analysis), encoding="utf-8")

    print(f"reference time {base_time / 60:.0f} min")
    for variant, rows in results.items():
        if not rows:
            continue
        total = sum(r["dur"] for r in rows)
        could = sum(r["dur"] * r["ref7"] for r in rows)
        print(f"\n== {variant}: {len(rows)} spans, {total / 60:.0f} min; reference has a 7th/sus with our root in {could / total:.0%} of it")
        print(f"{'thresh':>6} {'ext time':>9} {'precision':>9} {'recall':>7}   per type (time, precision)")
        for t in (0.3, 0.4, 0.5, 0.6, 0.7, 0.8, 0.9):
            sel = [r for r in rows if r["ext"] and r["p"] >= t]
            et = sum(r["dur"] for r in sel)
            ok = sum(r["dur"] * r["right"][r["ext"]] for r in sel)
            types = []
            for x in EXTENSIONS:
                xs = [r for r in sel if r["ext"] == x]
                if xs:
                    d = sum(r["dur"] for r in xs)
                    types.append(f"{x} {d:.0f}s {sum(r['dur'] * r['right'][x] for r in xs) / d:.0%}")
            print(f"{t:6.1f} {et / total:9.1%} {ok / et if et else 0:9.0%} {ok / could if could else 0:7.0%}   " + ", ".join(types))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
