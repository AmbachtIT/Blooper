"""Builds the other-split test set: SoundFont renders over real songs' chord grids.

For each picked library song and section: a pad (sustained chord tones), a sharp-attack part
(arpeggios, stabs or comping) and, in half the clips, a second melody, each rendered on its own
(ground truth) and mixed. The chords, beats and key come from the song's analysis.json, so the
parts move like real songs do.

    python make_set.py <library output folder> <set folder> [--songs 20] [--seed 1]
"""
import argparse, json, os, random, re, subprocess, sys
from datetime import timedelta
from pathlib import Path

import numpy as np
import soundfile as sf

HERE = Path(__file__).resolve().parent
FONT = Path(os.environ.get("BLOOPER_HOME", Path.home() / ".blooper")) / "vendor/soundfonts/GeneralUser-GS/GeneralUser-GS.sf2"
SR = 44100
MAX_SECONDS = 24.0

NOTES = {"C": 0, "D": 2, "E": 4, "F": 5, "G": 7, "A": 9, "B": 11}
QUALITIES = {  # intervals above the root
    "": [0, 4, 7], "m": [0, 3, 7], "7": [0, 4, 7, 10], "maj7": [0, 4, 7, 11], "m7": [0, 3, 7, 10],
    "sus2": [0, 2, 7], "sus4": [0, 5, 7], "dim": [0, 3, 6], "aug": [0, 4, 8], "5": [0, 7],
}
MAJOR = [0, 2, 4, 5, 7, 9, 11]
MINOR = [0, 2, 3, 5, 7, 8, 10]

PADS = {"Strings": 48, "Slow Strings": 49, "Synth Strings": 50, "Choir Aahs": 52, "New Age Pad": 88,
        "Warm Pad": 89, "Polysynth": 90, "Space Voice": 91, "Halo Pad": 94, "Sweep Pad": 95,
        "Drawbar Organ": 16, "Percussive Organ": 17, "Rock Organ": 18, "Church Organ": 19}
ATTACKS = {"Piano": 0, "Bright Piano": 1, "Electric Piano": 4, "FM Piano": 5, "Harpsichord": 6,
           "Clavinet": 7, "Vibraphone": 11, "Marimba": 12, "Nylon Guitar": 24, "Steel Guitar": 25,
           "Jazz Guitar": 26, "Clean Guitar": 27, "Pizzicato": 45, "Harp": 46, "Banjo": 105, "Kalimba": 108}
LEADS = {"Violin": 40, "Trumpet": 56, "Alto Sax": 65, "Oboe": 68, "Clarinet": 71, "Flute": 73,
         "Square Lead": 80, "Saw Lead": 81}


def seconds(t):  # "00:01:00.7800000"
    h, m, s = t.split(":")
    return int(h) * 3600 + int(m) * 60 + float(s)


def parse_chord(label):
    """Pitch classes of a chord label ("D", "Gm7", "D²/F#"), or None for no chord."""
    label = re.sub(r"[¹²³]", "", label).split("/")[0]
    m = re.match(r"^([A-G])([#b]?)(.*)$", label)
    if not m:
        return None
    root = (NOTES[m.group(1)] + {"#": 1, "b": -1, "": 0}[m.group(2)]) % 12
    intervals = QUALITIES.get(m.group(3))
    return None if intervals is None else [(root + i) % 12 for i in intervals], root


def voice(pcs, low, high, previous=None):
    """The chord's tones in [low, high], one of each, closest to the previous voicing."""
    best, best_cost = None, None
    for base in range(low, high - 11):
        notes = sorted(base + ((pc - base) % 12) for pc in pcs)
        if notes[-1] > high:
            continue
        cost = 0 if previous is None else sum(min(abs(n - p) for p in previous) for n in notes)
        cost += abs(np.mean(notes) - (low + high) / 2) * 0.3
        if best_cost is None or cost < best_cost:
            best, best_cost = notes, cost
    return best


