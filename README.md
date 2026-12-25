# Blooper

Blooper (Bram's looper) is a Windows app for playing along with songs. Give it a song file and it
works out the sections, chords, beats and lyrics, and splits the recording into separate
instruments. You can then loop a section, mute the guitar and play it yourself.

## Download

**[Download BlooperSetup.exe](https://github.com/AmbachtIT/Blooper/releases/latest/download/BlooperSetup.exe)**
(newest version, about 80 MB)

This repository is private, so the link only works when you are logged in to GitHub with an account
that has access to it. Older versions are on the [releases page](https://github.com/AmbachtIT/Blooper/releases).

To install Blooper (64-bit Windows 10 or 11):

1. Start `BlooperSetup.exe`. It isn't signed, so Windows may warn you: choose *More info*, then
   *Run anyway*. It installs Blooper in `C:\Program Files\Blooper`, or in another folder you choose,
   and needs administrator rights.
2. Start *Blooper Player* from the Start menu and drop an MP3, WAV or FLAC file on the window. For the first song, Blooper downloads the analysis
   tools and AI models it needs (several GB, into `%USERPROFILE%\.blooper`), so that one takes longer.
3. When the analysis is done, the song opens. The result is kept as a `.bloop` file in
   `Documents\Blooper`, which opens straight away next time.

When there is a newer version, Blooper says so when it starts. Choose *Update* to download and install it;
Windows asks for permission, and Blooper starts again by itself. This only works while this repository is
public: until then, download the new installer and run it. To turn the check off, set `CheckForUpdates` to
`false` in `%USERPROFILE%\.blooper\player.json`.

You can uninstall Blooper from Windows' *Installed apps*. Your songs, and the downloaded tools and
models in `%USERPROFILE%\.blooper`, are kept; delete that folder yourself to free the space.

An NVIDIA graphics card is strongly recommended for analyzing: a song of 3 to 4 minutes takes 1 to 1.5
minutes on an RTX 4090. Without one it works on the processor, but much more slowly. Playing songs
that are already analyzed doesn't need a graphics card.

## What it does

**Analyzing a song**

- Splits it into vocals, drums, bass, guitar, piano and other, and the drums into kick, snare, toms,
  hi-hat, ride and crash
- Finds the beats, bars, tempo and key
- Recognizes the chords, and divides the song into sections such as verse, chorus and bridge
- Recognizes the lyrics, or uses a lyrics file (`.lrc` or `.txt`) with the same name next to the song
- Writes out the vocal melody and the notes of the instruments, and finds riffs that repeat

The results are estimates and will contain mistakes. You can correct the chords in the player.

**Playing along**

- Loop the whole song, a section or a bar
- Mute instruments and drum parts one by one
- Slow down or speed up (50-125%) without changing the pitch
- Show the chords in another key
- Hear the recognized chords along with the song, and edit them where they are wrong
- Connect a MIDI keyboard: the player shows whether the chord you play matches the song, and can
  suggest sounds that resemble the original instruments

| Key | Does |
|---|---|
| Space | Play or pause |
| `[` and `]` | Slower, faster |
| Ctrl+Z | Undo a chord edit |
| Esc | Cancel loading or analyzing |

## Building it yourself

You need Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet run --project src/Blooper.Player -c Release                         # start the player
dotnet test tests/Blooper.Analyzer.Tests --filter "Category!=Slow"         # tests that need no AI models (needs ffmpeg)
.\publish-installer.ps1                                                    # make dist\BlooperSetup.exe (and dist\BlooperPlayer.exe)
```

The analyzer also works from the command line, for example to analyze a whole music library:

```powershell
dotnet run --project src/Blooper.Cli -c Release -- help
```

Every push to `master` that changes the program is tested, built and released by
[GitHub Actions](.github/workflows/release.yml).

| Folder | Contents |
|---|---|
| `src/Blooper.Player` | The player (WPF) |
| `src/Blooper.Analyzer`, `src/Blooper.Core` | The analysis and the data model |
| `src/Blooper.Tools` | Installs and runs the external tools (ffmpeg, Python packages) |
| `src/Blooper.Cli` | The `blooper` command |
| `installer` | The installer (Inno Setup) |
| `benchmarks` | Measurements of the beat, chord and separation quality |

How everything works in detail is described in [CLAUDE.md](CLAUDE.md).
