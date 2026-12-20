"""Beat and downbeat tracking via beat_this (Foscarin et al., ISMIR 2024).

Runs on the full mix (beat_this is trained on mixes, not drum stems) and writes
JSON: {"beats": [seconds...], "downbeats": [seconds...], "beat_strengths": [p...],
"device": "...", "beat_confidence": p, "downbeat_confidence": p}, where p is the
network's probability (sigmoid of its frame logits) at each chosen beat, and its mean
at the chosen beats / downbeats.
"""

import argparse
import json
import sys

import soundfile as sf
import torch
from beat_this.inference import Audio2Beats, Audio2Frames

FPS = 50  # beat_this frame rate


def strengths(logits, times):
    """Peak probability within one frame of each chosen time."""
    probs = torch.sigmoid(logits.float()).cpu().numpy().ravel()
    peaks = []
    for t in times:
        i = int(round(t * FPS))
        window = probs[max(0, i - 1): i + 2]
        peaks.append(float(window.max()) if len(window) else 0.0)
    return peaks


def confidence(logits, times):
    """Mean peak probability within one frame of each chosen time."""
    peaks = strengths(logits, times)
    return float(sum(peaks) / len(peaks)) if peaks else 0.0


def main(argv):
    parser = argparse.ArgumentParser(description="Beat/downbeat tracking via beat_this.")
    parser.add_argument("input", help="Input audio file (WAV).")
    parser.add_argument("output", help="Output JSON path.")
    parser.add_argument("--checkpoint", default="final0", help="beat_this checkpoint (default final0).")
    args = parser.parse_args(argv)

    device = "cuda" if torch.cuda.is_available() else "cpu"
    audio, sr = sf.read(args.input, dtype="float32")
    # dbn=False: the transformer's own peak picking; the DBN needs madmom and is
    # not better on modern material according to the beat_this paper.
    tracker = Audio2Beats(checkpoint_path=args.checkpoint, device=device, dbn=False)
    beat_logits, downbeat_logits = Audio2Frames.__call__(tracker, audio, sr)
    beats, downbeats = tracker.frames2beats(beat_logits, downbeat_logits)

    with open(args.output, "w", encoding="utf-8") as f:
        json.dump({
            "beats": [float(b) for b in beats],
            "downbeats": [float(d) for d in downbeats],
            # how sure the network is of each beat (a pickup needs sure beats)
            "beat_strengths": strengths(beat_logits, beats),
            "device": device,
            "beat_confidence": confidence(beat_logits, beats),
            "downbeat_confidence": confidence(downbeat_logits, downbeats),
        }, f)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
