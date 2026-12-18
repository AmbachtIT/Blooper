"""Beat-synchronous features for segmentation, key and chord detection.

For every beat interval [beat_i, beat_i+1) (the last one runs one median beat
period) this computes:
  - chroma: 12-bin constant-Q chroma of the harmonic stems, tuning-corrected
  - mfcc:   13 MFCCs of the full mix (timbre)
  - stem_rms_db: per-stem loudness in dB (which instruments are playing)
  - onsets16: per stem, 4 values per beat (one per 16th note): the strongest onset
    near that 16th position, divided by the stem's 95th-percentile onset strength

Writes JSON consumed by Blooper.Analyzer.
"""

import argparse
import json
import sys

import librosa
import numpy as np

SR = 22050
HOP = 512


def load_mono(path):
    y, _ = librosa.load(path, sr=SR, mono=True)
    return y


def beat_frames(beats, n_frames):
    beats = np.asarray(beats, dtype=float)
    period = float(np.median(np.diff(beats))) if len(beats) > 1 else 0.5
    edges = np.append(beats, beats[-1] + period)
    frames = librosa.time_to_frames(edges, sr=SR, hop_length=HOP)
    return np.clip(frames, 0, n_frames)


def sync(feature, frames, aggregate):
    """Aggregate feature columns within each [frames[i], frames[i+1]) interval."""
    out = np.zeros((feature.shape[0], len(frames) - 1), dtype=float)
    for i in range(len(frames) - 1):
        a, b = frames[i], max(frames[i + 1], frames[i] + 1)
        seg = feature[:, a:b]
        if seg.shape[1] > 0:
            out[:, i] = aggregate(seg, axis=1)
    return out


def sixteenths(env, beats):
    """Per beat, the peak onset strength around each of its four 16th positions."""
    beats = np.asarray(beats, dtype=float)
    period = float(np.median(np.diff(beats)))
    ref = float(np.percentile(env, 95)) or 1.0
    rows = []
    for i, b in enumerate(beats):
        nxt = beats[i + 1] if i + 1 < len(beats) else b + period
        step = (nxt - b) / 4
        row = []
        for k in range(4):
            t = b + k * step
            a = librosa.time_to_frames(t - step / 2, sr=SR, hop_length=HOP)
            z = librosa.time_to_frames(t + step / 2, sr=SR, hop_length=HOP)
            seg = env[max(0, a): max(a + 1, z)]
            row.append(float(seg.max() / ref) if len(seg) else 0.0)
        rows.append(row)
    return rows


def main(argv):
    parser = argparse.ArgumentParser(description="Beat-synchronous features.")
    parser.add_argument("--mix", required=True)
    parser.add_argument("--harmonic", nargs="+", required=True,
                        help="Stems summed for chroma (e.g. bass + other).")
    parser.add_argument("--stem", nargs="*", default=[], metavar="NAME=PATH",
                        help="Stems to measure loudness for.")
    parser.add_argument("--beats", required=True, help="beats.json from beats.py.")
    parser.add_argument("--out", required=True)
    args = parser.parse_args(argv)

    with open(args.beats, encoding="utf-8") as f:
        beats = json.load(f)["beats"]
    if len(beats) < 2:
        raise SystemExit("Need at least two beats.")

    mix = load_mono(args.mix)
    harmonic = None
    for p in args.harmonic:
        y = load_mono(p)
        harmonic = y if harmonic is None else harmonic[:len(y)] + y[:len(harmonic)]

    tuning = float(librosa.estimate_tuning(y=harmonic, sr=SR))
    chroma = librosa.feature.chroma_cqt(y=harmonic, sr=SR, hop_length=HOP, tuning=tuning)
    mfcc = librosa.feature.mfcc(y=mix, sr=SR, hop_length=HOP, n_mfcc=13)
    n = min(chroma.shape[1], mfcc.shape[1])
    frames = beat_frames(beats, n)

    result = {
        "beat_times": [float(b) for b in beats],
        "tuning": tuning,
        "chroma": sync(chroma[:, :n], frames, np.mean).T.tolist(),
        "mfcc": sync(mfcc[:, :n], frames, np.mean).T.tolist(),
        "stem_rms_db": {},
    }
    result["onsets16"] = {}
    for spec in args.stem:
        name, path = spec.split("=", 1)
        y = load_mono(path)
        rms = librosa.feature.rms(y=y, hop_length=HOP)[:, :n]
        db = librosa.amplitude_to_db(sync(rms, frames, np.mean)[0], ref=1.0)
        result["stem_rms_db"][name] = [float(x) for x in db]
        if name != "vocals":
            result["onsets16"][name] = sixteenths(librosa.onset.onset_strength(y=y, sr=SR, hop_length=HOP), beats)

    with open(args.out, "w", encoding="utf-8") as f:
        json.dump(result, f)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
