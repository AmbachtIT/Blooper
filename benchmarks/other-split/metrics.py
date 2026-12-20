"""Scores for split results: the true one (needs the parts) and reference-free ones (do not)."""
import numpy as np
import librosa

EPS = 1e-10
N_FFT, HOP = 2048, 512


def si_sdr(est, ref):
    e, s = est.ravel().astype(np.float64), ref.ravel().astype(np.float64)
    alpha = np.dot(e, s) / (np.dot(s, s) + EPS)
    target = alpha * s
    return 10 * np.log10((np.dot(target, target) + EPS) / (np.dot(e - target, e - target) + EPS))


def mono_mag(y):
    return np.abs(librosa.stft(y.mean(0), n_fft=N_FFT, hop_length=HOP))


FEATURES = ["share", "leak", "flux", "onset_conc", "flatness", "sparkle", "timbre_var", "harmony", "sustain"]


def features(out, mix, sr, chords):
    """What an output shows on its own (and against the rest of the mix)."""
    M = mono_mag(out)
    R = mono_mag(mix - out)
    P = M ** 2
    energy = P.sum() + EPS
    f = {}
    f["share"] = 10 * np.log10(energy / (mono_mag(mix) ** 2).sum())
    # the same bins loud in this output and in the rest: leakage both ways
    f["leak"] = float(np.minimum(M, R).sum() / (M.sum() + EPS))
    # how much it strikes: positive spectral change per unit of level
    flux = np.maximum(np.diff(M, axis=1), 0).sum(0)
    f["flux"] = float(flux.sum() / (M.sum() + EPS))
    rms = P.sum(0)
    envelope = librosa.onset.onset_strength(S=librosa.amplitude_to_db(M + EPS), sr=sr, hop_length=HOP)
    onsets = librosa.onset.onset_detect(onset_envelope=envelope, sr=sr, hop_length=HOP, backtrack=True)
    near = np.zeros_like(rms, dtype=bool)
    for o in onsets:
        near[o: o + 4] = True
    f["onset_conc"] = float(rms[near].sum() / (rms.sum() + EPS))
    flat = librosa.feature.spectral_flatness(S=M + EPS)[0]
    f["flatness"] = float(np.average(flat, weights=rms + EPS))
    # isolated specks: bins far above both time neighbours (masking's "twinkle")
    left, right = np.roll(M, 1, axis=1), np.roll(M, -1, axis=1)
    speck = M > 4 * (left + right) / 2 + EPS
    f["sparkle"] = float(P[speck].sum() / energy)
    # one instrument keeps its sound: spread of half-second timbre (MFCC) means, weighted by level
    mfcc = librosa.feature.mfcc(S=librosa.power_to_db(librosa.feature.melspectrogram(S=P, sr=sr) + EPS), n_mfcc=14)[1:]
    win = max(int(0.5 * sr / HOP), 1)
    blocks = [(mfcc[:, i:i + win].mean(1), rms[i:i + win].sum()) for i in range(0, mfcc.shape[1] - win + 1, win)]
    if len(blocks) > 2:
        vecs = np.array([b for b, _ in blocks]); w = np.array([x for _, x in blocks]) + EPS
        mean = np.average(vecs, axis=0, weights=w)
        f["timbre_var"] = float(np.sqrt(np.average(((vecs - mean) ** 2).mean(1), weights=w)))
    else:
        f["timbre_var"] = 0.0
    # fits the chords: chroma against the chord's tones, per frame, weighted by level
    chroma = librosa.feature.chroma_stft(S=P, sr=sr)
    times = librosa.frames_to_time(np.arange(chroma.shape[1]), sr=sr, hop_length=HOP)
    fit, weight = 0.0, 0.0
    for s, e, pcs in chords:
        cols = (times >= s) & (times < e)
        if not cols.any():
            continue
        c = chroma[:, cols]
        inside = c[pcs].sum(0) / (c.sum(0) + EPS)
        fit += float((inside * rms[cols]).sum()); weight += float(rms[cols].sum())
    f["harmony"] = fit / (weight + EPS)
    # how long the sound holds: level a quarter second on relative to now, averaged
    lag = max(int(0.25 * sr / HOP), 1)
    if len(rms) > lag:
        f["sustain"] = float(np.average(np.minimum(rms[lag:] / (rms[:-lag] + EPS), 2.0), weights=rms[:-lag] + EPS))
    else:
        f["sustain"] = 1.0
    return f


# ---------------------------------------------------------------- notes (transcription) as a measure

_MODEL = None


def transcribe(y, sr, scratch):
    """Notes (onset s, offset s, MIDI pitch) in a track, by basic-pitch (ONNX)."""
    global _MODEL
    import soundfile as sf
    from basic_pitch.inference import predict, Model
    from basic_pitch import ICASSP_2022_MODEL_PATH
    if _MODEL is None:
        _MODEL = Model(ICASSP_2022_MODEL_PATH)
    sf.write(scratch, y.mean(0), sr)
    _, _, notes = predict(scratch, _MODEL)
    return [(float(a), float(b), int(p)) for a, b, p, *_ in notes]


def note_f1(est, ref, onset_tolerance=0.05):
    """Note F1: onset within onset_tolerance (s) and pitch within half a semitone (offsets not judged)."""
    import mir_eval
    if not ref:
        return float("nan")
    if not est:
        return 0.0
    def arrays(notes):
        iv = np.array([[a, max(b, a + 0.02)] for a, b, _ in notes])
        hz = librosa.midi_to_hz(np.array([p for _, _, p in notes]))
        return iv, hz
    (ri, rp), (ei, ep) = arrays(ref), arrays(est)
    _, _, f, _ = mir_eval.transcription.precision_recall_f1_overlap(ri, rp, ei, ep, onset_tolerance=onset_tolerance, offset_ratio=None)
    return float(f)
