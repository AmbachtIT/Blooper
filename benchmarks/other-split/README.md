# Splitting the `other` stem (experiment)

Can the `other` stem be split further (a sustained pad, a sharp-attack instrument such as piano,
guitar, harp or mallets, and sometimes a second melody), and can the cleanest result be picked
automatically per section, without reference stems?

## Files

- `render.cs`: renders note parts with the SoundFont (MeltySynth), one WAV per part.
- `make_set.py`: the test set. For 20 library songs, two sections each (at most 24 s): a pad
  (voice-led chord tones), a sharp-attack part (arpeggio, stabs or comping) and, in half the
  clips, a second melody (chord tones on strong beats, scale steps between), over the song's real
  chords, beats and key. Random instruments, levels and positions: 40% in the centre, half the pads
  wide (left/right copies, 12 ms apart, slightly detuned).
- `methods.py`: the candidate methods (all soft masks, so their outputs sum to the input):
  `hpss` (two variants plus a 3-way with residual), `stereo2`/`stereo3` (bins clustered by
  left/right position), `repet` (repeating background vs. the rest), `notes` / `notes-free`
  (NMF with harmonic templates, with/without the chord prior; per pitch split into held and struck,
  held split into pad (follows the chords) and melody), and `oracle` (ideal ratio masks: the ceiling).
- `metrics.py`: SI-SDR, and reference-free features per track: level share, leakage (bins loud in
  this track and in the rest), spectral flux, energy right after onsets, flatness, isolated
  specks, timbre spread, fit to the chords, sustain.
- `run.py`: every method on every clip, scores per track (`results.jsonl`).
- `analyze.py`: which method wins where, and whether the features pick the best track per clip
  (leave-one-song-out).
- `real.py`: the methods on real `other` stems, with the picks written out for listening.

    python make_set.py D:/Data/Songs-Analyzed D:/Data/bench-other --songs 20
    python run.py D:/Data/bench-other
    python analyze.py D:/Data/bench-other/results.jsonl
    python real.py D:/Data/bench-other/results.jsonl D:/Data/Songs-Analyzed D:/Data/other-split-listen "Kula Shaker - Hush" ...

## Results (2026-12-20, 39 clips, mean SI-SDR improvement in dB)

Best output per part:

| method | pad | attack | melody | s per clip* |
|---|---|---|---|---|
| stereo2 | 3.4 | 3.5 | 6.0 | 5 |
| stereo3 | 3.4 | 2.8 | 5.6 | 6 |
| notes (chord prior) | 1.5 | 1.2 | 0.1 | 97 |
| notes-free | 1.4 | 1.0 | 0.7 | 93 |
| hpss-wide-m2 | 0.6 | 0.1 | 0.5 | 16 |
| hpss, hpss-wide | ≤ 0.2 | ≤ 0.1 | ≤ 0.3 | 12-15 |
| repet | -0.1 | 0.0 | -0.5 | 20 |
| oracle (ceiling) | 12.3 | 10.8 | 16.5 | |

\* on a busy CPU (the library batch was running).

- Pad and sharp-attack parts are both harmonic, so HPSS barely separates them; stereo position does
  most of the work. Real `other` stems have about the same stereo spread as the test mixes (0.36
  vs 0.31; some songs are near mono, where stereo cannot help).
- No single (method, output) is good on average: "stereo, left cluster" is the pad in one clip and the
  piano in the next. That is what the automatic pick is for.

Automatic pick per clip (features as change against the unsplit stem, leave-one-song-out):

| part | picked | best fixed choice | best in hindsight | picks worse than leaving it |
|---|---|---|---|---|
| pad | 2.0 (trees) | 0.0 | 5.9 | 26% |
| attack | 3.1 (ridge) | 0.4 | 5.3 | 13% |
| melody | 5.2 (trees) | 0.5 | 7.9 | 11% |

Notes transcribed from the tracks (basic-pitch; note F1, onset within 50 ms, pad 150 ms, pitch within
half a semitone), the measure of whether a split helps playing along:

| part | unsplit `other` | automatic pick | best track in hindsight | ideal masks |
|---|---|---|---|---|
| second melody | 0.19 | 0.34 | 0.45 | 0.87 |
| sharp attack | 0.54 | 0.62 | 0.70 | 0.86 |
| pad | 0.14 | 0.19 | 0.33 | 0.24 |

Splitting nearly doubles the melody notes found (stereo3's best track alone: 0.43). Pads say little:
basic-pitch transcribes slowly swelling pads poorly even when they are alone.

Features judged against the unsplit stem matter: with absolute values, the pickers trained on the
renders extrapolated on real stems (they predicted gains for leaving the stem alone).

## Caveats

- SoundFont renders are cleaner than real stems: no separation artifacts, no effects beyond the
  synth's reverb and chorus, point-like positions apart from the wide pads.
- The picks on real songs are unverified: listening decides.
