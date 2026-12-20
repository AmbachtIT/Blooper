"""Runs every method on every clip of the test set and scores each output.

    python run.py <set folder> [--methods a,b] [--workers 6] [--out results.jsonl]

One line per (clip, method, output): the true SI-SDR improvement against each part, and the
reference-free features. analyze.py reads it.
"""
import argparse, json, os, sys, time
from concurrent.futures import ProcessPoolExecutor
from pathlib import Path

import numpy as np
import soundfile as sf

sys.path.insert(0, str(Path(__file__).resolve().parent))
import methods as M
import metrics as X

NAMES = {"C": 0, "D": 2, "E": 4, "F": 5, "G": 7, "A": 9, "B": 11}


def scale_pcs(key):
    t = key["Tonic"]
    tonic = (NAMES[t[0]] + (1 if "#" in t else -1 if len(t) > 1 and t[1] == "b" else 0)) % 12
    steps = [0, 2, 4, 5, 7, 9, 11] if key["Mode"] == "major" else [0, 2, 3, 5, 7, 8, 10]
    return [(tonic + s) % 12 for s in steps]


def run_clip(args):
    folder, entry, names, transcribe = args
    mix, sr = sf.read(Path(folder) / "mix.wav", dtype="float32", always_2d=True)
    mix = mix.T
    refs = {p: sf.read(Path(folder) / f"{p}.wav", dtype="float32", always_2d=True)[0].T for p in entry["parts"]}
    chords = [(s, e, pcs) for s, e, pcs in entry["chords"]]
    ctx = {"chords": chords, "scale_pcs": scale_pcs(entry["key"]), "tuning": 0.0, "refs": refs}
    base = {p: X.si_sdr(mix, r) for p, r in refs.items()}
    spec = json.load(open(Path(folder) / "parts.json", encoding="utf-8"))
    truth = {}
    for part in spec["parts"]:  # a wide part's right copy has the same notes
        truth.setdefault(part["name"].split("~")[0], [(n["t"], n["t"] + n["dur"], n["key"]) for n in part["notes"]])
    scratch = str(Path(folder) / f"_transcribe_{os.getpid()}.wav")
    rows = []
    candidates = {"mix": {"mix": mix}}
    timing = {}
    for name in names:
        t = time.time()
        candidates[name] = M.METHODS[name](mix, sr, ctx)
        timing[name] = time.time() - t
    for method, outs in candidates.items():
        for out_name, out in outs.items():
            row = {"clip": entry["clip"], "song": entry["song"], "method": method, "output": out_name,
                   "seconds": round(timing.get(method, 0.0), 2),
                   "sdri": {p: round(float(X.si_sdr(out, r) - base[p]), 2) for p, r in refs.items()},
                   "features": {k: round(float(v), 5) for k, v in X.features(out, mix, sr, chords).items()}}
            if transcribe:
                notes = X.transcribe(out, sr, scratch)
                # a pad fades in: its onsets get 150 ms, the struck and sung parts 50 ms
                row["notef1"] = {p: round(X.note_f1(notes, truth[p], 0.15 if p == "pad" else 0.05), 3) for p in refs}
            rows.append(row)
    if transcribe and os.path.exists(scratch):
        os.remove(scratch)
    return rows


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("set")
    ap.add_argument("--methods", default=",".join(M.METHODS))
    ap.add_argument("--workers", type=int, default=6)
    ap.add_argument("--out", default=None)
    ap.add_argument("--clips", default=None, help="comma-separated clip names")
    ap.add_argument("--no-notes", action="store_true", help="skip transcribing every track (basic-pitch)")
    a = ap.parse_args()
    root = Path(a.set)
    index = json.load(open(root / "index.json", encoding="utf-8"))
    if a.clips:
        index = [e for e in index if e["clip"] in a.clips.split(",")]
    names = a.methods.split(",")
    out = Path(a.out or root / "results.jsonl")
    jobs = [(str(root / e["clip"]), e, names, not a.no_notes) for e in index]
    with ProcessPoolExecutor(a.workers) as pool, open(out, "w", encoding="utf-8") as f:
        for rows in pool.map(run_clip, jobs):
            for r in rows:
                f.write(json.dumps(r) + "\n")
            print(rows[0]["clip"], rows[0]["song"], flush=True)
    print(f"wrote {out}")


if __name__ == "__main__":
    main()
