# Blooper
Blooper (Bram's looper) is an app that will help me play and create music.

## Data model
* Song: The source song is a simple MP3 or WAV file
* Wave file: A single sound that can be played
* Chapter: The song will be divided into multiple chapters. Each chapter is a slice of the song with a consistent BPM and sound.

## Architecture
* Analyzer: Takes a song as input and breaks it up into chapters and tracks.

## Analyzer
* First, demucs to separate out bass and drum
* Then subdivide the song into measures
* Then, divide the song into chapters that each consist of a whole number of  measures.
* For each chapter, run demucs again to separate out all tracks
* Finally, aggregate the song into a grid with chapters and tracks.

## Stack
* Prefer C#. When C# does not have the requisite capability, invoke a command line tool. The requisite tools should be installed on startup if they are not available yet.