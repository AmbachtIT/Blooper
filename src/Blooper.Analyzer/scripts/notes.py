"""Transcribes the notes of instrument stems with basic-pitch (Spotify, Apache-2.0; its ONNX model).

    python notes.py <out.json> --tuning-cents C --stem bass=<wav> --stem piano=<wav> ...

Polyphonic: several notes at once (chords, arpeggios). The song's tuning is taken out first: the
audio is read as if played at a slightly different rate, so a song tuned +30 cents comes out on
the right semitones; the note times are scaled back. Writes
{"transcriber": "...", "stems": {"piano": [{"start", "end", "midi", "velocity"}, ...]}}.
"""
import argparse, json, logging, os, sys, tempfile, warnings

warnings.filterwarnings("ignore")
logging.disable(logging.WARNING)  # basic-pitch warns that TensorFlow is missing: it runs ONNX

import numpy as np
import soundfile as sf

# frequency range per stem (Hz): what the instrument can play, so bleed outside it is not transcribed
RANGES = {"bass": (30.0, 500.0), "guitar": (75.0, 1600.0), "piano": (27.0, 4200.0), "other": (40.0, 4200.0)}
MIN_VELOCITY = 0.25   # quieter notes are mostly bleed and reverb
MIN_SECONDS = 0.06


def transcribe(path, stem, tuning_cents, model):
    from basic_pitch.inference import predict
    audio, sr = sf.read(path, dtype="float32", always_2d=True)
    mono = audio.mean(1)
    if np.abs(mono).max() < 1e-4:
        return []
    # take the tuning out: the same samples at rate sr * 2^(-c/1200) sound c cents lower
    rate = sr * 2 ** (-tuning_cents / 1200)
    with tempfile.NamedTemporaryFile(suffix=".wav", delete=False) as f:
        temp = f.name
    try:
        sf.write(temp, mono, int(round(rate)))
        low, high = RANGES.get(stem, (30.0, 4200.0))
        _, _, notes = predict(temp, model, minimum_frequency=low, maximum_frequency=high)
    finally:
        os.remove(temp)
    scale = round(rate) / sr  # back to the song's own time
    out = []
    for start, end, pitch, velocity, *_ in sorted(notes, key=lambda n: (n[0], n[2])):
        start, end = float(start) * scale, float(end) * scale
        if float(velocity) < MIN_VELOCITY or end - start < MIN_SECONDS:
            continue
        out.append({"start": round(start, 3), "end": round(end, 3), "midi": int(pitch), "velocity": round(float(velocity), 2)})
    return out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("out")
    ap.add_argument("--tuning-cents", type=float, default=0.0)
    ap.add_argument("--stem", action="append", default=[], help="name=path")
    a = ap.parse_args()
    from basic_pitch import ICASSP_2022_MODEL_PATH
    from basic_pitch.inference import Model
    model = Model(ICASSP_2022_MODEL_PATH)
    result = {"transcriber": "basic-pitch (ICASSP 2022)", "stems": {}}
    for item in a.stem:
        name, path = item.split("=", 1)
        result["stems"][name] = transcribe(path, name, a.tuning_cents, model)
        print(f"{name}: {len(result['stems'][name])} notes", file=sys.stderr, flush=True)
    with open(a.out, "w", encoding="utf-8") as f:
        json.dump(result, f)


if __name__ == "__main__":
    main()
