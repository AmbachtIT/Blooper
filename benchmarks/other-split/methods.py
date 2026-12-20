"""Candidate methods for splitting the `other` stem. Each takes a stereo mix (2, n) and the
section's context and returns named outputs that sum to the mix (soft masks that add up to 1).

    sustained / attack   what a pad and a sharp-attack instrument would land in
    other names          tracks without a role (stereo positions, residuals)
"""
import numpy as np
import librosa
import scipy.ndimage as ndi

N_FFT, HOP = 4096, 512
EPS = 1e-10


def stft(y):
    return np.stack([librosa.stft(c, n_fft=N_FFT, hop_length=HOP) for c in y])


def istft(S, n):
    return np.stack([librosa.istft(c, hop_length=HOP, length=n) for c in S])


def apply(S, n, masks):
    """Masks (each freq x time, any scale) normalized to sum 1, applied to both channels."""
    total = sum(masks.values()) + EPS
    return {k: istft(S * (m / total)[None], n) for k, m in masks.items()}


# ---------------------------------------------------------------- HPSS family

def hpss(y, sr, ctx, kernel=31, margin=1.0, wide=False):
    S = stft(y)
    mag = np.abs(S).mean(0)
    if wide:  # long in time for what holds (a pad), short for what strikes
        kernel = (int(round(0.75 * sr / HOP)) | 1, 31)
    H, P = librosa.decompose.hpss(mag, kernel_size=kernel, margin=margin, mask=True)
    if margin > 1:
        return apply(S, y.shape[1], {"sustained": H, "attack": P, "residual": np.clip(1 - H - P, 0, 1)})
    return apply(S, y.shape[1], {"sustained": H, "attack": P})


# ---------------------------------------------------------------- stereo position

def stereo(y, sr, ctx, k=2):
    """Clusters time-frequency bins by where they sit between left and right."""
    S = stft(y)
    L, R = np.abs(S[0]), np.abs(S[1])
    pan = (R - L) / (L + R + EPS)                      # -1 left .. 1 right
    w = (L + R) ** 2
    flat_p, flat_w = pan.ravel(), w.ravel()
    keep = flat_w > flat_w.max() * 1e-6
    p, wt = flat_p[keep], flat_w[keep]
    # weighted k-means in 1-D, from quantile starts
    centers = np.quantile(p, np.linspace(0.15, 0.85, k))
    for _ in range(30):
        assign = np.argmin(np.abs(p[:, None] - centers[None]), axis=1)
        centers = np.array([np.average(p[assign == j], weights=wt[assign == j]) if np.any(assign == j) else centers[j] for j in range(k)])
    spread = max(float(np.sqrt(np.average((p - centers[assign]) ** 2, weights=wt))), 0.05)
    masks = {f"pan{j}": np.exp(-0.5 * ((pan - c) / spread) ** 2) for j, c in enumerate(sorted(centers))}
    return apply(S, y.shape[1], masks)


# ---------------------------------------------------------------- REPET (repeating background)

def repet(y, sr, ctx, margin_bg=2.0, margin_fg=10.0):
    S = stft(y)
    mag = np.abs(S).mean(0)
    width = int(librosa.time_to_frames(2, sr=sr, hop_length=HOP))
    filt = librosa.decompose.nn_filter(mag, aggregate=np.median, metric="cosine", width=width)
    filt = np.minimum(mag, filt)
    bg = librosa.util.softmask(filt, margin_bg * (mag - filt), power=2)
    fg = librosa.util.softmask(mag - filt, margin_fg * filt, power=2)
    return apply(S, y.shape[1], {"sustained": bg, "attack": fg})


# ---------------------------------------------------------------- notes from a chord-informed NMF

MIDI_LO, MIDI_HI = 36, 96


def harmonic_templates(sr, tuning_cents=0.0, partials=24):
    freqs = librosa.fft_frequencies(sr=sr, n_fft=N_FFT)
    W = np.zeros((len(freqs), MIDI_HI - MIDI_LO + 1))
    for j, midi in enumerate(range(MIDI_LO, MIDI_HI + 1)):
        f0 = librosa.midi_to_hz(midi + tuning_cents / 100)
        for h in range(1, partials + 1):
            f = f0 * h * np.sqrt(1 + 0.0002 * h * h)   # a little inharmonicity, as strings have
            if f > sr / 2 - 200:
                break
            width = max(f * 0.012, 3.0)
            W[:, j] += (h ** -0.9) * np.exp(-0.5 * ((freqs - f) / width) ** 2)
    return W / (W.sum(0, keepdims=True) + EPS)


def allowed_pitches(ctx, n_frames, sr):
    """Per frame, which pitches may sound: the chord's tones fully, the key's other notes a little."""
    times = librosa.frames_to_time(np.arange(n_frames), sr=sr, hop_length=HOP)
    prior = np.full((MIDI_HI - MIDI_LO + 1, n_frames), 0.02)
    key = ctx.get("scale_pcs") or list(range(12))
    pcs = np.arange(MIDI_LO, MIDI_HI + 1) % 12
    prior[np.isin(pcs, key)] = 0.35
    for s, e, chord in ctx.get("chords", []):
        cols = (times >= s) & (times < e)
        rows = np.isin(pcs, chord)
        prior[np.ix_(rows, cols)] = 1.0
    return prior


