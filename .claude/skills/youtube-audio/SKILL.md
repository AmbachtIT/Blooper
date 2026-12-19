---
name: youtube-audio
description: Download the best possible audio from a public YouTube video (or playlist) as WAV/FLAC for Blooper to analyze, named "Artist - Title" with metadata. Use when the user gives a YouTube link and wants the audio, wants to add a song from YouTube to the library, or wants it analyzed.
---

# YouTube audio

`fetch.py` (next to this file) wraps yt-dlp so the audio is as good as YouTube serves it:

- **Stream choice**: the best audio-only stream over https, lossless > Opus > AAC, then bit
  rate. In practice that is Opus ~130–160 kbps (format 251), or AAC 128 kbps (140). Skipped:
  the `-drc` variants (dynamic range compressed: flattened dynamics hurt beat, stem and
  level analysis) and HLS/m3u8 streams. YouTube Premium's 256 kbps AAC needs a signed-in
  account and is not used.
- **No second lossy step**: the stream is decoded once to WAV (default) or FLAC, at its own
  sample rate (48 kHz for Opus). `--format original` keeps the .webm/.m4a untouched.
- **Naming**: `Artist - Title.wav`, from YouTube's music metadata (artist/track) when the
  video has it, else channel and video title. Artist, title, date and the URL are embedded as
  tags; Blooper reads artist/title tags before falling back to the file name.
- **Setup**: runs yt-dlp from the Blooper venv (`%USERPROFILE%\.blooper\pyenv`, installs
  `yt-dlp[default]` there if missing) and uses deno or Node.js as the JavaScript runtime
  YouTube requires. Keep yt-dlp current; YouTube changes break old versions:
  `"%USERPROFILE%\.blooper\pyenv\Scripts\python.exe" -m pip install -U "yt-dlp[default]"`.

## Use

```bash
python .claude/skills/youtube-audio/fetch.py "<url>" [--out DIR] [--format wav|flac|original] [--playlist] [--dry-run]
```

- Default target is `D:\Data\Songs\YouTube` (inside the library, so the analyze-library skill
  can pick it up). Ask before using another folder only if the user named none and the
  default does not fit.
- `--dry-run` shows the chosen stream (format id, codec, kbps, Hz) without downloading.
- A playlist URL downloads only the video unless `--playlist` is given.
- Existing files are not overwritten.

Then, if the user wants it analyzed:
- one song: `blooper analyze "<file>"`, or
- into the library output: regenerate the queue (prioritize-library skill) or append the
  file's library-relative path to `D:\Data\Songs-Analyzed\queue.txt`; a running
  `blooper library` batch re-reads the queue before each song.

Fix the name afterwards if YouTube's title is noisy ("(Official Video)", "[HD]", lyrics
markers): rename the file before it is analyzed.

## Only public videos the user may download

Use it for videos the user has the right to download: their own uploads, Creative Commons or
public-domain material, or with the rights holder's permission. YouTube's terms forbid
downloading other content, and private, members-only, age-gated or DRM content is not
supported: do not work around sign-in, DRM or geo-blocks.

## Report

Tell the user the saved path, the chosen stream (codec and kbps) and that the quality ceiling
is YouTube's lossy stream: a CD/lossless source analyzes better when available.
