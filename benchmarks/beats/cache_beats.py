"""Run beat_this (same settings as src/Blooper.Analyzer/scripts/beats.py) over every analyzed
song and cache the raw output: <cache>/<md5>.json (beats, downbeats) and <md5>.npz (frame logits).
Usage: cache_beats.py <catalog.json> <library dir> <cache dir>  (see README.md)"""
import json, os, subprocess, sys, time
import numpy as np
import torch
from beat_this.inference import Audio2Beats, Audio2Frames

catalog, library, cache = sys.argv[1:4]
os.makedirs(cache, exist_ok=True)
entries = [e for e in json.load(open(catalog, encoding="utf-8")) if e["Status"] == "ok"]
device = "cuda" if torch.cuda.is_available() else "cpu"
tracker = Audio2Beats(checkpoint_path="final0", device=device, dbn=False)
SR = 22050
FPS = 50


def strengths(logits, times):
    """beat_this's probability at each beat (as beats.py writes it)."""
    probs = torch.sigmoid(logits.float()).cpu().numpy().ravel()
    return [float(probs[max(0, int(round(t * FPS)) - 1): int(round(t * FPS)) + 2].max()) for t in times]

def decode(path):
    out = subprocess.run(["ffmpeg", "-v", "error", "-i", path, "-f", "f32le", "-ac", "1", "-ar", str(SR), "-"],
                         capture_output=True, check=True).stdout
    return np.frombuffer(out, dtype=np.float32)

done = 0
t0 = time.time()
for e in entries:
    md5 = e["Md5"]
    jp = os.path.join(cache, md5 + ".json")
    if os.path.exists(jp):
        continue
    src = os.path.join(library, e["FileName"])
    try:
        audio = decode(src)
        bl, dl = Audio2Frames.__call__(tracker, audio, SR)
        beats, downbeats = tracker.frames2beats(bl, dl)
        np.savez_compressed(os.path.join(cache, md5 + ".npz"),
                            beat=bl.float().cpu().numpy().astype(np.float16),
                            downbeat=dl.float().cpu().numpy().astype(np.float16))
        with open(jp, "w", encoding="utf-8") as f:
            json.dump({"file": e["FileName"], "folder": e["OutputFolder"], "duration": e["LengthSeconds"],
                       "beats": [float(b) for b in beats], "downbeats": [float(d) for d in downbeats],
                       "beat_strengths": strengths(bl, beats)}, f)
        done += 1
    except Exception as ex:
        print(f"FAILED {e['FileName']}: {ex}", flush=True)
    if done % 25 == 0 and done:
        print(f"{done} done, {time.time() - t0:.0f} s", flush=True)
print(f"finished: {done} new, {time.time() - t0:.0f} s", flush=True)