def nmf_notes(y, sr, ctx, iterations=120, chord_informed=True, hold_s=0.6):
    """
    Pitched notes from an NMF with fixed harmonic templates (activations steered to the chord's
    tones), a few free components for what is not pitched (pick, hammer, breath), then each note
    sorted by how it moves: struck (sharp rise, then decay) -> attack; held to a chord change ->
    sustained (pad); held but not with the chords -> melody.
    """
    S = stft(y)
    n = y.shape[1]
    V = np.abs(S).mean(0) + EPS
    Wh = harmonic_templates(sr, ctx.get("tuning", 0.0))
    support = Wh > Wh.max(0, keepdims=True) * 1e-3   # partials may change strength, nothing else
    kh = Wh.shape[1]
    k_free = 3
    rng = np.random.default_rng(0)
    Wf = ndi.gaussian_filter1d(rng.random((V.shape[0], k_free)) + 0.1, 40, axis=0)
    Wf /= Wf.sum(0, keepdims=True)
    H = rng.random((kh + k_free, V.shape[1])) + 0.1
    prior = allowed_pitches(ctx, V.shape[1], sr) if chord_informed else np.ones((kh, V.shape[1]))
    for it in range(iterations):  # KL multiplicative updates
        W = np.hstack([Wh, Wf])
        WH = W @ H + EPS
        H *= (W.T @ (V / WH)) / (W.sum(0)[:, None] + EPS)
        H[:kh] *= prior ** 0.15
        WH = W @ H + EPS
        R = V / WH
        if it >= 10:  # first settle the activations on the plain templates
            Wh *= (R @ H[:kh].T) / (H[:kh].sum(1)[None] + EPS)
            Wh *= support
            Wh /= Wh.sum(0, keepdims=True) + EPS
        Wf *= (R @ H[kh:].T) / (H[kh:].sum(1)[None] + EPS)
        Wf = ndi.gaussian_filter1d(Wf, 40, axis=0)   # broadband only: no notes in here
        Wf /= Wf.sum(0, keepdims=True) + EPS
    W = np.hstack([Wh, Wf])

    A = H[:kh]  # pitch activations (templates sum to 1)
    frame_t = HOP / sr
    # per pitch: what holds (the level that stays up for hold_s: a grey opening) and the strikes on top
    hold = max(int(round(hold_s / frame_t)), 3)
    smooth = ndi.median_filter(A, size=(1, 7))           # NMF activations jitter frame to frame
    held = np.minimum(ndi.grey_opening(smooth, size=(1, hold)), A)
    struck = np.maximum(A - held, 0)
    # what holds: with the chords (starts near a chord change, lasts most of it) -> pad, else melody
    chord_starts = np.array([s for s, _, _ in ctx.get("chords", [])] or [0.0])
    pad = np.zeros_like(held)
    thresh = held.max() * 0.02
    for p in range(kh):
        labels, count = ndi.label(held[p] > thresh)
        for seg in range(1, count + 1):
            idx = np.flatnonzero(labels == seg)
            start, length = idx[0] * frame_t, len(idx) * frame_t
            if np.min(np.abs(chord_starts - start)) < 0.25 and length > 0.9 or length > 2.5:
                pad[p, idx] = held[p, idx]
    melody = held - pad
    models = {"attack": Wh @ struck + Wf @ H[kh:],  # unpitched sound goes with the strikes
              "sustained": Wh @ pad, "melody": Wh @ melody}
    masks = {k: m ** 2 for k, m in models.items() if m.sum() > V.sum() * 1e-3}
    return apply(S, n, masks)


# ---------------------------------------------------------------- the ceiling

def oracle(y, sr, ctx):
    """Ideal ratio masks from the true parts: the best any masking method could do."""
    refs = ctx["refs"]
    S = stft(y)
    masks = {k: np.abs(stft(r)).mean(0) ** 2 for k, r in refs.items()}
    names = {"pad": "sustained", "attack": "attack", "melody": "melody"}
    return {names[k]: v for k, v in apply(S, y.shape[1], masks).items()}


METHODS = {
    "hpss": lambda y, sr, c: hpss(y, sr, c),
    "hpss-wide": lambda y, sr, c: hpss(y, sr, c, wide=True),
    "hpss-wide-m2": lambda y, sr, c: hpss(y, sr, c, wide=True, margin=2.0),
    "stereo2": lambda y, sr, c: stereo(y, sr, c, 2),
    "stereo3": lambda y, sr, c: stereo(y, sr, c, 3),
    "repet": repet,
    "notes": nmf_notes,
    "notes-free": lambda y, sr, c: nmf_notes(y, sr, c, chord_informed=False),
    "oracle": oracle,
}
