"""Prototype chord recognizers on the Beatles benchmark, from the exported stems.

Usage (Blooper venv Python):
    python prototype.py --out D:/Data/Songs-Analyzed --baseline baseline [--search] [--split]

Per benchmark song this computes (and caches) a beat-synchronous constant-Q spectrum in
semitone bins for the bass stem and for the "upper" stems (guitar + piano + other: the
harmony without bass or vocals), then runs a template recognizer with the given settings
and scores it like eval_beatles.py. Offsets per song come from an eval_beatles run
(--baseline tag), so all variants are scored on the same alignment.

This is a research tool: the recognizer that wins is ported to ChordDetector.cs.
"""
from __future__ import annotations

import argparse
import itertools
import json
import os
import sys
from pathlib import Path

import librosa
import mir_eval
import numpy as np

sys.path.insert(0, str(Path(__file__).parent))
import eval_beatles as ev  # noqa: E402

SR = 22050
HOP = 512
# Three CQT bins per semitone, grouped around each semitone's center: start a third below C1.
FMIN = librosa.note_to_hz("C1") * 2 ** (-1 / 36)
N_SEMITONES = 84  # C1..B7
CACHE = ev.HOME / "benchmarks" / "cache"
NAMES = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"]


# ---------------------------------------------------------------- features

def load(path):
    y, _ = librosa.load(path, sr=SR, mono=True)
    return y


def semitone_cqt(y, tuning):
    c = np.abs(librosa.cqt(y, sr=SR, hop_length=HOP, fmin=FMIN, n_bins=N_SEMITONES * 3,
                           bins_per_octave=36, tuning=tuning))
    return c.reshape(N_SEMITONES, 3, -1).max(axis=1)


def beat_sync(spec, beats):
    period = float(np.median(np.diff(beats)))
    edges = librosa.time_to_frames(np.append(beats, beats[-1] + period), sr=SR, hop_length=HOP)
    edges = np.clip(edges, 0, spec.shape[1])
    out = np.zeros((len(beats), spec.shape[0]))
    for i in range(len(beats)):
        a, b = edges[i], max(edges[i + 1], edges[i] + 1)
        if b <= spec.shape[1]:
            out[i] = spec[:, a:b].mean(axis=1)
    return out


