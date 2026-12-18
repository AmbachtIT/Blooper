# Blooper
Blooper (Bram's looper) is an app that will help me play and create music.

## Data model
* Song: The source song is a simple MP3 or WAV file
* Wave file: A single sound that can be played
* Chapter: The song will be divided into multiple chapters. Each chapter is a slice of the song with a consistent BPM and sound.
* Lyrics: Optional. From a user file (`.lrc`, timed per line and optionally per word, or untimed `.txt`; passed with `--lyrics` or found next to the song), or recognized from the vocal stem with Whisper when there is no file. An untimed `.txt` gets its timing from recognition (the user's text is kept). Timed lines are also attached to the chapter they start in.

## Architecture
* Analyzer: Takes a song as input and breaks it up into chapters and tracks.

## Analyzer
* First, separate the whole song into stems once: BS-RoFormer splits vocals from the instrumental, then BS-Roformer SW splits the instrumental into drums, bass, guitar, piano and other (organ lands in other). Stems are float WAV and sum to the mix. MDX23C DrumSep then splits the drum stem into kick, snare, toms, hi-hat, ride and crash; these are extra tracks, `drums` stays complete.
* Track beats and downbeats on the mix with beat_this. Measures run from downbeat to downbeat, so each measure has its own BPM.
* Then, divide the song into chapters that each consist of a whole number of measures. Boundaries fall on 4-bar phrases; chapters with the same chord progression share a label (A, B, A...).
* For each chapter, slice the full-song stems at the chapter boundaries; a stem whose loudest 50 ms is more than 40 dB below the mix gets no track there (listed as silent) (separation is not re-run per chapter: the models only see ~8 s windows, so re-running adds cost and edge artifacts, not quality). The `other` slice is further split with HPSS and REPET.
* Detect key and per-beat chords from constant-Q chroma of the harmonic stems.
* Recognize lyrics (Whisper turbo, word timestamps) on the vocal stem, or align the user's untimed lyrics to the recognized words.
* Estimate complexity (harmonic, rhythmic, structural, lyrical; per song and per chapter) and confidence per analysis component (beats, stems, key, chords, chapters, lyrics). Confidence is estimated from model probabilities and consistency checks; there is no ground truth, so it is not a measured accuracy.
* Finally, aggregate the song into a grid with chapters and tracks.

## Stack
* Prefer C#. When C# does not have the requisite capability, invoke a command line tool. The requisite tools should be installed on startup if they are not available yet.
* Python tools live in a dedicated venv at `%USERPROFILE%\.blooper\pyenv` (override with `BLOOPER_HOME`), created by `blooper bootstrap`, with a CUDA build of torch when an NVIDIA GPU is present. Not under AppData: the Microsoft Store Python redirects writes there.
