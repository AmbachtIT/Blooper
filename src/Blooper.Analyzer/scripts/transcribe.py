"""Lyrics transcription of the vocal stem via OpenAI Whisper, with word timestamps.

Whisper is prone to hallucinating text in silence and music, so:
  - it runs on the separated vocal stem, not the mix;
  - condition_on_previous_text is off (stops runaway repetition);
  - hallucination_silence_threshold skips silent stretches;
  - words where the vocal stem is near-silent are dropped afterwards.

Writes JSON: {"model", "language", "segments": [{"start", "end", "text",
"words": [{"word", "start", "end", "probability"}]}], "dropped_words": [...]}. An instrumental (no vocal
energy at all) gives an empty segment list without running the model.
"""

import argparse
import json
import os
import sys

import numpy as np
import soundfile as sf

# A word counts as sung only if the vocal stem over its span is within this many dB
# of the stem's loud passages (95th percentile of 50 ms RMS frames).
WORD_SILENCE_DB = 35.0
# Whole stem below this (dBFS, 95th percentile) = no vocals in the song.
INSTRUMENTAL_DBFS = -50.0
FRAME_SECONDS = 0.05


def vocal_rms_db(path):
    audio, sr = sf.read(path, dtype="float32", always_2d=True)
    mono = audio.mean(axis=1)
    hop = int(sr * FRAME_SECONDS)
    n = len(mono) // hop
    frames = mono[: n * hop].reshape(n, hop)
    rms = np.sqrt((frames ** 2).mean(axis=1) + 1e-12)
    return 20 * np.log10(rms), sr


def main(argv):
    parser = argparse.ArgumentParser(description="Transcribe lyrics from a vocal stem.")
    parser.add_argument("vocals", help="Vocal stem (WAV).")
    parser.add_argument("output", help="Output JSON path.")
    parser.add_argument("--model", default="turbo")
    parser.add_argument("--language", default=None, help="e.g. 'en'; default: auto-detect.")
    parser.add_argument("--model-dir", required=True)
    args = parser.parse_args(argv)

    db, _ = vocal_rms_db(args.vocals)
    loud = float(np.percentile(db, 95)) if len(db) else -120.0
    result = {"model": args.model, "language": args.language, "segments": [], "dropped_words": []}

    if loud >= INSTRUMENTAL_DBFS:
        import torch
        import whisper

        device = "cuda" if torch.cuda.is_available() else "cpu"
        model = whisper.load_model(args.model, device=device,
                                   download_root=os.path.join(args.model_dir, "whisper"))
        out = model.transcribe(
            args.vocals,
            language=args.language,
            word_timestamps=True,
            condition_on_previous_text=False,
            hallucination_silence_threshold=2.0,
            fp16=(device == "cuda"),
            verbose=None,
        )
        result["language"] = out.get("language")

        floor = loud - WORD_SILENCE_DB
        for seg in out["segments"]:
            words = []
            for w in seg.get("words", []):
                a = int(w["start"] / FRAME_SECONDS)
                b = max(a + 1, int(np.ceil(w["end"] / FRAME_SECONDS)))
                span = db[a:b]
                if len(span) == 0 or span.max() < floor:
                    result["dropped_words"].append({"word": w["word"].strip(), "start": float(w["start"])})
                    continue
                words.append({"word": w["word"].strip(), "start": float(w["start"]),
                              "end": float(w["end"]), "probability": float(w.get("probability", 0))})
            words = [w for w in words if w["word"]]
            if words:
                result["segments"].append({
                    "start": words[0]["start"], "end": words[-1]["end"],
                    "text": " ".join(w["word"] for w in words), "words": words,
                })

    with open(args.output, "w", encoding="utf-8") as f:
        json.dump(result, f, ensure_ascii=False)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
