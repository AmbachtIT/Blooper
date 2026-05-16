"""Foreground/background separation via librosa's nn_filter recipe.

Identifies repeating spectral content (background, e.g. sustained organ chords)
and subtracts it from the mix, leaving the non-repeating foreground
(e.g. lead guitar). Stereo is preserved by processing channels independently.

Algorithm follows librosa's canonical vocal-separation recipe:
  https://librosa.org/doc/main/auto_examples/plot_vocal_separation.html
"""

import argparse
import sys

import librosa
import numpy as np
import soundfile as sf


def split_channel(y, sr, width_seconds, margin_bg, margin_fg, power):
    s_full, phase = librosa.magphase(librosa.stft(y))
    width_frames = max(1, int(librosa.time_to_frames(width_seconds, sr=sr)))
    s_filter = librosa.decompose.nn_filter(
        s_full, aggregate=np.median, metric="cosine", width=width_frames)
    s_filter = np.minimum(s_full, s_filter)

    mask_bg = librosa.util.softmask(s_filter, margin_bg * (s_full - s_filter), power=power)
    mask_fg = librosa.util.softmask(s_full - s_filter, margin_fg * s_filter, power=power)

    bg = librosa.istft(mask_bg * s_full * phase, length=len(y))
    fg = librosa.istft(mask_fg * s_full * phase, length=len(y))
    return bg, fg


def split(input_path, bg_path, fg_path, width_seconds, margin_bg, margin_fg, power):
    audio, sr = librosa.load(input_path, sr=None, mono=False)

    if audio.ndim == 1:
        bg, fg = split_channel(audio, sr, width_seconds, margin_bg, margin_fg, power)
    else:
        bg_channels, fg_channels = [], []
        for ch in range(audio.shape[0]):
            b, f = split_channel(audio[ch], sr, width_seconds, margin_bg, margin_fg, power)
            bg_channels.append(b)
            fg_channels.append(f)
        bg = np.stack(bg_channels, axis=-1)
        fg = np.stack(fg_channels, axis=-1)

    sf.write(bg_path, bg, sr, subtype="PCM_16")
    sf.write(fg_path, fg, sr, subtype="PCM_16")


def main(argv):
    parser = argparse.ArgumentParser(description="Foreground/background separation via librosa nn_filter.")
    parser.add_argument("input", help="Input audio file.")
    parser.add_argument("--background", required=True, help="Output WAV for repeating background.")
    parser.add_argument("--foreground", required=True, help="Output WAV for varying foreground.")
    parser.add_argument("--width-seconds", type=float, default=2.0,
                        help="Time window for similarity search (default 2.0s).")
    parser.add_argument("--margin-bg", type=float, default=2.0,
                        help="Soft-mask margin for background (default 2.0).")
    parser.add_argument("--margin-fg", type=float, default=10.0,
                        help="Soft-mask margin for foreground (default 10.0).")
    parser.add_argument("--power", type=float, default=2.0,
                        help="Soft-mask power (default 2.0).")
    args = parser.parse_args(argv)
    split(args.input, args.background, args.foreground,
          args.width_seconds, args.margin_bg, args.margin_fg, args.power)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
