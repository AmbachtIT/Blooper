"""Beat and downbeat tracking via beat_this (Foscarin et al., ISMIR 2024).

Runs on the full mix (beat_this is trained on mixes, not drum stems) and writes
JSON: {"beats": [seconds...], "downbeats": [seconds...], "device": "..."}.
"""

import argparse
import json
import sys

import soundfile as sf
import torch
from beat_this.inference import Audio2Beats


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
    beats, downbeats = tracker(audio, sr)

    with open(args.output, "w", encoding="utf-8") as f:
        json.dump({
            "beats": [float(b) for b in beats],
            "downbeats": [float(d) for d in downbeats],
            "device": device,
        }, f)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
