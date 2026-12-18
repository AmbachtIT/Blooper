"""Two-stage stem separation via python-audio-separator.

Stage 1: a vocal model (default BS-RoFormer) splits the mix into vocals + instrumental.
Stage 2: an instrument model (default BS-Roformer-SW) splits the instrumental into
         drums / bass / other (plus guitar / piano for htdemucs_6s or BS-Roformer-SW).
Stage 3 (optional): a drum model (MDX23C DrumSep) splits the drum stem into
         drums_kick / drums_snare / drums_toms / drums_hh / drums_ride / drums_crash.
         These are extra tracks next to `drums`, which stays the complete drum stem;
         the parts don't sum exactly to it (see drum_unassigned_ratio).

`other` is defined as the instrumental minus the dedicated stems, so it absorbs the
vocal residue and anything stage 2 left unassigned, and the final stems sum to the mix.

Gain staging: audio-separator rescales any stem whose peak exceeds its
normalization_threshold (max 1.0), independently per stem, which would break the
stems-sum-to-mix property. So the mix is attenuated by HEADROOM before separation
(float32 WAV throughout, so this is lossless), the threshold is set to 1.0 (never
reached), and the gain is restored on the final stems.

Writes <outdir>/<stem>.wav for each final stem, <outdir>/separation.json with
statistics (see below), and prints a JSON summary to stdout.

separation.json "unassigned_ratio": the power of what the instrument model left
unassigned (instrumental minus all of its outputs, vocal residue included) relative
to the instrumental. Without reference stems the true separation quality is unknown;
this measures how much the model could not place, a proxy for its uncertainty.
"drum_unassigned_ratio": the same for the drum parts relative to the drum stem.
"""

import argparse
import json
import os
import shutil
import sys

import numpy as np
import soundfile as sf

HEADROOM = 0.25  # -12 dB
PEAK_LIMIT = 1.0


def build_separator(output_dir, model_dir):
    from audio_separator.separator import Separator
    return Separator(
        output_dir=output_dir,
        model_file_dir=model_dir,
        output_format="WAV",
        use_soundfile=True,               # output subtype follows the (float) input
        normalization_threshold=PEAK_LIMIT,
        amplification_threshold=0.0,
        log_level=30,                     # warnings only
    )


def to_float_wav(src, dst, gain):
    audio, sr = sf.read(src, dtype="float32", always_2d=True)
    sf.write(dst, audio * gain, sr, subtype="FLOAT")


def output_names(*stems):
    """audio-separator's custom names, keyed by its stem names (whose case varies by model)."""
    names = {}
    for stem, name in stems:
        for key in {stem, stem.lower(), stem.capitalize(), stem.upper()}:
            names[key] = name
    return names


def produced_stems(work, files):
    return {os.path.splitext(os.path.basename(f))[0]: os.path.join(work, os.path.basename(f)) for f in files}


def separate(input_path, out_dir, vocal_model, instrument_model, model_dir, drum_model=None):
    work = os.path.join(out_dir, "_work")
    os.makedirs(work, exist_ok=True)
    mix = os.path.join(work, "mix.wav")
    to_float_wav(input_path, mix, HEADROOM)

    sep = build_separator(work, model_dir)

    sep.load_model(vocal_model)
    sep.separate(mix, output_names(("Vocals", "vocals"), ("Instrumental", "instrumental")))

    sep.load_model(instrument_model)
    names = output_names(("Drums", "drums"), ("Bass", "bass"), ("Other", "other"),
                         ("Vocals", "vocals_residual"), ("Guitar", "guitar"), ("Piano", "piano"))
    stems = produced_stems(work, sep.separate(os.path.join(work, "instrumental.wav"), names))
    unexpected = set(stems) - {"drums", "bass", "other", "vocals_residual", "guitar", "piano"}
    if unexpected:
        raise RuntimeError(f"Instrument model produced unexpected stems: {sorted(unexpected)}")

    # `other` becomes the catch-all: instrumental minus every dedicated stem. That
    # folds in the vocal residue and whatever the instrument model left unassigned
    # (Demucs outputs don't sum exactly to their input), so the stems sum to the mix.
    stats = {"vocal_model": vocal_model, "instrument_model": instrument_model}
    inst_full, _ = sf.read(os.path.join(work, "instrumental.wav"), dtype="float32", always_2d=True)
    unassigned = inst_full.copy()
    for path in stems.values():
        stem, _ = sf.read(path, dtype="float32", always_2d=True)
        n = min(len(unassigned), len(stem))
        unassigned[:n] -= stem[:n]
    power = lambda x: float(np.mean(x.astype(np.float64) ** 2))
    stats["unassigned_ratio"] = power(unassigned) / max(power(inst_full), 1e-20)

    residual_path = stems.pop("vocals_residual", None)
    if "other" in stems:
        inst, sr = sf.read(os.path.join(work, "instrumental.wav"), dtype="float32", always_2d=True)
        other = inst.copy()
        for name, path in stems.items():
            if name == "other":
                continue
            stem, _ = sf.read(path, dtype="float32", always_2d=True)
            n = min(len(other), len(stem))
            other[:n] -= stem[:n]
        sf.write(stems["other"], other, sr, subtype="FLOAT")
    if residual_path:
        os.remove(residual_path)

    stems["vocals"] = os.path.join(work, "vocals.wav")

    if drum_model and "drums" in stems:
        stats["drum_model"] = drum_model
        sep.load_model(drum_model)
        parts = ["kick", "snare", "toms", "hh", "ride", "crash"]
        drum_parts = produced_stems(work, sep.separate(
            stems["drums"], output_names(*[(p, f"drums_{p}") for p in parts])))
        drums, _ = sf.read(stems["drums"], dtype="float32", always_2d=True)
        rest = drums.copy()
        for path in drum_parts.values():
            part, _ = sf.read(path, dtype="float32", always_2d=True)
            n = min(len(rest), len(part))
            rest[:n] -= part[:n]
        stats["drum_unassigned_ratio"] = power(rest) / max(power(drums), 1e-20)
        stems.update(drum_parts)

    final = {}
    for name, path in stems.items():
        audio, sr = sf.read(path, dtype="float32", always_2d=True)
        if np.abs(audio).max() >= PEAK_LIMIT * 0.999:
            raise RuntimeError(
                f"Stem '{name}' hit the peak limit despite {HEADROOM} headroom; "
                "audio-separator may have rescaled it.")
        dst = os.path.join(out_dir, f"{name}.wav")
        sf.write(dst, audio / HEADROOM, sr, subtype="FLOAT")
        final[name] = dst
    with open(os.path.join(out_dir, "separation.json"), "w", encoding="utf-8") as f:
        json.dump(stats, f)
    shutil.rmtree(work, ignore_errors=True)
    return final


def main(argv):
    parser = argparse.ArgumentParser(description="Two-stage stem separation.")
    parser.add_argument("input", help="Input audio file.")
    parser.add_argument("output_dir", help="Directory for <stem>.wav outputs.")
    parser.add_argument("--vocal-model", required=True)
    parser.add_argument("--instrument-model", required=True)
    parser.add_argument("--model-dir", required=True, help="Where model checkpoints are cached.")
    parser.add_argument("--drum-model", default=None, help="Optional drum-part model, e.g. MDX23C DrumSep.")
    args = parser.parse_args(argv)

    os.makedirs(args.output_dir, exist_ok=True)
    final = separate(args.input, args.output_dir, args.vocal_model,
                     args.instrument_model, args.model_dir, args.drum_model)
    json.dump({"stems": final}, sys.stdout)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
