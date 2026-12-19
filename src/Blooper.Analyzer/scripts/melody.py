"""Melody notes from the vocal stem, kept only where two pitch trackers agree.

Usage:
    python melody.py <vocals.wav> <out.json> [--tuning-cents C]

Two independent trackers run on the vocal stem:
  - CREPE (torchcrepe, "full" model): a neural pitch estimator, with periodicity
  - pYIN (librosa): probabilistic YIN, with a voicing probability
A 10 ms frame is "confident" when the vocal is audible, CREPE's periodicity and pYIN's
voicing probability are high, and both put the pitch within half a semitone of each
other (so octave errors of either tracker drop out). Notes are runs of confident
frames on the same semitone (after the song's tuning offset), at least MIN_NOTE long;
short gaps (vibrato dips, consonants) are bridged.

Writes:
  {"frame_seconds": 0.01,
   "notes": [{"start": s, "end": s, "midi": n, "confidence": c, "cents": deviation}, ...],
   "sung": [[start, end], ...] where a pitched voice is heard (either tracker), the
            yardstick for how much of the singing the notes cover,
   "voiced_seconds": time the vocal is audible, "confident_seconds": time in notes,
   "trackers": "torchcrepe full + librosa pyin"}
"""
from __future__ import annotations

import argparse
import json
import sys

import librosa
import numpy as np
import torch
import torchcrepe

SR = 16000
HOP = 160  # 10 ms
FMIN, FMAX = 65.0, 1050.0  # C2..C6: the singing range with margin
MIN_PERIODICITY = 0.6
MIN_VOICED_PROB = 0.5
MAX_DISAGREEMENT = 0.5  # semitones between the trackers
MIN_NOTE = 0.09  # seconds
MAX_GAP = 0.04  # seconds bridged inside a note
SILENCE_DB = 40  # frames this far below the loudest vocal frame are not "voiced"


def track(y):
    audio = torch.tensor(y, dtype=torch.float32)[None]
    device = "cuda" if torch.cuda.is_available() else "cpu"
    pitch, periodicity = torchcrepe.predict(
        audio, SR, HOP, FMIN, FMAX, model="full", return_periodicity=True,
        batch_size=1024, device=device, pad=True)
    crepe_hz = pitch[0].cpu().numpy()
    period = periodicity[0].cpu().numpy()
    # smooth periodicity a little (the network flickers at note boundaries)
    period = torchcrepe.filter.median(torch.tensor(period)[None], 3)[0].numpy()

    pyin_hz, _, voiced_prob = librosa.pyin(
        y, fmin=FMIN, fmax=FMAX, sr=SR, frame_length=1024, hop_length=HOP, center=True)
    n = min(len(crepe_hz), len(pyin_hz))
    return crepe_hz[:n], period[:n], np.nan_to_num(pyin_hz[:n]), voiced_prob[:n]


def notes_from(midi, confident, conf_value):
    """Runs of confident frames on one semitone -> notes."""
    t = HOP / SR
    gap = int(round(MAX_GAP / t))
    notes, i, n = [], 0, len(midi)
    while i < n:
        if not confident[i]:
            i += 1
            continue
        semitone = int(round(midi[i]))
        j, last, misses = i, i, 0
        while j + 1 < n:
            k = j + 1
            if confident[k] and int(round(midi[k])) == semitone:
                last, misses = k, 0
            elif misses < gap:
                misses += 1
            else:
                break
            j = k
        start, end = i, last + 1
        if (end - start) * t >= MIN_NOTE:
            seg = slice(start, end)
            ok = confident[seg] & (np.round(midi[seg]) == semitone)
            notes.append({
                "start": round(start * t, 3), "end": round(end * t, 3), "midi": semitone,
                "confidence": round(float(ok.mean() * conf_value[seg][ok].mean()), 3),
                "cents": round(float((np.median(midi[seg][ok]) - semitone) * 100), 1),
            })
        i = last + 1
    return notes


def runs(mask, t, min_len=0.05, max_gap=0.05):
    """[start, end] of runs of True frames, bridging short gaps."""
    out, i, n, gap = [], 0, len(mask), int(round(max_gap / t))
    while i < n:
        if not mask[i]:
            i += 1
            continue
        j = i
        while j + 1 < n and (mask[j + 1] or (j + 1 + gap < n and mask[j + 1: j + 2 + gap].any())):
            j += 1
        while j > i and not mask[j]:
            j -= 1
        if (j + 1 - i) * t >= min_len:
            out.append([round(i * t, 3), round((j + 1) * t, 3)])
        i = j + 1
    return out


def main(argv):
    ap = argparse.ArgumentParser()
    ap.add_argument("vocals")
    ap.add_argument("out")
    ap.add_argument("--tuning-cents", type=float, default=0.0,
                    help="The song's tuning offset; note numbers are relative to it.")
    args = ap.parse_args(argv)

    y, _ = librosa.load(args.vocals, sr=SR, mono=True)
    crepe_hz, period, pyin_hz, voiced_prob = track(y)
    n = len(crepe_hz)

    rms = librosa.feature.rms(y=y, frame_length=1024, hop_length=HOP, center=True)[0][:n]
    db = 20 * np.log10(rms + 1e-9)
    audible = db > db.max() - SILENCE_DB

    shift = args.tuning_cents / 100
    crepe_midi = librosa.hz_to_midi(np.maximum(crepe_hz, 1e-3)) - shift
    pyin_midi = np.where(pyin_hz > 0, librosa.hz_to_midi(np.maximum(pyin_hz, 1e-3)) - shift, np.nan)
    agree = np.abs(crepe_midi - pyin_midi) <= MAX_DISAGREEMENT
    confident = audible & (period >= MIN_PERIODICITY) & (voiced_prob >= MIN_VOICED_PROB) & np.nan_to_num(agree, nan=False)
    conf_value = np.sqrt(np.clip(period, 0, 1) * np.clip(voiced_prob, 0, 1))

    notes = notes_from(crepe_midi, confident.astype(bool), conf_value)
    t = HOP / SR
    sung = audible & ((period >= 0.5) | (voiced_prob >= 0.5))
    result = {
        "frame_seconds": t,
        "notes": notes,
        "sung": runs(sung, t),
        "voiced_seconds": round(float(audible.sum() * t), 2),
        "confident_seconds": round(sum(x["end"] - x["start"] for x in notes), 2),
        "trackers": "torchcrepe full + librosa pyin",
    }
    with open(args.out, "w", encoding="utf-8") as f:
        json.dump(result, f)
    print(f"{len(notes)} notes, {result['confident_seconds']:.0f} s of {result['voiced_seconds']:.0f} s audible vocals")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
