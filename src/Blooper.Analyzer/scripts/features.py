"""Beat-synchronous features for segmentation, key and chord detection.

For every beat interval [beat_i, beat_i+1) (the last one runs one median beat
period) this computes:
  - chroma: 12-bin constant-Q chroma of the harmonic stems, tuning-corrected
  - chord_chroma: chroma for chord recognition: semitone CQT of the upper harmony
    (guitar, piano, other) and of the bass, each log-compressed, folded and summed
  - upper_chroma: the upper-harmony part of chord_chroma alone (decides major vs minor:
    a bass note's overtones include its major third)
  - bass_chroma: the bass stem's pitch classes (C1..B4), per beat summing to 1
  - bass_notes: the bass stem's pitch classes from C2..B4 without compression, per beat
    summing to 1 (which note the bass plays: slash chords)
    (with --bass/--upper; see benchmarks/chords for how these were chosen)
  - chord_chroma_half, bass_chroma_half: chord_chroma and bass_chroma per half beat (two rows a
    beat): whether a chord starts on the beat or is pushed (played ahead of the next beat)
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


# Chord chroma: three CQT bins per semitone, grouped around each semitone's center.
CQT_FMIN = librosa.note_to_hz("C1") * 2 ** (-1 / 36)
N_SEMITONES = 84  # C1..B7
CHORD_COMPRESS = 20.0  # log1p(c * x / max): loud notes don't drown out the rest


def semitone_spectrum(y, tuning, beats):
    """Constant-Q magnitude in semitone bins, per beat (beats x 84) and per half beat (2 beats x 84)."""
    c = np.abs(librosa.cqt(y, sr=SR, hop_length=HOP, fmin=CQT_FMIN, n_bins=N_SEMITONES * 3,
                           bins_per_octave=36, tuning=tuning))
    c = c.reshape(N_SEMITONES, 3, -1).max(axis=1)
    beats = np.asarray(beats, dtype=float)
    ends = np.append(beats[1:], beats[-1] + float(np.median(np.diff(beats))))
    halves = np.append(np.column_stack([beats, (beats + ends) / 2]).ravel(), ends[-1])
    half_frames = np.clip(librosa.time_to_frames(halves, sr=SR, hop_length=HOP), 0, c.shape[1])
    return sync(c, beat_frames(beats, c.shape[1]), np.mean).T, sync(c, half_frames, np.mean).T


def fold(spec, lo, hi):
    """Semitone bins [lo, hi) -> log-compressed 12-bin chroma (pitch class 0 = C)."""
    s = spec[:, lo:hi]
    s = np.log1p(CHORD_COMPRESS * s / (s.max() + 1e-12))
    chroma = np.zeros((spec.shape[0], 12))
    for k in range(s.shape[1]):
        chroma[:, (lo + k) % 12] += s[:, k]
    return chroma


def chord_features(upper_paths, bass_path, tuning, beats):
    upper = None
    for p in upper_paths:
        y = load_mono(p)
        upper = y if upper is None else upper[:len(y)] + y[:len(upper)]
    bass = load_mono(bass_path) if bass_path else None
    n = len(beats)
    silent = np.zeros((n, N_SEMITONES)), np.zeros((2 * n, N_SEMITONES))
    up, up_half = semitone_spectrum(upper, tuning, beats) if upper is not None else silent
    bs, bs_half = semitone_spectrum(bass, tuning, beats) if bass is not None else silent
    bass_chroma = fold(bs, 0, 48)  # C1..B4
    upper_chroma = fold(up, 12, 84)  # C2..B7 upper harmony
    chord_chroma = upper_chroma + bass_chroma  # plus the bass
    bass_dist = bass_chroma / (bass_chroma.sum(axis=1, keepdims=True) + 1e-12)
    notes = bs[:, 12:48].reshape(n, 3, 12).sum(axis=1)  # C2..B4: C1's long CQT window smears beats
    bass_notes = notes / (notes.sum(axis=1, keepdims=True) + 1e-12)
    bass_half = fold(bs_half, 0, 48)
    half = fold(up_half, 12, 84) + bass_half, bass_half / (bass_half.sum(axis=1, keepdims=True) + 1e-12)
    return chord_chroma, bass_dist, upper_chroma, bass_notes, half


def main(argv):
    parser = argparse.ArgumentParser(description="Beat-synchronous features.")
    parser.add_argument("--mix", help="The mix (for MFCCs); not needed with --chords-only.")
    parser.add_argument("--harmonic", nargs="+", required=True,
                        help="Stems summed for chroma (e.g. bass + other).")
    parser.add_argument("--stem", nargs="*", default=[], metavar="NAME=PATH",
                        help="Stems to measure loudness for.")
    parser.add_argument("--beats", required=True, help="beats.json from beats.py.")
    parser.add_argument("--upper", nargs="*", default=[], help="Upper-harmony stems (guitar, piano, other).")
    parser.add_argument("--bass", default=None, help="Bass stem.")
    parser.add_argument("--chords-only", action="store_true",
                        help="Only beat times, tuning, chroma, chord chroma and stem loudness (no MFCC/onsets).")
    parser.add_argument("--out", required=True)
    args = parser.parse_args(argv)
    if not args.chords_only and not args.mix:
        parser.error("--mix is required unless --chords-only")

    with open(args.beats, encoding="utf-8") as f:
        beats = json.load(f)["beats"]
    if len(beats) < 2:
        raise SystemExit("Need at least two beats.")

    harmonic = None
    for p in args.harmonic:
        y = load_mono(p)
        harmonic = y if harmonic is None else harmonic[:len(y)] + y[:len(harmonic)]

    tuning = float(librosa.estimate_tuning(y=harmonic, sr=SR))
    chroma = librosa.feature.chroma_cqt(y=harmonic, sr=SR, hop_length=HOP, tuning=tuning)
    if args.chords_only:
        n = chroma.shape[1]
        mfcc = None
    else:
        mfcc = librosa.feature.mfcc(y=load_mono(args.mix), sr=SR, hop_length=HOP, n_mfcc=13)
        n = min(chroma.shape[1], mfcc.shape[1])
    frames = beat_frames(beats, n)

    result = {
        "beat_times": [float(b) for b in beats],
        "tuning": tuning,
        "chroma": sync(chroma[:, :n], frames, np.mean).T.tolist(),
        "mfcc": sync(mfcc[:, :n], frames, np.mean).T.tolist() if mfcc is not None else [],
        "stem_rms_db": {},
    }
    if args.upper or args.bass:
        chord_chroma, bass_chroma, upper_chroma, bass_notes, half = chord_features(args.upper, args.bass, tuning, beats)
        result["bass_notes"] = bass_notes.tolist()
        result["chord_chroma"] = chord_chroma.tolist()
        result["upper_chroma"] = upper_chroma.tolist()
        result["bass_chroma"] = bass_chroma.tolist()
        result["chord_chroma_half"] = half[0].tolist()
        result["bass_chroma_half"] = half[1].tolist()
    result["onsets16"] = {}
    for spec in args.stem:
        name, path = spec.split("=", 1)
        y = load_mono(path)
        rms = librosa.feature.rms(y=y, hop_length=HOP)[:, :n]
        db = librosa.amplitude_to_db(sync(rms, frames, np.mean)[0], ref=1.0)
        result["stem_rms_db"][name] = [float(x) for x in db]
        if name != "vocals" and not args.chords_only:
            result["onsets16"][name] = sixteenths(librosa.onset.onset_strength(y=y, sr=SR, hop_length=HOP), beats)

    with open(args.out, "w", encoding="utf-8") as f:
        json.dump(result, f)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
