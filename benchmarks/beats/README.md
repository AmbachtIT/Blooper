# Beat-grid benchmark

Measures the beat-grid repair (`MeasureDetector.BuildGrid`: beats and downbeats from beat_this
into bars) without analyzing songs again. beat_this's raw output is cached once per song; the
grid is rebuilt from it in seconds for every variant of the repair.

```bash
PY="$USERPROFILE/.blooper/pyenv/Scripts/python.exe"
# 1. raw beat_this output for every analyzed song (about 4 minutes on the GPU for 650 songs)
$PY cache_beats.py D:/Data/Songs-Analyzed/catalog.json D:/Data/Songs ~/.blooper/cache/beats-raw
# 2. grids with the current code
blooper grid ~/.blooper/cache/beats-raw --out <grids>
# 3. scores; compare_grids.py shows per song what got better or worse between two grid sets
$PY eval_grid.py ~/.blooper/cache/beats-raw <grids> [--list]
$PY compare_grids.py ~/.blooper/cache/beats-raw <grids A> <grids B> [--song <text>]
```

`cache_beats.py` runs beat_this with the settings of `src/Blooper.Analyzer/scripts/beats.py` and
stores `<md5>.json` (beats, downbeats) and `<md5>.npz` (the frame logits, for a decoder that
would use them).

`eval_grid.py` scores:

- **library** (no ground truth): the share of bars with another beat count than the song's usual
  one (a meter change) and of bars more than 10% faster or slower per beat than the median of the
  bars around them (a tempo change). Both are rare in the music; most of them are tracker errors.
  A grid that forced everything regular would score perfectly here, so this is read together with:
- **Beatles** against the Isophonics beat annotations (beats with their position in the bar):
  beat and downbeat F-measure (mir_eval, 70 ms), and odd bars and tempo jumps against the
  reference's own. The library copies are aligned to the annotated CDs by the offset the chord
  benchmark found (`results/voicing3-beatles.json`; a shift by a whole beat fits beats as well),
  refined on beat_this's beats, with a fitted speed factor (some copies run slightly faster or
  slower). Songs the chord benchmark left out are left out. Four songs score low on beats
  (Yellow Submarine, Eleanor Rigby, Eight Days a Week, A Hard Day's Night): the beat level differs
  from the annotation's; the score is the same for every variant.

## Results (646 songs, 18 Beatles songs)

| Repair | odd-count bars | tempo jumps | Beatles beat F | downbeat F | Beatles odd / jumps (ref 28 / 2) |
|---|---|---|---|---|---|
| downbeat rules (before 2026-12-20) | 1.93% (289 songs) | 2.25% (258 songs) | 0.868 | 0.803 | 8 / 8 |
| folding double time, bar-position Viterbi, off-beat stretches | 0.70% (218 songs) | 1.26% (213 songs) | 0.869 | 0.805 | 8 / 2 |

Of the irregular bars before, 1037 came from beat_this switching to double time for a few bars
(with its downbeats still a bar apart, the 8-beat bars were split into two bars at double
tempo), 983 from a downbeat on the wrong beat (single 2-, 3-, 5- and 6-beat bars in 4/4 songs).
The costs of the Viterbi (8 for a bar of another length, 24 for a change of meter) were chosen on
these numbers: higher costs remove more false changes but start to drop the real odd bars of the
Beatles references (All You Need Is Love's 7/4 bars, Hello Goodbye's 2/4 bars). A real stretch in
another meter needs about 24 bars of agreeing downbeats to be kept.

What is left: rubato and free-time music (Brel, Satie, bagpipes, film scores), real half-time
sections (folded to the song's tempo), and songs where beat_this has no consistent beat level at
all (We Are the Champions' 6/8, Take Five's 5/4 read as 4/4).
