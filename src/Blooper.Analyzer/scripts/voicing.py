"""The lowest note of the chord instruments' voicing, per chord span.

Usage: voicing.py <out.json> --spans spans.json --audio guitar.wav piano.wav other.wav

spans.json: [[start, end], ...] in seconds. The audio files (the harmony stems) are summed.
Output: [{"lowest": midi | null, "share": s, "below": b}, ...], one per span:
- lowest: the lowest note (MIDI number, E2..C7) whose span-median CQT magnitude is a local
  peak with at least MIN_SHARE of the span's strongest note;
- share: that note's magnitude relative to the strongest note;
- below: the strongest magnitude of any note below it, relative to the strongest note (how
  clear it is that nothing lower sounds);
- spectrum: every note's magnitude relative to the strongest, from C2 (MIDI 36) up.
A CQT peak's lowest partial is the note's fundamental, so the lowest peak is the lowest note.
"""

import argparse
import json
import sys

import librosa
import numpy as np

SR = 22050
HOP = 512
FMIN_MIDI = 36          # C2: the spectrum starts below the lowest voicing note, so that one is a real peak
LOWEST_MIDI = 40        # E2, the guitar's low E: a lower peak is bass bleed in the stems, not the voicing
N_BINS = 61             # up to C7
MIN_SHARE = 0.25        # -12 dB below the strongest note


def main(argv):
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("out")
    ap.add_argument("--spans", required=True)
    ap.add_argument("--audio", nargs="+", required=True)
    args = ap.parse_args(argv)

    y = None
    for path in args.audio:
        part, _ = librosa.load(path, sr=SR, mono=True)
        if y is None:
            y = part
        else:
            n = max(len(y), len(part))
            y = np.pad(y, (0, n - len(y))) + np.pad(part, (0, n - len(part)))
    with open(args.spans, encoding="utf-8") as f:
        spans = json.load(f)

    cqt = np.abs(librosa.cqt(y, sr=SR, hop_length=HOP, fmin=librosa.midi_to_hz(FMIN_MIDI),
                             n_bins=N_BINS, bins_per_octave=12))
    frames = cqt.shape[1]
    out = []
    for start, end in spans:
        a = max(0, int(start * SR / HOP))
        b = min(frames, max(a + 1, int(end * SR / HOP)))
        if b <= a:
            out.append({"lowest": None, "share": 0.0, "below": 0.0})
            continue
        # median over the span: a note must sound for most of it, not just ring into it
        spectrum = np.median(cqt[:, a:b], axis=1)
        top = spectrum.max()
        if top <= 1e-6:
            out.append({"lowest": None, "share": 0.0, "below": 0.0})
            continue
        rel = spectrum / top
        lowest = None
        for k in range(LOWEST_MIDI - FMIN_MIDI, N_BINS):
            left = rel[k - 1] if k > 0 else 0.0
            right = rel[k + 1] if k + 1 < N_BINS else 0.0
            if rel[k] >= MIN_SHARE and rel[k] >= left and rel[k] >= right:
                lowest = k
                break
        # a strong peak below E2 is the bass bleeding in: then the voicing's lowest note is unclear
        if lowest is None:
            out.append({"lowest": None, "share": 0.0, "below": 0.0})
        else:
            below = float(rel[:lowest].max()) if lowest > 0 else 0.0
            out.append({"lowest": FMIN_MIDI + lowest, "share": float(rel[lowest]), "below": below,
                        "spectrum": [round(float(v), 3) for v in rel]})

    with open(args.out, "w", encoding="utf-8") as f:
        json.dump(out, f)


if __name__ == "__main__":
    main(sys.argv[1:])
