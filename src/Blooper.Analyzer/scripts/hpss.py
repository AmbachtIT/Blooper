"""Harmonic/percussive source separation via librosa.

Reads an audio file, applies HPSS per channel, writes two WAV outputs.
Stereo is preserved by processing channels independently.
"""

import argparse
import sys

import librosa
import numpy as np
import soundfile as sf


def split(input_path, harmonic_path, percussive_path, margin_h, margin_p):
    audio, sr = librosa.load(input_path, sr=None, mono=False)

    if audio.ndim == 1:
        h, p = librosa.effects.hpss(audio, margin=(margin_h, margin_p))
    else:
        h_channels, p_channels = [], []
        for ch in range(audio.shape[0]):
            h_ch, p_ch = librosa.effects.hpss(audio[ch], margin=(margin_h, margin_p))
            h_channels.append(h_ch)
            p_channels.append(p_ch)
        h = np.stack(h_channels, axis=-1)
        p = np.stack(p_channels, axis=-1)

    sf.write(harmonic_path, h, sr, subtype="PCM_16")
    sf.write(percussive_path, p, sr, subtype="PCM_16")


def main(argv):
    parser = argparse.ArgumentParser(description="Harmonic/percussive split via librosa.")
    parser.add_argument("input", help="Input audio file (any format librosa can load).")
    parser.add_argument("--harmonic", required=True, help="Output path for harmonic WAV.")
    parser.add_argument("--percussive", required=True, help="Output path for percussive WAV.")
    parser.add_argument("--margin-h", type=float, default=3.0,
                        help="Hard-mask margin for harmonic stream (default 3.0).")
    parser.add_argument("--margin-p", type=float, default=3.0,
                        help="Hard-mask margin for percussive stream (default 3.0).")
    args = parser.parse_args(argv)
    split(args.input, args.harmonic, args.percussive, args.margin_h, args.margin_p)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
