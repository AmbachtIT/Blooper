# Chord and key benchmark

Measures Blooper's chords and keys against known-good data: the **Isophonics reference
annotations** for the Beatles studio albums (C. Harte, M. Mauch et al., Centre for Digital
Music, Queen Mary University of London). They are freely available for research but not
public domain, so they are not stored here: download them once to
`%USERPROFILE%\.blooper\benchmarks\isophonics`:

```bash
mkdir -p ~/.blooper/benchmarks/isophonics && cd ~/.blooper/benchmarks/isophonics
curl -L -o beatles.tar.gz "http://isophonics.net/files/annotations/The%20Beatles%20Annotations.tar.gz"
tar xzf beatles.tar.gz
```

A second reference, for songs no chord model here was trained on: the **McGill Billboard**
annotations (J. A. Burgoyne, J. Wild, I. Fujinaga, ISMIR 2011; chart songs 1958-1991, CC0).
BTC was trained on Isophonics, so the Beatles scores flatter it; Billboard does not:

```bash
mkdir -p ~/.blooper/benchmarks/billboard && cd ~/.blooper/benchmarks/billboard
curl -L -o index.csv "https://www.dropbox.com/s/o0olz0uwl9z9stb/billboard-2.0-index.csv?dl=1"
curl -L -o chords.tar.xz "https://www.dropbox.com/s/2lvny9ves8kns4o/billboard-2.0-salami_chords.tar.xz?dl=1"
mkdir -p x && tar xzf chords.tar.xz -C x
```

`eval_beatles.py --dataset billboard` matches analyzed songs on title and artist, skips the
artists that are in Isophonics (Beatles, Queen, Carole King, Zweieck), and reads the bar-level
`salami_chords.txt` (each bar of a line gets an equal share of its time). No key score: the
annotations give a tonic without a mode.

The songs themselves come from the analyzed library (`D:\Data\Songs-Analyzed`): every
analyzed Beatles song whose title matches an annotated album track. Run with the Blooper
venv's Python (it has `mir_eval`):

```bash
PY="$USERPROFILE/.blooper/pyenv/Scripts/python.exe"
$PY eval_beatles.py --out D:/Data/Songs-Analyzed --tag <name> [--compare <earlier tag>]
```

- `eval_beatles.py` scores the chords in each song's `analysis.json` with mir_eval
  (duration-weighted recall: root, majmin, majmin_inv, thirds, sevenths, mirex) and the
  key with the MIREX weighted score. Each song is aligned with the offset (within 3 s) that
  fits best; songs that are another edit (length differs by more than 5 s, or no alignment)
  are left out of the totals. Results go to `~/.blooper/benchmarks/results/<tag>.json`.
- `prototype.py` tries chord recognizers on the exported stems (cached spectra), with a
  `--split` mode that tunes on half the songs and tests on the other half. The winner is
  ported to `ChordDetector.cs`; check the port with `blooper refresh <out> --chords --only Beatles`
  followed by `eval_beatles.py`.

## Results (18 songs, 53 min)

| version | root | majmin | majmin_inv | sevenths | key |
|---|---|---|---|---|---|
| 0.5 chroma of all harmonic stems | 0.764 | 0.738 | 0.711 | 0.683 | 0.794 |
| 0.6 bass-aware chord chroma | 0.815 | 0.793 | 0.772 | 0.726 | 0.794 |

0.6 on the half of the songs not used for tuning: majmin 0.738 -> 0.784. Tried and not
adopted: 7th/maj7/m7/sus4/dim templates (mostly false 7ths: the 7th harmonic of each note is
close to its minor seventh), a span-level 7th test, slash chords from the bass stem (wrong more
often than right), NNLS overtone removal with and without whitening (worse than plain
compression on separated stems), compression or bass weighting for the key (no gain).

Caveats: 18 songs of one band and era, so the absolute numbers say little about other music;
use it to compare versions. Any model trained on the Isophonics data would score unfairly
well here.

## 7ths and sus chords from BTC (btc_probe.py)

`btc_probe.py` runs the BTC large-vocabulary model (`src/Blooper.Analyzer/scripts/btc_chords.py`)
on the mix and on the non-vocal stems of the benchmark songs and measures how often an
extension it proposes on top of Blooper's triad (same root, compatible quality) is right.

Stems, by BTC's span-averaged probability (18 songs, 50 min; the reference has a 7th/sus with
our root 8% of the time):

| threshold | time extended | right |
|---|---|---|
| 0.6 | 4.4% | 58% (7: 64%, m7: 36%) |
| 0.7 | 2.5% | 83% (7: 87%, m7: 67%) |
| 0.8 | 1.2% | 97% (only dominant 7ths reach it) |

The mix gives fewer extensions at the same precision. Requiring the 7th to be visible in our
own upper-stem chroma made it worse (overtones), so only BTC's probability is used. With
dominant 7ths at 0.8: sevenths 0.726 -> 0.737, all triad metrics unchanged (tag `btc80`).
Caveat: BTC was trained on data that includes these Beatles annotations, so its precision here
is optimistic. On 39 other songs from the library, 8 got any extension (mostly m7 and maj7,
which never reached 0.8 on the benchmark; they need 0.85 in Blooper).

