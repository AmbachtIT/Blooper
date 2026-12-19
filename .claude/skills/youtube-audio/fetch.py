"""Download the best audio stream of public YouTube videos for Blooper.

Usage:
    python fetch.py <url> [<url> ...] [--out DIR] [--format wav|flac|original]
                    [--playlist] [--dry-run]

Picks the best audio-only stream that YouTube serves (usually Opus ~130-160 kbps,
format 251; otherwise AAC, 140), skipping the "-drc" variants (dynamic range
compressed, bad for analysis) and HLS/m3u8 streams. The stream is decoded once,
without resampling, to WAV (default) or FLAC, so there is no second lossy encode.
"original" keeps the downloaded .webm/.m4a as is.

Files are named "Artist - Title.<ext>": the track metadata YouTube has for music
(artist/track), else the channel and video title. Metadata is embedded, and a
.info.json-free summary is printed per file.

Runs with the Blooper venv's Python (installs yt-dlp there if missing) and uses
Node.js as the JavaScript runtime YouTube needs.
"""
from __future__ import annotations

import argparse
import json
import os
import shutil
import subprocess
import sys
from pathlib import Path

DEFAULT_OUT = r"D:\Data\Songs\YouTube"

# Best audio-only stream over plain https, not dynamic-range-compressed; then any
# audio-only stream; then whatever is best (a video with audio, audio is extracted).
FORMAT = ("bestaudio[format_id!*=drc][protocol^=http]"
          "/bestaudio[format_id!*=drc]/bestaudio/best")
# Among those: lossless codecs first, then Opus over AAC, then bit rate.
SORT = "acodec:flac,acodec:opus,abr,asr"

NAME = "%(artist,creator,uploader)s - %(track,title)s.%(ext)s"
CHOSEN = ("chosen %(format_id)s: %(acodec)s %(abr)s kbps %(asr)s Hz, "
          "%(duration_string)s - %(artist,creator,uploader)s - %(track,title)s")


def blooper_python() -> Path:
    home = Path(os.environ.get("BLOOPER_HOME", Path.home() / ".blooper"))
    exe = home / "pyenv" / ("Scripts/python.exe" if os.name == "nt" else "bin/python")
    if not exe.exists():
        sys.exit(f"Blooper venv not found at {exe}; run `blooper bootstrap` first.")
    return exe


def ensure_ytdlp(py: Path) -> None:
    probe = subprocess.run([str(py), "-c", "import yt_dlp"], capture_output=True)
    if probe.returncode != 0:
        print("Installing yt-dlp into the Blooper venv...", file=sys.stderr)
        subprocess.run([str(py), "-m", "pip", "install", "-q", "-U", "yt-dlp[default]"], check=True)


def js_runtime_args() -> list[str]:
    for name in ("deno", "node"):
        if shutil.which(name):
            return ["--js-runtimes", name]
    print("warning: no deno or node found; YouTube downloads may fail or miss formats.",
          file=sys.stderr)
    return []


def main(argv: list[str]) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("urls", nargs="+")
    ap.add_argument("--out", default=DEFAULT_OUT, help=f"Target folder (default {DEFAULT_OUT}).")
    ap.add_argument("--format", choices=["wav", "flac", "original"], default="wav")
    ap.add_argument("--playlist", action="store_true", help="Download whole playlists (default: only the video).")
    ap.add_argument("--dry-run", action="store_true", help="Only show which stream would be chosen.")
    args = ap.parse_args(argv)

    py = blooper_python()
    ensure_ytdlp(py)
    out = Path(args.out)
    out.mkdir(parents=True, exist_ok=True)

    cmd = [str(py), "-m", "yt_dlp", *js_runtime_args(),
           "-f", FORMAT, "-S", SORT,
           "--yes-playlist" if args.playlist else "--no-playlist",
           "--embed-metadata", "--no-mtime", "--no-overwrites",
           "-P", str(out), "-o", NAME,
           # "before_dl" does not fire when simulating, so the dry run prints at the video stage.
           "--print", ("" if args.dry_run else "before_dl:") + CHOSEN]
    if args.dry_run:
        cmd += ["--simulate"]
    else:
        # Decode once, at the stream's own sample rate (Opus is 48 kHz); "best" keeps the stream.
        cmd += ["--print", "after_move:%(filepath)j",
                "-x", "--audio-format", "best" if args.format == "original" else args.format]
    cmd += args.urls

    result = subprocess.run(cmd, stdout=subprocess.PIPE, text=True, encoding="utf-8")
    files = []
    for line in result.stdout.splitlines():
        if line.startswith('"'):
            files.append(json.loads(line))
        else:
            print(line)
    for f in files:
        print(f"saved: {f}")
    return result.returncode


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
