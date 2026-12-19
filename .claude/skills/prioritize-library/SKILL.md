---
name: prioritize-library
description: Decide in which order to analyze a song library (popular songs first, with a diverse sample of kinds of music up front) and write the queue file that `blooper library` works through. Use when starting a library analysis, when songs were added to the library, or when the user wants to change the order.
---

# Prioritize a song library

The batch analyzer (`blooper library`, see the `analyze-library` skill) processes songs in the
order of a queue file. This skill builds that queue. It has two goals, from the user:

1. **Popular songs before obscure ones.**
2. **A spread of different kinds of songs early**, so the method can be checked across
   genres, eras, meters and recording types before the bulk run.

Popularity comes from Claude's own knowledge of the music. Do not send the user's file
list, artist names or titles to a web search or any other outside service: the list is
private. If you don't know an artist, give it tier 4.

## Files

All library-specific files live in the output folder (default `D:\Data\Songs-Analyzed`),
not in the repo:

- `priorities.json`: the judgments (written by you, kept between sessions; edit it, don't start over).
- `queue.txt`: generated from it; one library-relative path per line, `#` comments.

The generator is `prioritize.py`, next to this file.

## Steps

1. List the library's top folders and audio files (`find <library> -iname '*.mp3' ...`).
   Look at artist folders, album subfolders, and loose files.
2. Read the existing `priorities.json` if there is one, and add what is new:
   - `artists`: every top-level folder with a `genre` (short, e.g. `eurodance`, `dutch-pop`,
     `spoken`) and a default `tier`:
     1 megahit, 2 known single, 3 album track or regionally known artist, 4 obscure,
     5 not music (spoken word, cabaret, lessons, TV clips). Album subfolders are bumped to at least tier 3
     automatically.
   - `hits`: `"<top folder>|<words in the title>"` per tier for songs above their artist's
     default (global megahits in "1"; national hits count: this user's library is largely Dutch).
     Use `"*|<artist and title words>"` for loose files in the library root (their file name
     holds the artist) or to match in any folder.
   - `root_tier`: default tier for loose root files (2: this library's root is a singles collection).
   - `obscure`: path fragments forced to tier 4 (live versions, remixes, medleys, full-album rips, parodies).
   - `lowest`: path fragments forced to tier 5 (spoken word, comedy, lessons, TV).
   - `sample` (only when starting): about 30-40 well-known songs, one per kind, chosen for
     what they test. Cover: rock, pop, 60s, hip-hop/rap, eurodance, hardcore/gabber,
     electronic, dance, soul, funk, folk/acoustic, singer-songwriter ballad, chanson,
     Dutch-language pop and levenslied, kids' choir, instrumentals (rock, electronic,
     bagpipes), a waltz or other 3/4 song, a 6/8 jig, a live recording, a non-English
     language, one spoken-word track and one long talk-over-music track.
3. Run the generator:

   ```
   python .claude/skills/prioritize-library/prioritize.py "<library>" "<out>/priorities.json" "<out>/queue.txt"
   ```

   It prints the count per tier and any sample paths it could not find (fix those).
   Within a tier, songs alternate by genre and artist; loose root files are spread over
   six "singles" buckets so they mix in rather than come in one block. A second copy of the
   same file name (same artist and title, in any folder) drops to tier 4.
4. Check the head of `queue.txt` makes sense, and tell the user the order in a few lines.

A running `blooper library` re-reads `queue.txt` before every song, so regenerating
the queue takes effect immediately without restarting the batch.