## Major vs minor (0.7)

Distorted guitars and the bass's overtones (an E bass sounds a G#, the major third) turned
minor chords major in rock songs (Zombie: Em read as E in most of the song). Two checks:

- Upper harmony alone (prototype `third_upper`): where its minor and major third differ by
  at least 15%, it decides. majmin 0.792 -> 0.801, all from one song (Come Together), none worse.
  Leaving the bass out of the chord chroma instead cost 0.03 (the Beatles' bass lines carry
  harmony); a key-based bonus for diatonic chords did not help.
- BTC as tie-breaker: when its probability for the other quality family at the same root is
  >= 0.7, follow it. On v0.6 chords: majmin +0.015 (optimistic: BTC was trained on these songs).

Full C# pipeline, tag `v0.7` (18 songs): root 0.815, majmin 0.793 -> 0.811,
sevenths 0.726 -> 0.751. Zombie: E major gone (Em 94 s, as Em C G D).

## Roots and slash chords (0.8)

Our bass bonus (+0.3 for the chord whose root the bass plays) makes the bass note of an
inversion the root: D/F# became F#m, G/B became Bm, Eb/G became Gm (Zombie: about 20 s of
Gm/F#m where the band plays D/F#). Two changes, tried on cached BTC probabilities and bass
spectra first (all measured on the 0.7 chords):

- BTC picks the root where its probability for another root (all its chords there) is at
  least T. Beatles majmin 0.811 -> 0.835 / 0.829 / 0.827 / 0.823 for T = 0.5 / 0.6 / 0.7 / 0.8;
  Billboard (9 songs, 40 min) 0.670 -> 0.672 / 0.684 / 0.684 / 0.681. T = 0.6. Allowing only
  changes where our root is a tone of BTC's chord gained less.
- Slash chords: the bass note is the bass stem's strongest pitch class (C2..B4, uncompressed)
  on the chord's first beat, holding at least 30% of the beat, on at least half the chord's
  beats, and a chord tone other than the root. majmin_inv +0.003 (Beatles) / +0.001 (Billboard).
  Lower shares, the strongest note over the whole chord, or "clearly stronger than the next
  note" made majmin_inv worse (down to 0.57 on Billboard): bass lines move within a chord.
  Including C1 smears notes across beats (long CQT window).

Full C# pipeline, tag `v0.8`: Beatles root 0.831, majmin 0.829, majmin_inv 0.800,
sevenths 0.767; Billboard (tag `bb-v0.8`) root 0.719, majmin 0.683, majmin_inv 0.673
(0.7: 0.705 / 0.670 / 0.664). Zombie: Em C G D, with D/F# in 6 of 17 D bars (the others
stay plain D: the F# is not clear enough there).

## Slash chords and inversions (0.9)

Labels: a slash is the bass player's note (`D/F#`, from the bass stem), a superscript the chord
instruments' inversion (`D¹`, from the lowest note of the guitar/piano/other stems).
`eval_beatles.py` scores the slash note as the bass, and an inversion as the bass only where
there is no slash (the reference annotates the lowest note that sounds). Bass notes outside the
chord with the same evidence as chord tones: majmin_inv Beatles 0.798 -> 0.788, Billboard 0.672 ->
0.660; with 40% of the bass on every beat: unchanged (0.07% of the time; the Beatles reference has
1.3% outside the chord, 5.7% inversions). Voicing inversions: unchanged, 2 marked in 27 songs; a
looser test marked mostly an open low E ringing under A chords, which the reference rightly calls
root position.

## Pushed chords (0.10)

Chords corrected by hand in the player moved a beat later 32 times and earlier once. Cause: a chord
struck on the "and" before the bar fills half of the beat before, and wins that whole beat. (Not the
cause: the CQT window, halving it changed nothing; the beat grid, drum hits are within 10 ms.)
`ChordDetector.DelayPushedChords` moves a change on the beat before a strong beat (1, or 3 of four) to
it, unless the first half of the change's own beat fits the new chord better by 0.1.

Full C# pipeline (tags `halfbeat-before-*`, `halfbeat-after-*`); early/late: changes a beat off:

| | root | majmin | majmin_inv | sevenths | early | late |
|---|---|---|---|---|---|---|
| Beatles (18 songs) 0.9 | 0.830 | 0.828 | 0.798 | 0.765 | 82 | 38 |
| Beatles 0.10 | 0.838 | 0.834 | 0.805 | 0.772 | 32 | 39 |
| Billboard (10 songs) 0.9 | 0.707 | 0.664 | 0.652 | 0.577 | 100 | 86 |
| Billboard 0.10 | 0.714 | 0.670 | 0.658 | 0.581 | 77 | 66 |

The margin was chosen on these same songs (0.05 to 0.2 score alike). Tried and not adopted: a Viterbi
path over half beats (more changes a beat late), ignoring the end of each beat, and a lower change
penalty on bar starts (both trade early for late).
