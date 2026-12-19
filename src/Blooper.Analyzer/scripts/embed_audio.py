"""Audio embeddings with CLAP (LAION, Apache-2.0), to compare how things sound.

Input JSON: {"model": "laion/clap-htsat-unfused",
             "items": [{"id": "...", "path": "x.wav", "start": s, "end": s}, ...]}
(start/end optional, seconds; CLAP hears at most 10 s). Output JSON:
{"model": "...", "device": "...", "embeddings": {"id": [floats, unit length], ...}}.
"""

import argparse
import json
import sys

import librosa
import numpy as np
import torch
from transformers import ClapModel, ClapProcessor

SR = 48000  # CLAP's sample rate
MAX_SECONDS = 10.0


def load(item):
    start = float(item.get("start") or 0.0)
    end = item.get("end")
    duration = None if end is None else max(0.1, min(float(end) - start, MAX_SECONDS))
    audio, _ = librosa.load(item["path"], sr=SR, mono=True, offset=start, duration=duration or MAX_SECONDS)
    peak = float(np.abs(audio).max()) if len(audio) else 0.0
    return audio / peak * 0.9 if peak > 0 else audio  # level does not say how it sounds


def main(argv):
    parser = argparse.ArgumentParser(description="CLAP audio embeddings.")
    parser.add_argument("job")
    parser.add_argument("output")
    parser.add_argument("--batch", type=int, default=16)
    args = parser.parse_args(argv)

    with open(args.job, encoding="utf-8") as f:
        job = json.load(f)
    name = job.get("model", "laion/clap-htsat-unfused")
    device = "cuda" if torch.cuda.is_available() else "cpu"
    model = ClapModel.from_pretrained(name).to(device).eval()
    processor = ClapProcessor.from_pretrained(name)

    items = job["items"]
    out = {}
    for i in range(0, len(items), args.batch):
        batch = items[i:i + args.batch]
        audios = [load(item) for item in batch]
        inputs = processor(audio=audios, sampling_rate=SR, return_tensors="pt", padding=True)
        inputs = {k: v.to(device) for k, v in inputs.items()}
        with torch.no_grad():
            emb = model.get_audio_features(**inputs)
        if not isinstance(emb, torch.Tensor):  # newer transformers return an output object
            emb = getattr(emb, "pooler_output", None) if getattr(emb, "pooler_output", None) is not None else emb[0]
        emb = torch.nn.functional.normalize(emb.float(), dim=-1).cpu().numpy()
        for item, vector in zip(batch, emb):
            out[item["id"]] = [round(float(v), 6) for v in vector]

    with open(args.output, "w", encoding="utf-8") as f:
        json.dump({"model": name, "device": device, "embeddings": out}, f)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
