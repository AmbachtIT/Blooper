---
name: analyze-library
description: Run, monitor, resume or stop the long batch analysis of a song library with `blooper library`, which writes per-song folders (analysis.json, stems, karaoke.mp3, lyrics.txt, tabs.txt, tabs.pdf, tabs-in-c.pdf, tabs-roman.pdf, and everything packed into one <song>.bloop bundle) in an <Artist>\<Title> tree and keeps songs.xlsx up to date. Use when the user asks to analyze their music collection or a folder of songs, or asks about the progress of that run.
---

# Analyze a song library

Defaults for this user: library `D:\Data\Songs`, output `D:\Data\Songs-Analyzed`
(a separate tree: nothing is written inside the library).

## What one song produces

`<out>\<Artist>\<Title>\`: always two levels, whatever the library's own folders look like
(SongLayout). Names are trimmed and made safe for Windows; spellings of one artist that differ only
in case, punctuation, spacing or a leading "The" share one folder; a second song with the same
artist and title gets `<Title> (2)`. Tag typos ("George Micheal") still make a separate folder.
`blooper reorganize <out> [--dry-run]` moves folders made by older versions into this layout
(stop the library run first; it writes a `reorganize-<time>.json` journal of the moves).

| File | Contents |
|---|---|
| `analysis.json` | the full analysis (manifest): chapters, measures, beats, chords, key, lyrics with timing, complexity, confidence. Paths are relative to the folder. |
| `stems\*.wav` | 16-bit WAV stems whose quality is sufficient (see below) |
| `lyrics.txt` | the lyrics, one line per line (empty when nothing was sung) |
| `tabs.txt` | chord sheet: per chapter a bar grid, then each lyric line with its chords above the words |
| `tabs.pdf` | the same chord sheet as an A4 PDF: monospaced so chords stay above their words, chord line and lyric line never split across pages; above lyric lines where the melody was detected with high confidence, a small staff with the sung notes (tabs.txt has their names) |
| `tabs-in-c.pdf` | the same sheet transposed to C major (minor keys: A minor) so it can be played on the white keys; chords, key and melody move by the same interval, at most 6 semitones either way; not written for songs already in C major / A minor |
| `tabs-roman.pdf` | the same sheet with the chords as Roman numerals in the song's key (C major: C = I, Dm = ii, G7 = V7; minor keys relative to the natural minor: Em C G D in E minor = i VI III VII), slash chords as inversion figures (D/F# in G major = V6); not written when the key is unknown |
| `karaoke.mp3` | the song without vocals, 320 kbps: the sum of every audible stem except vocals (drum parts are inside `drums`), from the full-resolution stems; as loud as the original unless that would clip (peak at most -1 dBFS) |
| `<Artist> - <Title>.bloop` | the song bundle: one file (ZIP) with bundle.json, analysis.json, the stems as Opus (128 kbps, drum parts 64 kbps) and the original song file (so `blooper reanalyze` works from the bundle alone; `blooper pack <out> --library <dir>` adds it to older bundles), from which `blooper unpack` rebuilds every other file here; about a quarter of the folder's size. Written by the library run for every song; kept up to date by `refresh` when the analysis, artist or title change |

`<out>\songs.xlsx` lists every analyzed song (Artist, Title, Length, Key, Time,
Number of different stems, Quality score, Complexity, File name, MD5 hash of contents),
plus a "Failed" sheet. `<out>\catalog.json` holds the same plus status, errors and timing; it
is the source of truth, and the workbook is regenerated from it after every song.

**Stem quality rule** (SongExporter): a stem is exported when it is within 30 dB of the mix's
loudest 50 ms for at least 6 s and at least 3% of the song. Silent or sparse stems (bleed, e.g. a
piano stem for a song without piano) are listed in `NotExportedStems`/`SilentStems` instead.
All stems get one common gain if needed to avoid clipping (`StemExportGainDb`).

"Quality score" is the analysis confidence (`Confidence.Overall`, 0-1; an estimate from model
probabilities and consistency checks, not a measured accuracy). "Complexity" is `Complexity.Overall`.
"Time" is beats per bar over 4: beat_this finds beats and downbeats, not the note value of the beat,
so 6/8 shows as 2/4 or 3/4.

## Running

1. Build the queue first with the `prioritize-library` skill.
2. Publish the CLI to its own folder, so rebuilding the repo doesn't hit the running exe:

   ```
   dotnet publish src/Blooper.Cli -c Release -o "%USERPROFILE%\.blooper\app"
   ```

3. Start it in the background (Bash tool, `run_in_background: true`), logging to the output folder:

   ```
   "$USERPROFILE/.blooper/app/Blooper.Cli.exe" library "D:/Data/Songs-Analyzed/queue.txt" \
       --library "D:/Data/Songs" --out "D:/Data/Songs-Analyzed" >> "D:/Data/Songs-Analyzed/run.log" 2>&1
   ```

   It processes songs one at a time (one GPU), about 1-1.5 minutes per 3-4 minute song.
   It skips songs already in catalog.json (ok or failed), songs whose file changed in the last
   2 minutes (still being copied), and re-reads queue.txt before each song.
   Identical files (same MD5) are copied from the first analysis instead of re-analyzed.
   It exits when nothing in the queue is left to do.

## Monitoring

- Progress: `grep -c '"Status": "ok"' <out>/catalog.json`, `tail <out>/run.log`, and the
  `=====` lines in run.log (`[position/queue length] path`).
- Failures: entries with `"Status": "failed"` and their `Error`. Look at the log around them.
  Fix the cause, remove those entries from catalog.json, and restart to retry them.
- Disk: about 0.5 GB per song (16-bit stems, ~10 per song). The batch stops by itself below
  `--min-free-gb` (default 100) free; check `df -h /d` now and then.
- If the process died (not exited normally), restart the same command: it resumes. A song that was
  in progress is redone (its leftover `.work\<md5>` folder is reused as a cache, then deleted).

## Changing the outputs of songs already done

**Analyzing songs again** after an analyzer change: `blooper library <queue> --library <dir> --out <dir> --redo-before <time>`
re-analyzes, in queue order, every song done (ok) before that time, as part of the batch (so it can run
alongside new songs; put songs at the top of the queue to have them first). A redo keeps the song's
folder, reuses the stems exported there (separation, the slowest step, is skipped; `--redo-separation`
separates again), redoes everything else including sound suggestions and the bundle, and keeps section
names given in the player where a new section starts within a second of the named one. A redo that fails
keeps the earlier results. Keep the same `--redo-before` when restarting the batch, or songs are redone twice.
`blooper refresh <out> --library <dir> --reanalyze [--before <time>] [--only <text>]` does the same outside
a batch (stop the batch first: both write catalog.json; it honours the STOP file). About 1-3 minutes a song.

`blooper refresh <out> [--library <dir>] [--karaoke] [--chords] [--melody] [--sounds] [--bundle] [--only <text>]` (alias `retab`) rewrites tabs.txt, tabs.pdf
and the Key column for every analyzed song from its analysis.json (no re-analysis), and writes
karaoke.mp3 where it is missing (`--karaoke`: for all songs), from the exported stems with their
export gain undone. `--library` also re-reads artist and title from the song files. `--chords`
redoes chord recognition from the exported stems for songs whose `ChordsVersion` is older than
the analyzer (only the chords change; key, chapters, confidence and complexity stay), including
the 7th/sus extensions from the BTC model where it is very sure, about 10 s a song (GPU). `--melody` detects the melody from the exported vocal stem for songs that have none (about 15 s a
song, GPU). `--sounds` suggests SoundFont presets per section and stem (GeneralUser GS; the player shows them on its stem rows) for songs that have none; the library run does this for every new song. `blooper sounds <song folder>` prints the suggestions without storing them (`--write` stores them). Every refresh names the sections (Intro, Verse 1, Chorus 2, Bridge...; `Chapter.AutoName`) of songs that have no names yet, `--names` of all songs again; `blooper sections <song folder|file.bloop> [--write]` shows (stores) them for one song. `--only <text>` limits it to songs whose file name contains the text. About 4 s a song
without `--chords`. Run it while the batch is stopped: both write catalog.json.
To change the CLI during a run: create STOP, wait for the batch to exit, publish, run refresh if
the derived outputs changed, delete STOP, start the batch again.

## Stopping

Create `<out>\STOP`; the batch stops after the current song. Delete the file before restarting.
Stop only the process you started (by its task id or PID), never other blooper or python processes.

## Keep going until done

When the user asks to analyze the whole library, keep the batch running until the queue
is exhausted: when it exits, check whether new songs appeared in the library (regenerate the
queue with `prioritize-library`) and whether failures can be fixed, then start it again. Report
progress and anything odd in the results (e.g. many low quality scores for one genre) rather
than silently continuing.

## Song bundles

Every song folder gets `<Artist> - <Title>.bloop` (ZIP: bundle.json, analysis.json, stems as lossless
FLAC; about a quarter of the folder's size). To give the user one file per song, hand them the
bundles. `blooper pack <out>` bundles songs analyzed before bundles existed (into their folders;
skips up-to-date bundles; about 8 s per song; can run beside a library run);
`blooper refresh <out> --bundle` does the same while refreshing. `--out <dir>` on `pack` writes
a separate tree (same layout) instead, and `blooper pack <song folder>` packs one song. `blooper unpack
<file.bloop> [--out <dir>]` restores analysis.json and the WAV stems (checked against their
checksums) and rebuilds lyrics.txt, tabs.txt, the tabs PDFs and karaoke.mp3.
