"""Chord-quality probabilities with BTC (Park et al., "A Bi-Directional Transformer for Musical
Chord Recognition", ISMIR 2019; MIT license), large-vocabulary model: 12 roots x 14 qualities
(min, maj, dim, aug, min6, maj6, min7, minmaj7, maj7, 7, dim7, hdim7, sus2, sus4) + X + N.

Usage:
    python btc_chords.py <output.npz|output.json> --audio a.wav [b.wav ...] [--btc DIR]
        [--spans spans.json]

The audio files are summed (pass the non-vocal stems, or the mix) and analyzed like BTC's own
test.py: 22.05 kHz mono, 144-bin CQT (24 per octave) in 10 s chunks, log magnitude,
normalized with the training mean/std, 108-frame windows through the transformer.

Without --spans, writes an .npz with "probs" (frames x 170, softmax), "frame_seconds" and
"labels". With --spans (JSON list of [start, end] seconds), writes JSON with the average
probability of each class over each span: {"labels": [...], "spans": [[p0..p169], ...]}.

BTC's code comes from its repository (default %USERPROFILE%/.blooper/vendor/btc). The
checkpoint is a pickle: it is loaded with torch's weights_only loader, allowing only the
NumPy scalar types it holds (mean and std), so it cannot run code.
"""
from __future__ import annotations

import argparse
import codecs
import json
import os
import sys
from pathlib import Path

import numpy as np

HOME = Path(os.environ.get("BLOOPER_HOME", Path.home() / ".blooper"))
SR = 22050
N_BINS, BINS_PER_OCTAVE, HOP = 144, 24, 2048
INST_LEN, TIMESTEP = 10.0, 108
ROOTS = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"]
QUALITIES = ["min", "maj", "dim", "aug", "min6", "maj6", "min7", "minmaj7", "maj7", "7", "dim7", "hdim7", "sus2", "sus4"]


def labels() -> list[str]:
    out = [f"{ROOTS[i // 14]}:{QUALITIES[i % 14]}" for i in range(168)]
    return out + ["X", "N"]


def load_audio(paths: list[str]) -> np.ndarray:
    import librosa
    total = None
    for p in paths:
        y, _ = librosa.load(p, sr=SR, mono=True)
        if total is None:
            total = y
        else:
            n = max(len(total), len(y))
            total = np.pad(total, (0, n - len(total))) + np.pad(y, (0, n - len(y)))
    return total


def features(y: np.ndarray) -> np.ndarray:
    import librosa
    chunk = int(SR * INST_LEN)
    parts, start = [], 0
    while len(y) > start + chunk:
        parts.append(librosa.cqt(y[start:start + chunk], sr=SR, n_bins=N_BINS, bins_per_octave=BINS_PER_OCTAVE, hop_length=HOP))
        start += chunk
    parts.append(librosa.cqt(y[start:], sr=SR, n_bins=N_BINS, bins_per_octave=BINS_PER_OCTAVE, hop_length=HOP))
    return np.log(np.abs(np.concatenate(parts, axis=1)) + 1e-6).T  # frames x 144


def load_model(btc_dir: Path, device):
    import torch
    from numpy._core.multiarray import scalar
    sys.path.insert(0, str(btc_dir))
    if not hasattr(np, "float"):
        np.float = float  # BTC (2019) uses the alias that NumPy 1.24 removed
    import yaml
    from btc_model import BTC_model  # noqa: E402

    config = yaml.safe_load((btc_dir / "run_config.yaml").read_text(encoding="utf-8"))["model"]
    config["num_chords"] = 170
    model = BTC_model(config=config).to(device)
    torch.serialization.add_safe_globals([(scalar, "numpy.core.multiarray.scalar"), np.dtype, codecs.encode,
                                          type(np.dtype("float64")), type(np.dtype("float32"))])
    ck = torch.load(str(btc_dir / "test" / "btc_model_large_voca.pt"), weights_only=True, map_location=device)
    model.load_state_dict(ck["model"])
    model.eval()
    return model, float(ck["mean"]), float(ck["std"])


def probabilities(feature: np.ndarray, model, mean: float, std: float, device) -> np.ndarray:
    import torch
    x = (feature - mean) / std
    n = len(x)
    pad = (-n) % TIMESTEP
    x = np.pad(x, ((0, pad), (0, 0)))
    out = []
    with torch.no_grad():
        t = torch.tensor(x, dtype=torch.float32, device=device).unsqueeze(0)
        for i in range(len(x) // TIMESTEP):
            h, _ = model.self_attn_layers(t[:, i * TIMESTEP:(i + 1) * TIMESTEP, :])
            logits = model.output_layer.output_projection(h)  # raw scores (output_layer returns argmax)
            out.append(torch.softmax(logits, dim=-1).squeeze(0).cpu().numpy())
    return np.concatenate(out)[:n]


def main(argv):
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("output")
    ap.add_argument("--audio", nargs="+", required=True)
    ap.add_argument("--btc", default=str(HOME / "vendor" / "btc"))
    ap.add_argument("--spans", default=None)
    args = ap.parse_args(argv)

    import torch
    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
    model, mean, std = load_model(Path(args.btc), device)
    probs = probabilities(features(load_audio(args.audio)), model, mean, std, device)
    frame = INST_LEN / TIMESTEP

    if args.spans:
        spans = json.loads(Path(args.spans).read_text(encoding="utf-8"))
        times = (np.arange(len(probs)) + 0.5) * frame
        rows = []
        for start, end in spans:
            sel = (times >= start) & (times < end)
            rows.append([round(float(v), 4) for v in (probs[sel].mean(axis=0) if sel.any() else np.zeros(probs.shape[1]))])
        Path(args.output).write_text(json.dumps({"labels": labels(), "spans": rows}), encoding="utf-8")
    else:
        np.savez_compressed(args.output, probs=probs.astype(np.float32), frame_seconds=frame, labels=np.array(labels()))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
