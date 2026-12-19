# Blooper
Blooper (Bram's looper) is an app that will help me play and create music.

## Data model
* Song: The source song is a simple MP3 or WAV file
* Wave file: A single sound that can be played
* Chapter: The song will be divided into multiple chapters. Each chapter is a slice of the song with a consistent BPM and sound.
* Lyrics: Optional. From a user file (`.lrc`, timed per line and optionally per word, or untimed `.txt`; passed with `--lyrics` or found next to the song), or recognized from the vocal stem with Whisper when there is no file. An untimed `.txt` gets its timing from recognition (the user's text is kept). Timed lines are also attached to the chapter they start in.

* Song bundle (`.bloop`): one file per analyzed song, a ZIP with `bundle.json` (format version, artist, title, source file and MD5, analyzer/chord versions, per-stem sample checksums), `analysis.json` and the stems as lossless FLAC. Everything else in a song folder (lyrics.txt, tabs, PDFs, karaoke.mp3) is derived and rebuilt by `blooper unpack`. The library run writes its results to `<out>\<Artist>\<Title>\`, with `<Artist> - <Title>.bloop` in every song folder; `blooper pack` makes bundles for existing folders.

## Architecture
* Analyzer: Takes a song as input and breaks it up into chapters and tracks.
* Player (`src/Blooper.Player`, WPF + NAudio): loads a `.bloop` to play along: sections across, layers (lyrics, chords, stems) down, mute per stem and per drum part, loop off/song/section/bar. Section names given there are saved into the bundle's analysis.json (`Chapter.Name`).

## Analyzer
* First, separate the whole song into stems once: BS-RoFormer splits vocals from the instrumental, then BS-Roformer SW splits the instrumental into drums, bass, guitar, piano and other (organ lands in other). Stems are float WAV and sum to the mix. MDX23C DrumSep then splits the drum stem into kick, snare, toms, hi-hat, ride and crash; these are extra tracks, `drums` stays complete.
* Track beats and downbeats on the mix with beat_this. Measures run from downbeat to downbeat, so each measure has its own BPM.
* Then, divide the song into chapters that each consist of a whole number of measures. Boundaries fall on 4-bar phrases; chapters with the same chord progression share a label (A, B, A...).
* For each chapter, slice the full-song stems at the chapter boundaries; a stem whose loudest 50 ms is more than 40 dB below the mix gets no track there (listed as silent) (separation is not re-run per chapter: the models only see ~8 s windows, so re-running adds cost and edge artifacts, not quality). The `other` slice is further split with HPSS and REPET.
* Detect the key from constant-Q chroma of the harmonic stems. Detect per-beat chords (major/minor triads) from a chord chroma: the upper harmony (guitar, piano, other) and the bass, each log-compressed, plus a bonus for the chord whose root the bass plays. Major vs minor is then re-decided from the upper harmony alone where its thirds clearly disagree (a bass note's overtones include its major third), and by BTC where it is confident about the other quality (distorted guitars: Zombie's Em read as E). BTC also replaces the root where it is confident (p >= 0.6) about another one: the bass bonus can make the bass note of an inversion the root (D/F# read as F#m). A chord gets a slash bass note (D/F#) where the bass stem clearly plays another chord tone on its first beat and most of its beats. 7ths read from chroma were wrong more often than right. Instead, the BTC chord model (MIT, large vocabulary, fetched by bootstrap into `%USERPROFILE%\.blooper\vendor\btc`) runs on the non-vocal stems and may add a 7th, maj7, m7, sus2 or sus4 to a triad, only where it agrees with the root and major/minor and is very sure (p >= 0.8 for dominant 7ths, 0.85 for the others, which the benchmark could not measure). 
* Chord and key changes are measured against the Isophonics Beatles annotations (`benchmarks/chords`; majmin 0.738 -> 0.793 with the bass-aware chords; with the major/minor checks and BTC's extensions (0.7): majmin 0.811, sevenths 0.751; with BTC roots and slash chords (0.8): majmin 0.829, majmin_inv 0.800. BTC was trained partly on these annotations, so its share of the gain is optimistic; the McGill Billboard annotations (`--dataset billboard`, songs BTC never saw) check it out of sample: majmin 0.670 -> 0.683 for 0.8). Re-run it before and after changing chord or key detection.
* Recognize lyrics (Whisper turbo, word timestamps) on the vocal stem, or align the user's untimed lyrics to the recognized words.
* Detect the melody on the vocal stem with two independent pitch trackers (CREPE and pYIN); a note counts only where both agree. The chord sheet shows a lyric line's melody only when it is clear there (confident, on-pitch notes cover most of the singing heard in the line, and the melody fits the key); otherwise the line has no melody. There is no melody ground truth: these are consistency checks, not measured accuracy.
* Estimate complexity (harmonic, rhythmic, structural, lyrical; per song and per chapter) and confidence per analysis component (beats, stems, key, chords, chapters, lyrics). Confidence is estimated from model probabilities and consistency checks; there is no ground truth, so it is not a measured accuracy.
* Finally, aggregate the song into a grid with chapters and tracks.

## Stack
* Prefer C#. When C# does not have the requisite capability, invoke a command line tool. The requisite tools should be installed on startup if they are not available yet.
* Python tools live in a dedicated venv at `%USERPROFILE%\.blooper\pyenv` (override with `BLOOPER_HOME`), created by `blooper bootstrap`, with a CUDA build of torch when an NVIDIA GPU is present. Not under AppData: the Microsoft Store Python redirects writes there.
