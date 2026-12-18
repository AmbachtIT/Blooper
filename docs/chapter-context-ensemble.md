# Chapter-context-driven ensemble separation

Status: parked. Captured 2026-05-16 after the HPSS + REPET experiments on
*Kula Shaker — Hush*.

## What we learned so far

Real results from iterating on stem separation:

- **htdemucs_ft (current default)** — cleanest baseline. Vocals / drums / bass
  are clean enough. The `other` stem mixes whatever's left (on Hush: Hammond
  organ + electric guitar).
- **htdemucs_6s** — collapses Hammond + guitar into the dedicated `guitar`
  decoder rather than separating them. The `piano` decoder fires empty when
  there's no actual piano. Not a win on this song; probably not on most.
- **HPSS on `other`** — useful for sustained-vs-percussive content. Tears
  electric-guitar notes in half (pick attack lands in percussive, sustain in
  harmonic) because a single guitar note is both. Hammond comes out cleaner
  because it's purely sustained.
- **REPET (librosa nn_filter) on `other`** — works well on chapters with
  sustained repeating organ behind a sparse guitar lead (e.g. organ-solo
  passages on Hush). Becomes noisy when both instruments play active material
  simultaneously, because the "repetition" assumption breaks.

The common failure mode: every algorithm has a structural prior, and the prior
matches some chapters but not others.

## Why a single global pipeline keeps falling short

`other` content varies wildly across chapters and across songs:

- Verse with sustained organ + sparse guitar lick → REPET works.
- Chorus with both instruments playing actively → no single algorithm wins
  cleanly.
- Sections where only one instrument is present → no extra separation needed.

A globally-tuned set of knobs can't be optimal in all three contexts at once.

## Proposed architecture

Two pieces, both currently absent.

### 1. User-provided chapter context

A sidecar metadata file the user can hand-edit (e.g.
`chapters.user.json` next to `manifest.json`) where each chapter is annotated
with hints the analyzer can act on:

- Instruments present in `other`, e.g. `["hammond", "electric_guitar_lead"]`.
- Activity hints, e.g. `"organ_solo"` vs `"both_active"` vs `"guitar_only"`.
- Key / scale (enables pitch-informed methods later).
- Optional per-stem overrides (skip HPSS for this chapter, prefer REPET, etc).

Minimum viable version: just an instrument list per chapter. That alone tells
the analyzer which algorithms are even worth trying.

### 2. Ensemble of separator runs + picker

For each chapter, run multiple separator strategies and write each result as
a candidate file rather than picking one automatically. Layout idea:

```
chapters/3/candidates/
  guitar/
    htdemucs_6s.wav
    hpss_percussive.wav
    repet_foreground_m10.wav
    repet_foreground_m20.wav
  organ/
    hpss_harmonic.wav
    repet_background_m2.wav
    repet_background_m4.wav
  ...
```

Then a separate step (CLI `blooper pick` or, later, a GUI) lets the user
audition candidates and select the winner per `(chapter, stem)`. The picks
are written to a `chapters.picks.json` and used to populate the final
`manifest.json` track list.

This inverts the current pipeline: instead of the analyzer deciding which
algorithm to run with which margin and producing a fixed result, it produces
a *menu* and the user decides per chapter.

## Open questions to resolve before building this

- **Context entry**: hand-edited JSON is fine for a power user; a CLI prompt
  flow is friction; a GUI is significant additional surface. Probably start
  with JSON.
- **Storage**: candidates accumulate fast. Strategy: keep candidates only
  until the user picks, then prune unchosen files. Or keep them all and
  treat the sidecar as an archive.
- **Cache layering**: demucs runs are slow and shouldn't re-run when only
  HPSS / REPET knobs change. The current code already has the right shape
  (demucs cached separately from post-processing) — needs verification when
  ensemble paths are added.
- **Default candidate set**: probably context-driven. E.g.
  `instruments: ["hammond", "electric_guitar_lead"]` → run htdemucs_ft +
  REPET sweep + HPSS sweep. `instruments: ["strings"]` → different list.

## When to revisit

Build this *after* the playback / looper UI exists. The reason: without
playback, we don't yet know which stems matter most for the user's actual
musical workflow, and "good enough" quality depends on that workflow. There's
a risk of over-engineering separation for stems that turn out not to drive
the looper experience.

## Reference: what's in the codebase today

Updated 2026-12-18 after the analyzer revisit:

- `StemSeparator` runs once on the whole song: BS-RoFormer for vocals, then
  htdemucs_ft on the instrumental for drums / bass / other (`scripts/separate.py`).
  This is already a per-stem model choice, which the ensemble idea would extend.
- `HpssSplitter` (librosa HPSS, configurable margin)
- `RepetSplitter` (librosa nn_filter, configurable bg/fg margins)
- `ChapterStemSlicer` slices the full-song stems per chapter and runs HPSS + REPET
  on each chapter's `other`, emitting 8 tracks: `bass, drums, other, vocals,
  other_harmonic, other_percussive, other_background, other_foreground`.
- Chapters now carry a `Label` (same letter = same chord progression), so a
  user's picks for one chorus could be applied to every chorus.

The current architecture is "produce everything, the manifest references all
of it." That's actually a partial form of the ensemble idea — the missing
piece is the *picker* step, not the production step.
