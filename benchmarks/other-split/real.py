"""Runs the methods on real `other` stems and writes the automatic picks for listening.

The pickers (one per part: pad, attack, melody) are trained on the rendered test set's results.
For each song's two sections with the loudest `other` (at most 24 s each), every method runs;
the best-predicted track per part, and the runner-up, are written next to the original slice.

    python real.py <results.jsonl> <library output folder> <listen folder> "<Artist> - <Title>" ...
"""
import json, re, sys
from pathlib import Path

import numpy as np
import soundfile as sf
from sklearn.ensemble import HistGradientBoostingRegressor
from sklearn.linear_model import Ridge
from sklearn.preprocessing import StandardScaler

sys.path.insert(0, str(Path(__file__).resolve().parent))
import methods as M
import metrics as X
from run import scale_pcs
from make_set import parse_chord, seconds

MAX_SECONDS = 24.0
MODELS = {"pad": lambda: HistGradientBoostingRegressor(max_depth=3, max_iter=150, learning_rate=0.05),
          "attack": lambda: Ridge(alpha=3.0, fit_intercept=False),
          "melody": lambda: HistGradientBoostingRegressor(max_depth=3, max_iter=150, learning_rate=0.05)}


def design(feats_list, mix_feats):
    """Features minus those of the unsplit `other` (see analyze.py)."""
    return np.array([[f[k] - (0 if k in ("share", "leak") else mix_feats[k]) for k in X.FEATURES] for f in feats_list])


def train(results):
    rows = [json.loads(l) for l in open(results, encoding="utf-8")]
    pickers = {}
    for part, make in MODELS.items():
        cands = [r for r in rows if r["method"] != "oracle" and part in r["sdri"]]
        mix = {r["clip"]: r["features"] for r in rows if r["method"] == "mix"}
        Xt = np.array([design([r["features"]], mix[r["clip"]])[0] for r in cands])
        y = np.array([r["sdri"][part] for r in cands])
        scaler = StandardScaler(with_mean=False).fit(Xt)
        pickers[part] = (scaler, make().fit(scaler.transform(Xt), y))
    return pickers


def main():
    results, library, listen, songs = sys.argv[1], Path(sys.argv[2]), Path(sys.argv[3]), sys.argv[4:]
    pickers = train(results)
    catalog = json.load(open(library / "catalog.json", encoding="utf-8"))
    names = [m for m in M.METHODS if m != "oracle"]
    summary = []
    for song in songs:
        entry = next(e for e in catalog if e["Status"] == "ok" and f"{e['Artist']} - {e['Title']}" == song)
        folder = library / entry["OutputFolder"]
        a = json.load(open(folder / "analysis.json", encoding="utf-8"))
        other, sr = sf.read(folder / "stems" / "other.wav", dtype="float32", always_2d=True)
        other = other.T
        level = {c["Index"]: next((t["LevelDb"] for t in c["Tracks"] if t["Stem"] == "other"), -99) for c in a["Chapters"]}
        chapters = sorted(a["Chapters"], key=lambda c: -level[c["Index"]])[:2]
        scale = a["Scales"][0]["Scale"]
        for ch in sorted(chapters, key=lambda c: c["Index"]):
            start = seconds(ch["Start"])
            length = min(seconds(ch["End"]) - start, MAX_SECONDS)
            y = other[:, int(start * sr): int((start + length) * sr)]
            chords = []
            for c in ch["Chords"]:
                parsed = parse_chord(c["Label"])
                s, e = max(seconds(c["Start"]) - start, 0), min(seconds(c["End"]) - start, length)
                if parsed and e > s:
                    chords.append((s, e, parsed[0]))
            ctx = {"chords": chords, "scale_pcs": scale_pcs(scale), "tuning": a.get("TuningCents") or 0.0}
            tracks = {("mix", "mix"): y}
            for m in names:
                for out_name, out in M.METHODS[m](y, sr, ctx).items():
                    tracks[(m, out_name)] = out
            keys = list(tracks)
            feats = [X.features(tracks[k], y, sr, chords) for k in keys]
            Xr = design(feats, feats[0])  # keys[0] is the unsplit mix
            label = ch.get("Name") or ch["Label"]
            out_dir = listen / re.sub(r'[<>:"/\\|?*]', "_", song) / f"{ch['Index']:02d} {label}"
            out_dir.mkdir(parents=True, exist_ok=True)
            sf.write(out_dir / "0 original other.wav", y.T, sr)
            line = {"song": song, "section": f"{ch['Index']} {label}", "picks": {}}
            for part, (scaler, model) in pickers.items():
                pred = model.predict(scaler.transform(Xr))
                order = np.argsort(-pred)
                line["picks"][part] = [(f"{keys[i][0]}/{keys[i][1]}", round(float(pred[i]), 1)) for i in order[:3]]
                for rank, i in enumerate(order[:2], 1):
                    m, o = keys[i]
                    if m == "mix":
                        continue
                    sf.write(out_dir / f"{part} {rank} - {m} {o} (predicted {pred[i]:+.1f} dB).wav", tracks[keys[i]].T, sr)
            summary.append(line)
            print(json.dumps(line), flush=True)
    (listen / "picks.json").write_text(json.dumps(summary, indent=1), encoding="utf-8")


if __name__ == "__main__":
    main()