def song_features(folder: Path, analysis: dict, md5: str):
    CACHE.mkdir(parents=True, exist_ok=True)
    cache = CACHE / f"{md5}.npz"
    beats = np.array([ev.to_seconds(b) for ch in analysis["Chapters"] for m in ch["Measures"] for b in m["Beats"]])
    if cache.exists():
        d = np.load(cache)
        if len(d["beats"]) == len(beats):
            return d["beats"], d["bass"], d["upper"]
    stems = folder / "stems"
    bass = load(stems / "bass.wav") if (stems / "bass.wav").exists() else None
    upper = None
    for name in ("guitar", "piano", "other"):
        p = stems / f"{name}.wav"
        if p.exists():
            y = load(p)
            upper = y if upper is None else upper[:len(y)] + y[:len(upper)]
    ref = upper if upper is not None else bass
    tuning = float(librosa.estimate_tuning(y=ref, sr=SR))
    n = len(ref)
    zeros = np.zeros((N_SEMITONES, n // HOP + 1))
    b = beat_sync(semitone_cqt(bass, tuning) if bass is not None else zeros, beats)
    u = beat_sync(semitone_cqt(upper, tuning) if upper is not None else zeros, beats)
    np.savez_compressed(cache, beats=beats, bass=b, upper=u)
    return beats, b, u


# ---------------------------------------------------------------- recognizer

QUALITY_SETS = {
    "majmin": {"": [0, 4, 7], "m": [0, 3, 7]},
    "sevenths": {"": [0, 4, 7], "m": [0, 3, 7], "7": [0, 4, 7, 10], "maj7": [0, 4, 7, 11], "m7": [0, 3, 7, 10]},
    "full": {"": [0, 4, 7], "m": [0, 3, 7], "7": [0, 4, 7, 10], "maj7": [0, 4, 7, 11], "m7": [0, 3, 7, 10],
             "sus4": [0, 5, 7], "dim": [0, 3, 6]},
}


_DICT = {}


def note_dictionary(decay, n=N_SEMITONES, harmonics=20):
    """Columns: the semitone spectrum of each note with its harmonics (amplitude decay**(h-1))."""
    key = (decay, n)
    if key not in _DICT:
        d = np.zeros((n, n))
        for note in range(n):
            for h in range(1, harmonics + 1):
                b = note + int(round(12 * np.log2(h)))
                if b < n:
                    d[b, note] += decay ** (h - 1)
        _DICT[key] = d
    return _DICT[key]


def nnls_notes(spec, decay):
    """Per beat: non-negative note activations that explain the spectrum (overtones removed)."""
    from scipy.optimize import nnls
    d = note_dictionary(decay)
    out = np.zeros_like(spec)
    for i, row in enumerate(spec):
        if row.max() > 0:
            out[i], _ = nnls(d, row)
    return out


def fold(spec, lo, hi, compress):
    """Semitone spectrum -> chroma over semitones [lo, hi), with log compression."""
    s = spec[:, lo:hi]
    if compress > 0:
        s = np.log1p(compress * s / (s.max() + 1e-12))
    chroma = np.zeros((spec.shape[0], 12))
    for k in range(s.shape[1]):
        chroma[:, (lo + k) % 12] += s[:, k]
    return chroma


def templates(vocab, ext_weight):
    labels, rows, sizes = [], [], []
    for q, ivs in QUALITY_SETS[vocab].items():
        for r in range(12):
            t = np.zeros(12)
            for j, iv in enumerate(ivs):
                t[(r + iv) % 12] = 1.0 if j < 3 else ext_weight
            labels.append((r, q, ivs))
            rows.append(t / np.linalg.norm(t))
            sizes.append(len(ivs))
    return labels, np.array(rows), np.array(sizes)


def viterbi(emission, penalty):
    n, s = emission.shape
    score = emission[0].copy()
    back = np.zeros((n, s), dtype=int)
    for i in range(1, n):
        best = int(score.argmax())
        change = score[best] - penalty
        stay = score >= change
        back[i] = np.where(stay, np.arange(s), best)
        score = np.where(stay, score, change) + emission[i]
    path = np.zeros(n, dtype=int)
    path[-1] = int(score.argmax())
    for i in range(n - 1, 0, -1):
        path[i - 1] = back[i, path[i]]
    return path


def diatonic(key):
    """(root, quality) of the key's triads; minor keys also get the major V."""
    if not key:
        return set()
    t = ev.pitch(key[0])
    if key[1] == "minor":
        return {((t + 0) % 12, "m"), ((t + 3) % 12, ""), ((t + 5) % 12, "m"), ((t + 7) % 12, "m"),
                ((t + 7) % 12, ""), ((t + 8) % 12, ""), ((t + 10) % 12, "")}
    return {((t + 0) % 12, ""), ((t + 2) % 12, "m"), ((t + 4) % 12, "m"), ((t + 5) % 12, ""),
            ((t + 7) % 12, ""), ((t + 9) % 12, "m")}


def recognize(beats, bass_spec, upper_spec, p, key=None):
    if p["nnls"] > 0:
        upper_spec = nnls_notes(upper_spec, p["nnls"])
    upper = fold(upper_spec, p["upper_lo"], p["upper_hi"], p["compress"])
    upper_only = upper.copy()
    if p["bass_into_chroma"]:
        # the bass's own range only up to bass_hi: above it, the bass stem is mostly overtones
        # (the 5th harmonic of a bass E is a G#, which reads as a major third)
        upper = upper + fold(bass_spec, 0, p.get("bass_hi", 48), p["compress"])
    norm = np.linalg.norm(upper, axis=1, keepdims=True)
    loud = norm[:, 0]
    upper = upper / (norm + 1e-12)
    bass = fold(bass_spec, 0, 48, p["compress"])  # C1..B4
    bass_energy = bass.sum(axis=1, keepdims=True)
    bass = bass / (bass_energy + 1e-12)

    labels, T, sizes = templates(p["vocab"], p["ext_weight"])
    emission = upper @ T.T
    emission -= p["ext_penalty"] * (sizes > 3)
    roots = np.array([r for r, _, _ in labels])
    emission += p["bass_weight"] * bass[:, roots]
    if p.get("key_weight", 0) > 0:
        dia = diatonic(key)
        emission += p["key_weight"] * np.array([(r, q) in dia for r, q, _ in labels])
    silent = loud < loud.max() * 10 ** (-40 / 20)
    emission = np.hstack([np.where(silent[:, None], -1.0, emission), np.where(silent, 1.0, -1.0)[:, None]])
    path = viterbi(emission, p["penalty"])

    period = float(np.median(np.diff(beats)))
    spans = []
    start = 0
    for i in range(1, len(path) + 1):
        if i < len(path) and path[i] == path[start]:
            continue
        end = beats[i] if i < len(path) else beats[-1] + period
        spans.append((beats[start], end, path[start], start, i))
        start = i

    out_int, out_lab = [], []
    for t0, t1, s, b0, b1 in spans:
        if s == len(labels):
            label = "N"
        else:
            r, q, ivs = labels[s]
            if p.get("third_upper", 0) > 0 and q in ("", "m"):
                # major or minor from the upper instruments alone (the bass's overtones
                # include a major third), when they clearly say so
                c = upper_only[b0:b1].mean(axis=0)
                mn, mj = c[(r + 3) % 12], c[(r + 4) % 12]
                if q == "" and mn > mj * (1 + p["third_upper"]):
                    q, ivs = "m", (0, 3, 7)
                elif q == "m" and mj > mn * (1 + p["third_upper"]):
                    q, ivs = "", (0, 4, 7)
            label = NAMES[r] + q
            if p["seventh"] > 0 and q in ("", "m") and b1 - b0 >= 2:
                # 7th on top of a settled triad: the 7th's share of the span's chroma vs the triad's
                c = upper[b0:b1].mean(axis=0)
                triad = np.mean([c[(r + iv) % 12] for iv in ivs])
                b7, m7 = c[(r + 10) % 12] / (triad + 1e-12), c[(r + 11) % 12] / (triad + 1e-12)
                if q == "" and max(b7, m7) >= p["seventh"]:
                    q = "7" if b7 >= m7 else "maj7"
                elif q == "m" and b7 >= p["seventh"]:
                    q = "m7"
                if q != labels[s][1]:
                    ivs = list(ivs) + [10 if q in ("7", "m7") else 11]
                    label = NAMES[r] + q
            if p["slash_beats"] > 0 and bass_energy[b0:b1].sum() > 0:
                # the note the bass plays on most beats of the span (beats with bass only)
                strong = bass_energy[b0:b1, 0] > 0.05 * bass_energy.max()
                if strong.sum() >= 2:
                    notes = bass[b0:b1][strong].argmax(axis=1)
                    pc = int(np.bincount(notes, minlength=12).argmax())
                    share = np.mean(notes == pc)
                    tones = {(r + iv) % 12 for iv in ivs}
                    if pc != r and pc in tones and share >= p["slash_beats"]:
                        label += "/" + NAMES[pc]
            elif p["slash"] > 0 and bass_energy[b0:b1].sum() > 0:
                dist = (bass[b0:b1] * bass_energy[b0:b1]).sum(axis=0)
                dist /= dist.sum()
                pc = int(dist.argmax())
                tones = {(r + iv) % 12 for iv in ivs}
                if pc != r and pc in tones and dist[pc] >= p["slash"] and dist[pc] > 1.5 * dist[r]:
                    label += "/" + NAMES[pc]
        out_int.append([t0, t1])
        out_lab.append(ev.to_harte(label))
    return np.array(out_int), out_lab


# ---------------------------------------------------------------- evaluation

def load_songs(out: Path, baseline: str):
    base = json.loads((ev.RESULTS / f"{baseline}.json").read_text(encoding="utf-8"))
    offsets = {s["file"]: s["offset"] for s in base["songs"] if s["included"]}
    index = ev.reference_index()
    songs = []
    for entry, (lab, _) in ev.matches(out, index):
        if entry["FileName"] not in offsets:
            continue
        folder = out / entry["OutputFolder"]
        analysis = json.loads((folder / "analysis.json").read_text(encoding="utf-8"))
        beats, b, u = song_features(folder, analysis, entry["Md5"])
        ref_int, ref_lab = mir_eval.io.load_labeled_intervals(str(lab))
        sc = analysis["Scales"][0]["Scale"] if analysis.get("Scales") else None
        songs.append(dict(key=(sc["Tonic"], sc["Mode"]) if sc else None, file=entry["FileName"], beats=beats, bass=b, upper=u, ref_int=ref_int,
                          ref_lab=ref_lab, offset=offsets[entry["FileName"]], duration=float(ref_int[-1, 1])))
    return songs


def evaluate(songs, p):
    total = sum(s["duration"] for s in songs)
    acc = {m: 0.0 for m in ev.METRICS}
    for s in songs:
        est_int, est_lab = recognize(s["beats"], s["bass"], s["upper"], p, s.get("key"))
        sc = ev.score(s["ref_int"], s["ref_lab"], est_int, est_lab, s["offset"])
        for m in ev.METRICS:
            acc[m] += sc[m] * s["duration"] / total
    return acc


DEFAULT = dict(bass_hi=48, key_weight=0.0, third_upper=0.0, vocab="majmin", ext_weight=0.7, ext_penalty=0.0, bass_weight=0.0, slash=0.0,
               compress=0.0, upper_lo=12, upper_hi=84, bass_into_chroma=True, penalty=0.15, nnls=0.0, seventh=0.0, slash_beats=0.0)


def fmt(acc):
    return "  ".join(f"{m}={acc[m]:.3f}" for m in ev.METRICS)


def main(argv):
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", required=True)
    ap.add_argument("--baseline", default="baseline")
    ap.add_argument("--search", action="store_true", help="Run the staged parameter search.")
    ap.add_argument("--split", action="store_true", help="Tune on odd songs, test on even songs.")
    ap.add_argument("--set", nargs="*", default=[], help="key=value overrides of the settings.")
    args = ap.parse_args(argv)

    songs = load_songs(Path(args.out), args.baseline)
    print(f"{len(songs)} songs")
    p = dict(DEFAULT)
    for kv in args.set:
        k, v = kv.split("=", 1)
        p[k] = type(DEFAULT[k])(v) if not isinstance(DEFAULT[k], bool) else v.lower() in ("1", "true")
    print("start   ", fmt(evaluate(songs, p)), p)
    if not args.search:
        return 0

    tune = songs[0::2] if args.split else songs
    test = songs[1::2] if args.split else None
    # Staged search: one group of settings at a time, keeping the best (by majmin, then sevenths).
    stages = [
        {"compress": [0.0, 10.0, 100.0], "upper_lo": [12, 24], "bass_into_chroma": [True, False]},
        {"bass_weight": [0.0, 0.1, 0.2, 0.3, 0.5]},
        {"penalty": [0.1, 0.15, 0.25, 0.4]},
        {"vocab": ["majmin", "sevenths", "full"], "ext_penalty": [0.0, 0.03, 0.06, 0.1], "ext_weight": [0.5, 0.7]},
        {"slash": [0.0, 0.35, 0.45, 0.55]},
    ]
    for stage in stages:
        best, best_key = None, None
        for values in itertools.product(*stage.values()):
            q = dict(p, **dict(zip(stage.keys(), values)))
            acc = evaluate(tune, q)
            key = (round(acc["majmin"], 3), acc["sevenths"] + acc["majmin_inv"])
            if best_key is None or key > best_key:
                best, best_key = (q, acc), key
        p = best[0]
        print("stage   ", fmt(best[1]), {k: p[k] for k in stage})
    print("tuned   ", fmt(evaluate(tune, p)))
    if test:
        print("held-out", fmt(evaluate(test, p)), "(default on held-out:", fmt(evaluate(test, DEFAULT)) + ")")
    print("final settings:", json.dumps(p))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
