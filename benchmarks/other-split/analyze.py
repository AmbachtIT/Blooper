"""Reads results.jsonl and answers two questions:

1. Which method recovers which part best (true SI-SDR improvement, dB; the oracle is the ceiling)?
2. Can reference-free features pick the best track per clip and part? Trained and tested
   leave-one-song-out; compared with always taking the single best (method, output) and with the
   best pick in hindsight.

    python analyze.py <results.jsonl>
"""
import json, sys
from collections import defaultdict

import numpy as np
from scipy.stats import spearmanr
from sklearn.ensemble import HistGradientBoostingRegressor
from sklearn.linear_model import Ridge
from sklearn.preprocessing import StandardScaler

sys.path.insert(0, __file__.rsplit("\\", 1)[0] if "\\" in __file__ else ".")
from metrics import FEATURES

rows = [json.loads(l) for l in open(sys.argv[1], encoding="utf-8")]
clips = sorted({r["clip"] for r in rows})
methods = sorted({r["method"] for r in rows}, key=lambda m: (m == "oracle", m == "mix", m))
parts = ["pad", "attack", "melody"]

print("1. Best output per part, mean SI-SDR improvement in dB (clips with that part; reuse of an output allowed)\n")
print(f"{'method':14s}" + "".join(f"{p:>9s}" for p in parts) + "   seconds")
best = defaultdict(dict)
for m in methods:
    line = f"{m:14s}"
    for p in parts:
        vals = []
        for c in clips:
            rs = [r for r in rows if r["clip"] == c and r["method"] == m and p in r["sdri"]]
            if rs:
                vals.append(max(r["sdri"][p] for r in rs))
                best[(c, p)][m] = vals[-1]
        line += f"{np.mean(vals):9.2f}" if vals else f"{'':9s}"
    secs = [r["seconds"] for r in rows if r["method"] == m]
    print(line + f"   {np.mean(secs):6.1f}")

print("\n   how often each method is the best (not counting oracle):")
for p in parts:
    wins = defaultdict(int)
    for (c, q), d in best.items():
        if q == p:
            d2 = {k: v for k, v in d.items() if k not in ("oracle",)}
            wins[max(d2, key=d2.get)] += 1
    print(f"   {p:8s} " + ", ".join(f"{k} {v}" for k, v in sorted(wins.items(), key=lambda x: -x[1])))


def matrix(cands, all_rows):
    """Each track's features minus those of the section's unsplit `other` (the mix candidate):
    what splitting changed. Leaving it alone is then exactly zero, and a song's own character
    (busy, noisy, wide) cancels out."""
    mix = {r["clip"]: r["features"] for r in all_rows if r["method"] == "mix"}
    return np.array([[r["features"][f] - (0 if f in ("share", "leak") else mix[r["clip"]][f]) for f in FEATURES] for r in cands])


print("\n2. Picking the best track per clip without the true parts (leave-one-song-out)\n")
for p in parts:
    cands = [r for r in rows if r["method"] != "oracle" and p in r["sdri"]]
    if not cands:
        continue
    y = np.array([r["sdri"][p] for r in cands])
    X = matrix(cands, rows)
    songs = np.array([r["song"] for r in cands])
    cl = np.array([r["clip"] for r in cands])
    keys = np.array([f"{r['method']}/{r['output']}" for r in cands])

    print(f"   {p}: {len(set(cl))} clips, {len(cands)} candidate tracks")
    corr = [(f, spearmanr(X[:, i], y).statistic) for i, f in enumerate(FEATURES)]
    print("     feature vs true quality (Spearman): " + ", ".join(f"{f} {r:+.2f}" for f, r in sorted(corr, key=lambda x: -abs(x[1]))))

    for model_name, make in [("ridge", lambda: Ridge(alpha=3.0, fit_intercept=False)), ("boosted trees", lambda: HistGradientBoostingRegressor(max_depth=3, max_iter=150, learning_rate=0.05))]:
        picked, fixed, hindsight, within = [], [], [], []
        for song in sorted(set(songs)):
            train, test = songs != song, songs == song
            scaler = StandardScaler(with_mean=False).fit(X[train])
            model = make().fit(scaler.transform(X[train]), y[train])
            pred = model.predict(scaler.transform(X[test]))
            # the single best (method, output) on the training songs
            means = defaultdict(list)
            for k, v in zip(keys[train], y[train]):
                means[k].append(v)
            fixed_key = max(means, key=lambda k: np.mean(means[k]))
            for c in sorted(set(cl[test])):
                i = np.flatnonzero(cl[test] == c)
                yt, pt, kt = y[test][i], pred[i], keys[test][i]
                picked.append(yt[np.argmax(pt)])
                hindsight.append(yt.max())
                fixed.append(yt[kt == fixed_key][0] if np.any(kt == fixed_key) else 0.0)
                if len(i) > 2:
                    within.append(spearmanr(pt, yt).statistic)
        print(f"     {model_name:14s} picked {np.mean(picked):5.2f} dB | always the best single method {np.mean(fixed):5.2f} dB"
              f" ({fixed_key}) | best in hindsight {np.mean(hindsight):5.2f} dB | ranking within a clip rho {np.nanmean(within):+.2f}"
              f" | picks worse than doing nothing {np.mean(np.array(picked) < 0):.0%}")
    print()

# ---------------------------------------------------------------- notes as the measure
if any("notef1" in r for r in rows):
    print("3. Notes transcribed from the best track per part (note F1: onset within 50 ms, pad 150 ms; pitch within half a semitone)\n")
    print(f"{'method':14s}" + "".join(f"{p:>9s}" for p in parts))
    for m in methods:
        line = f"{m:14s}"
        for p in parts:
            vals = []
            for c in clips:
                rs = [r for r in rows if r["clip"] == c and r["method"] == m and p in r.get("notef1", {}) and r["notef1"][p] == r["notef1"][p]]
                if rs:
                    vals.append(max(r["notef1"][p] for r in rs))
            line += f"{np.mean(vals):9.3f}" if vals else f"{'':9s}"
        print(line)
    print("\n   the automatic pick (by predicted SI-SDR, as in 2) measured in note F1:")
    for p in parts:
        cands = [r for r in rows if r["method"] != "oracle" and p in r["sdri"] and "notef1" in r]
        if not cands:
            continue
        X = matrix(cands, rows)
        y = np.array([r["sdri"][p] for r in cands])
        f1 = np.array([r["notef1"][p] for r in cands])
        songs = np.array([r["song"] for r in cands]); cl = np.array([r["clip"] for r in cands])
        meth = np.array([r["method"] for r in cands])
        picked, unsplit, best = [], [], []
        for song in sorted(set(songs)):
            train, test = songs != song, songs == song
            scaler = StandardScaler(with_mean=False).fit(X[train])
            model = HistGradientBoostingRegressor(max_depth=3, max_iter=150, learning_rate=0.05).fit(scaler.transform(X[train]), y[train])
            pred = model.predict(scaler.transform(X[test]))
            for c in sorted(set(cl[test])):
                i = np.flatnonzero(cl[test] == c)
                picked.append(f1[test][i][np.argmax(pred[i])])
                unsplit.append(f1[test][i][meth[test][i] == "mix"][0])
                best.append(np.nanmax(f1[test][i]))
        print(f"   {p:8s} unsplit {np.nanmean(unsplit):.3f} | picked {np.nanmean(picked):.3f} | best track in hindsight {np.nanmean(best):.3f}")