def make_clip(chapter, scale, rng, with_melody):
    start, end = seconds(chapter["Start"]), seconds(chapter["End"])
    length = min(end - start, MAX_SECONDS)
    beats = [seconds(b) - start for m in chapter["Measures"] for b in m["Beats"]]
    beats = [b for b in beats if 0 <= b < length]
    chords = []
    for c in chapter["Chords"]:
        parsed = parse_chord(c["Label"])
        s, e = max(seconds(c["Start"]) - start, 0), min(seconds(c["End"]) - start, length)
        if parsed and e - s > 0.2:
            chords.append((s, e, *parsed))
    if len(chords) < 2 or len(beats) < 8:
        return None
    beat = float(np.median(np.diff(beats)))

    def chord_at(t):
        for s, e, pcs, root in chords:
            if s <= t < e:
                return pcs, root
        return None

    # pad: one voicing per chord, held (slightly overlapping, as a player would)
    pad, previous = [], None
    for s, e, pcs, root in chords:
        notes = voice(pcs, 52, 74, previous)
        previous = notes
        vel = int(rng.integers(60, 90))
        pad += [{"t": s, "dur": e - s + 0.05, "key": k, "vel": vel} for k in notes]

    # sharp attack: arpeggio, stabs or syncopated comping, on the beat grid
    style = rng.choice(["arpeggio", "stabs", "comp"])
    grid = []
    for i, b in enumerate(beats):
        grid.append(b)
        if style != "stabs":
            grid.append(b + beat / 2)
        if style == "comp" and rng.random() < 0.3:
            grid.append(b + beat * 0.75)
    attack, step = [], 0
    for t in sorted(grid):
        chord = chord_at(t)
        if chord is None or t >= length:
            continue
        pcs, root = chord
        if style == "arpeggio":
            tones = voice(pcs, 60, 84) or []
            tones = tones + [tones[0] + 12] if tones else tones
            key = tones[step % len(tones)] if tones else None
            step += 1
            if key:
                attack.append({"t": t, "dur": beat * 0.5, "key": key, "vel": int(rng.integers(70, 110))})
        else:
            if style == "comp" and rng.random() < 0.25:
                continue  # rests make comping
            dur = beat * (0.9 if style == "stabs" else 0.35)
            for k in voice(pcs, 57, 79) or []:
                attack.append({"t": t, "dur": dur, "key": k, "vel": int(rng.integers(75, 115))})

    parts = {"pad": (rng.choice(list(PADS.items())), pad), "attack": (rng.choice(list(ATTACKS.items())), attack)}

    if with_melody:
        tonic = NOTES[scale["Tonic"][0]] + (1 if "#" in scale["Tonic"] else -1 if "b" in scale["Tonic"][1:] else 0)
        steps = MAJOR if scale["Mode"] == "major" else MINOR
        pitches = [p for p in range(64, 90) if (p - tonic) % 12 in steps]
        melody, t, key = [], beats[0], int(rng.choice(pitches))
        while t < length - beat:
            dur = beat * float(rng.choice([1, 1, 2, 1.5, 0.5]))
            chord = chord_at(t)
            on_strong = any(abs(t - b) < 0.05 for b in beats[::2])
            if chord and on_strong:  # chord tones on strong beats, near the last note
                choices = [p for p in pitches if p % 12 in chord[0]]
            else:  # steps in the scale
                choices = [p for p in pitches if 0 < abs(p - key) <= 4]
            key = min(choices, key=lambda p: abs(p - key) + rng.random() * 3) if choices else key
            if rng.random() > 0.12:  # breaths
                melody.append({"t": t, "dur": dur * 0.95, "key": key, "vel": int(rng.integers(80, 110))})
            t += dur
        parts["melody"] = (rng.choice(list(LEADS.items())), melody)

    spec = {"sampleRate": SR, "seconds": length, "parts": []}
    meta = {}
    # where parts sit: often in the middle, sometimes on the same side; pads often wide (a stereo patch)
    for name, ((instrument, program), notes) in parts.items():
        pan = 64 if rng.random() < 0.4 else int(rng.choice([24, 40, 88, 104]))
        wide = name == "pad" and rng.random() < 0.5
        volume = int(rng.integers(85, 115))
        if wide:  # left and right copies, one 12 ms later with a little detune: the usual stereo pad
            spec["parts"].append({"name": name, "bank": 0, "program": int(program), "pan": 0, "volume": volume,
                                  "notes": notes})
            spec["parts"].append({"name": name + "~R", "bank": 0, "program": int(program), "pan": 127, "volume": volume,
                                  "notes": [{**x, "t": x["t"] + 0.012} for x in notes], "tune": 8})
        else:
            spec["parts"].append({"name": name, "bank": 0, "program": int(program), "pan": pan, "volume": volume, "notes": notes})
        meta[name] = {"instrument": instrument, "notes": len(notes), "pan": "wide" if wide else pan}
    meta["style"] = str(style)
    return spec, meta, length, chords


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("library")
    ap.add_argument("out")
    ap.add_argument("--songs", type=int, default=20)
    ap.add_argument("--seed", type=int, default=1)
    args = ap.parse_args()
    rng = np.random.default_rng(args.seed)
    catalog = json.load(open(Path(args.library) / "catalog.json", encoding="utf-8"))
    songs = [e for e in catalog if e["Status"] == "ok"]
    rng.shuffle(songs)
    out = Path(args.out)
    out.mkdir(parents=True, exist_ok=True)
    index, used = [], 0
    for entry in songs:
        if used >= args.songs:
            break
        analysis = Path(args.library) / entry["OutputFolder"] / "analysis.json"
        if not analysis.exists():
            continue
        a = json.load(open(analysis, encoding="utf-8"))
        if a.get("FreeTime") or not a.get("Scales"):
            continue
        scale = a["Scales"][0]["Scale"]
        chapters = [c for c in a["Chapters"] if len({x["Label"] for x in c["Chords"]}) >= 2 and seconds(c["End"]) - seconds(c["Start"]) >= 10]
        if len(chapters) < 2:
            continue
        picks = [chapters[i] for i in sorted(rng.choice(len(chapters), 2, replace=False))]
        made = 0
        for c in picks:
            clip = make_clip(c, scale, rng, with_melody=bool(len(index) % 2))
            if clip is None:
                continue
            spec, meta, length, chords = clip
            name = f"{len(index):02d}"
            folder = out / name
            folder.mkdir(exist_ok=True)
            (folder / "parts.json").write_text(json.dumps(spec), encoding="utf-8")
            subprocess.run(["dotnet", "run", str(HERE / "render.cs"), "--", str(FONT), str(folder / "parts.json"), str(folder)],
                           check=True, capture_output=True)
            for p in spec["parts"]:
                if p["name"].endswith("~R"):  # the right copy of a wide part belongs to it
                    base = p["name"][:-2]
                    y1, _ = sf.read(folder / f"{base}.wav", dtype="float32")
                    y2, _ = sf.read(folder / f"{p['name']}.wav", dtype="float32")
                    sf.write(folder / f"{base}.wav", y1 + y2, SR, subtype="FLOAT")
                    (folder / f"{p['name']}.wav").unlink()
            spec["parts"] = [p for p in spec["parts"] if not p["name"].endswith("~R")]
            mix = None
            for p in spec["parts"]:
                y, _ = sf.read(folder / f"{p['name']}.wav", dtype="float32")
                mix = y if mix is None else mix + y
            peak = float(np.abs(mix).max())
            scale_by = 0.8 / peak if peak > 0 else 1.0
            for p in spec["parts"]:  # parts and mix share one gain, so they still sum to the mix
                y, _ = sf.read(folder / f"{p['name']}.wav", dtype="float32")
                sf.write(folder / f"{p['name']}.wav", y * scale_by, SR, subtype="FLOAT")
            sf.write(folder / "mix.wav", mix * scale_by, SR, subtype="FLOAT")
            index.append({"clip": name, "song": f"{entry['Artist']} - {entry['Title']}", "section": c["Label"],
                          "seconds": round(length, 1), "parts": [p["name"] for p in spec["parts"]], **meta,
                          "chords": [[round(s, 3), round(e, 3), pcs] for s, e, pcs, _ in chords],
                          "key": scale})
            made += 1
            print(f"{name}: {entry['Artist']} - {entry['Title']} [{c['Label']}] {length:.0f} s, " +
                  ", ".join(f"{k}={v['instrument']}" for k, v in meta.items() if isinstance(v, dict)) + f" ({meta['style']})", flush=True)
        used += made > 0
    (out / "index.json").write_text(json.dumps(index, indent=1), encoding="utf-8")
    print(f"{len(index)} clips in {out}")


if __name__ == "__main__":
    main()
