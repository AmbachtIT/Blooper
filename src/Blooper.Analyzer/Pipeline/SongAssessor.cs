using Blooper.Core;

namespace Blooper.Analyzer.Pipeline;

/// <summary>
/// Song complexity and analysis confidence.
/// </summary>
/// <remarks>
/// <para>
/// Complexity scores map measured values onto 0..1 with linear ramps between two
/// anchors (value at "simple" -> 0, value at "complex" -> 1, clamped). The anchors are
/// judgment calls for popular music, listed next to each metric below; the raw values
/// are stored in the Metrics dictionaries so the mapping can be revisited.
/// </para>
/// <para>
/// Confidence cannot be measured against ground truth here. Each component uses the
/// best available signal: model probabilities (beat_this, Whisper), fit or margin
/// measures (key, chords, chapters), or internal consistency (bars, separation).
/// </para>
/// </remarks>
public static class SongAssessor
{
    // A 16th-note slot counts as played when its onset strength reaches this fraction
    // of the stem's 95th-percentile onset.
    public const double OnsetThreshold = 0.5;

    private static readonly string[] RhythmStems = ["drums", "bass", "other", "guitar", "piano"];

    // ---------------------------------------------------------------- complexity

    /// <summary>Harmonic + rhythmic complexity over a set of beats (a chapter or the song).</summary>
    public static Complexity AssessSection(
        BeatFeatures features, ChordAnalysis chords, ScaleCandidate? key,
        IReadOnlyList<int> beats, int beatsPerMeasure, double bpm,
        IReadOnlySet<string>? audibleStems = null)
    {
        var metrics = new Dictionary<string, double>();
        var harmonic = Harmonic(chords, key, beats, beatsPerMeasure, metrics);
        var rhythmic = Rhythmic(features, beats, beatsPerMeasure, bpm, audibleStems, metrics);
        return new Complexity(Mean(harmonic, rhythmic), harmonic, rhythmic, null, null) { Metrics = metrics };
    }

    /// <summary>Song complexity: harmonic, rhythmic, structural and (with timed lyrics) lyrical.</summary>
    public static Complexity AssessSong(
        BeatFeatures features, ChordAnalysis chords, ScaleCandidate? key,
        MeasureGrid grid, IReadOnlyList<Chapter> chapters, Lyrics? lyrics,
        IReadOnlySet<string>? audibleStems = null)
    {
        var allBeats = Enumerable.Range(0, features.Count).ToList();
        var section = AssessSection(features, chords, key, allBeats, grid.BeatsPerMeasure, grid.Bpm, audibleStems);
        var metrics = new Dictionary<string, double>(section.Metrics);

        // Structure: distinct section types 2 -> 0, 7 -> 1; chapters 4 -> 0, 12 -> 1;
        // share of chapters that aren't whole 4-bar phrases 0 -> 0, 1 -> 1.
        var distinct = chapters.Select(c => c.Label).Distinct().Count();
        var irregular = chapters.Count == 0 ? 0 : chapters.Count(c => c.Measures.Count(m => !m.Pickup) % 4 != 0) / (double)chapters.Count;
        metrics["distinct_sections"] = distinct;
        metrics["chapters"] = chapters.Count;
        metrics["irregular_chapter_share"] = irregular;
        metrics["beats_per_measure"] = grid.BeatsPerMeasure;
        var structural = Mean(Ramp(distinct, 2, 7), Ramp(chapters.Count, 4, 12), irregular);

        var song = new Complexity(0, section.Harmonic, section.Rhythmic, structural, null) { Metrics = metrics };
        return WithLyrics(song, lyrics);
    }

    /// <summary>Recompute the lyrical part (and the overall score) for new lyrics.</summary>
    public static Complexity WithLyrics(Complexity complexity, Lyrics? lyrics)
    {
        var metrics = new Dictionary<string, double>(complexity.Metrics);
        metrics.Remove("words_per_minute_sung");

        // Lyrics: sung words per minute while singing, 80 -> 0, 200 -> 1.
        double? lyrical = null;
        var timedLines = lyrics?.Lines.Where(l => l.Start is not null && l.End is not null && l.Words.Count > 0).ToList() ?? [];
        var singingMinutes = timedLines.Sum(l => (l.End!.Value - l.Start!.Value).TotalMinutes);
        if (singingMinutes > 0)
        {
            var wpm = timedLines.Sum(l => l.Words.Count) / singingMinutes;
            metrics["words_per_minute_sung"] = wpm;
            lyrical = Ramp(wpm, 80, 200);
        }

        var parts = new List<double> { complexity.Harmonic, complexity.Rhythmic };
        if (complexity.Structural is { } st) parts.Add(st);
        if (lyrical is { } ly) parts.Add(ly);
        return complexity with { Overall = parts.Average(), Lyrical = lyrical, Metrics = metrics };
    }

    /// <summary>Replace the lyrics component (and the overall score) for new lyrics.</summary>
    public static Confidence WithLyrics(Confidence confidence, Lyrics? lyrics)
    {
        var components = new Dictionary<string, ConfidenceScore>(confidence.Components);
        components.Remove("lyrics");
        if (lyrics is not null) components["lyrics"] = LyricsConfidence(lyrics);
        return Combine(components);
    }

    private static Confidence Combine(Dictionary<string, ConfidenceScore> components)
    {
        if (components.Count == 0) return new Confidence(0, components);
        var weakest = components.MinBy(kv => kv.Value.Score);
        return new Confidence(components.Values.Average(v => v.Score), components) { Weakest = weakest.Key };
    }

    private static double Harmonic(
        ChordAnalysis chords, ScaleCandidate? key, IReadOnlyList<int> beats, int beatsPerMeasure,
        Dictionary<string, double> metrics)
    {
        var labels = beats.Where(i => i < chords.BeatLabels.Count).Select(i => chords.BeatLabels[i]).ToList();
        var played = labels.Where(l => l != ChordDetector.NoChord).ToList();
        if (played.Count == 0)
        {
            metrics["distinct_chords"] = 0;
            return 0;
        }

        var changes = 0;
        for (var i = 1; i < labels.Count; i++)
            if (labels[i] != labels[i - 1] && labels[i] != ChordDetector.NoChord && labels[i - 1] != ChordDetector.NoChord)
                changes++;
        var bars = Math.Max(1.0, labels.Count / (double)beatsPerMeasure);
        var diatonic = key is null ? null : DiatonicChords(key.Scale);
        var outside = diatonic is null ? 0 : played.Count(l => !diatonic.Contains(l)) / (double)played.Count;

        metrics["distinct_chords"] = played.Distinct().Count();
        metrics["chord_changes_per_bar"] = changes / bars;
        metrics["non_diatonic_share"] = outside;

        // Distinct chords 3 -> 0, 12 -> 1; changes per bar 0 -> 0, 2 -> 1;
        // beats on chords outside the key 0 -> 0, 40% -> 1.
        return Mean(
            Ramp(played.Distinct().Count(), 3, 12),
            Ramp(changes / bars, 0, 2),
            Ramp(outside, 0, 0.4));
    }

    private static double Rhythmic(
        BeatFeatures features, IReadOnlyList<int> beats, int beatsPerMeasure, double bpm,
        IReadOnlySet<string>? audibleStems, Dictionary<string, double> metrics)
    {
        var densities = new List<double>();
        var syncopations = new List<double>();
        foreach (var stem in RhythmStems)
        {
            // Onset strength is normalized per stem, so a silent stem's bleed would look busy.
            if (audibleStems is not null && !audibleStems.Contains(stem)) continue;
            if (!features.Onsets16.TryGetValue(stem, out var rows)) continue;
            var slots = beats.Where(i => i < rows.Length).SelectMany(i => rows[i].Select((v, k) => (v, k))).ToList();
            if (slots.Count == 0) continue;
            var active = slots.Where(s => s.v >= OnsetThreshold).ToList();
            var density = active.Count / (double)slots.Count;
            // Hits on the "e" and "a" 16ths (positions 1 and 3) are the syncopated ones.
            var offbeat = active.Count == 0 ? 0 : active.Count(s => s.k is 1 or 3) / (double)active.Count;
            metrics[$"{stem}_onset_density"] = density;
            metrics[$"{stem}_sixteenth_offbeat_share"] = offbeat;
            densities.Add(density);
            syncopations.Add(offbeat);
        }

        metrics["bpm"] = bpm;
        // Tempo 70 -> 0, 180 -> 1; share of 16th slots played 0.25 -> 0, 0.75 -> 1;
        // share of hits on e/a 16ths 0 -> 0, 40% -> 1. Odd meters add 0.15.
        var parts = new List<double> { Ramp(bpm, 70, 180) };
        if (densities.Count > 0)
        {
            parts.Add(Ramp(densities.Average(), 0.25, 0.75));
            parts.Add(Ramp(syncopations.Average(), 0, 0.4));
        }
        var meterBonus = beatsPerMeasure == 4 ? 0 : 0.15;
        return Math.Min(1, parts.Average() + meterBonus);
    }

    /// <summary>Major/minor triads that belong to the key (natural minor plus its major V).</summary>
    internal static HashSet<string> DiatonicChords(Scale key)
    {
        var tonic = Array.IndexOf(ScaleDetector.TonicNames, key.Tonic);
        if (tonic < 0) return [];
        (int Offset, bool Minor)[] degrees = key.Mode == "minor"
            ? [(0, true), (3, false), (5, true), (7, true), (7, false), (8, false), (10, false)]
            : [(0, false), (2, true), (4, true), (5, false), (7, false), (9, true)];
        return degrees.Select(d => ScaleDetector.TonicNames[(tonic + d.Offset) % 12] + (d.Minor ? "m" : "")).ToHashSet();
    }

    // ---------------------------------------------------------------- confidence

    public static Confidence AssessConfidence(
        MeasureGrid grid,
        StemSet stems,
        IReadOnlyList<ScaleCandidate> scales,
        ChordAnalysis chords,
        SegmentationDiagnostics? segmentation,
        Lyrics? lyrics)
    {
        var components = new Dictionary<string, ConfidenceScore>();
        components["beats"] = BeatConfidence(grid);
        if (StemConfidence(stems) is { } s) components["stems"] = s;
        components["key"] = KeyConfidence(scales);
        components["chords"] = ChordConfidence(chords);
        if (segmentation is not null && ChapterConfidence(segmentation) is { } c) components["chapters"] = c;
        if (lyrics is not null) components["lyrics"] = LyricsConfidence(lyrics);
        return Combine(components);
    }

    internal static ConfidenceScore BeatConfidence(MeasureGrid grid)
    {
        var metrics = new Dictionary<string, double> { ["bar_consistency"] = grid.BarConsistency };
        if (grid.BeatConfidence is { } b) metrics["beat_probability"] = b;
        if (grid.DownbeatConfidence is { } d) metrics["downbeat_probability"] = d;

        // The network is overconfident on its own (0.93 for half-bar downbeats on a
        // bare drum loop), so the score is also bounded by how regular the bars are,
        // and capped at 0.5 when the meter had to be assumed.
        if (grid.FreeTime)
            return new ConfidenceScore(0, "no musical pulse found: measures are a fixed 60 BPM placeholder") { Metrics = metrics };

        var network = grid.BeatConfidence is { } bb && grid.DownbeatConfidence is { } dd ? (bb + dd) / 2 : 0.75;
        var score = Math.Min(network, grid.BarConsistency);
        var basis = "beat_this probability at the chosen beats/downbeats, bounded by bar regularity";
        if (grid.AssumedFourFour)
        {
            score = Math.Min(score, 0.5);
            basis += "; downbeats only every 1-2 beats, 4/4 was assumed";
        }
        return new ConfidenceScore(score, basis) { Metrics = metrics };
    }

    internal static ConfidenceScore? StemConfidence(StemSet stems)
    {
        if (stems.UnassignedRatio is not { } u) return null;
        // 0% unassigned -> 1, 5% or more -> 0.
        return new ConfidenceScore(
            1 - Ramp(u, 0, 0.05),
            "share of the instrumental the instrument model could not assign to a stem (no reference stems to compare with)")
        {
            Metrics = new Dictionary<string, double> { ["unassigned_ratio"] = u },
        };
    }

    internal static ConfidenceScore KeyConfidence(IReadOnlyList<ScaleCandidate> scales)
    {
        if (scales.Count == 0) return new ConfidenceScore(0, "no key candidates");
        var best = scales[0].Fitness;
        var margin = scales.Count > 1 ? best - scales[1].Fitness : best;
        // Profile correlation 0 -> 0, 0.8 -> 1, times the lead over the runner-up 0 -> 0, 0.15 -> 1.
        return new ConfidenceScore(
            Ramp(best, 0, 0.8) * Ramp(margin, 0, 0.15),
            "key-profile correlation of the best key and its lead over the second best")
        {
            Metrics = new Dictionary<string, double> { ["best_fitness"] = best, ["margin"] = margin },
        };
    }

    internal static ConfidenceScore ChordConfidence(ChordAnalysis chords)
    {
        var fits = chords.BeatFit.Where(f => !double.IsNaN(f)).ToList();
        if (fits.Count == 0) return new ConfidenceScore(0, "no chords detected");
        var mean = fits.Average();
        // Mean chroma-template similarity 0.55 -> 0, 0.9 -> 1.
        return new ConfidenceScore(
            Ramp(mean, 0.55, 0.9),
            "how well each beat's pitch content matches its chord's triad (major/minor triads only)")
        {
            Metrics = new Dictionary<string, double> { ["mean_template_similarity"] = mean, ["chord_beats"] = fits.Count },
        };
    }

    internal static ConfidenceScore? ChapterConfidence(SegmentationDiagnostics d)
    {
        var metrics = new Dictionary<string, double>();
        var parts = new List<double>();

        if (d.BoundaryNovelty.Count > 0)
        {
            // Boundary novelty at the threshold -> 0, at twice the threshold -> 1.
            var strength = d.BoundaryNovelty.Average(n => Ramp(n, d.DistanceThreshold, 2 * d.DistanceThreshold));
            metrics["mean_boundary_novelty"] = d.BoundaryNovelty.Average();
            metrics["boundary_strength"] = strength;
            parts.Add(strength);
        }

        var n = d.Distances.GetLength(0);
        var same = new List<double>();
        var different = new List<double>();
        for (var i = 0; i < n; i++)
            for (var j = 0; j < i; j++)
                (d.Distances[i, j] < d.LabelThreshold ? same : different).Add(d.Distances[i, j]);
        if (n > 1)
        {
            // How far every pair sits from the label threshold: 0 at the threshold,
            // 1 when all pairs are at least 0.3 away from it on their side.
            var gaps = same.Select(x => d.LabelThreshold - x).Concat(different.Select(x => x - d.LabelThreshold)).ToList();
            var clearance = Ramp(gaps.Min(), 0, 0.3);
            metrics["label_clearance"] = gaps.Min();
            parts.Add(clearance);
        }

        if (parts.Count == 0) return null;
        return new ConfidenceScore(
            parts.Average(),
            "strength of the chosen chapter boundaries and how clearly chapters fall into same/different sections")
        {
            Metrics = metrics,
        };
    }

    internal static ConfidenceScore LyricsConfidence(Lyrics lyrics)
    {
        var probs = lyrics.Lines.SelectMany(l => l.Words).Where(w => w.Probability is not null).Select(w => w.Probability!.Value).ToList();
        var metrics = new Dictionary<string, double> { ["lines"] = lyrics.Lines.Count };
        if (probs.Count > 0) metrics["mean_word_probability"] = probs.Average();
        var timedShare = lyrics.Lines.Count == 0 ? 0 : lyrics.Lines.Count(l => l.Start is not null) / (double)lyrics.Lines.Count;
        metrics["timed_line_share"] = timedShare;

        switch (lyrics.Origin)
        {
            case LyricsOrigin.Transcribed:
                return new ConfidenceScore(
                    probs.Count > 0 ? probs.Average() : 0,
                    "Whisper's mean word probability (wordless singing is not transcribed and not counted)")
                { Metrics = metrics };
            case LyricsOrigin.FileAligned:
                var matched = lyrics.MatchedFraction ?? 0;
                metrics["matched_fraction"] = matched;
                return new ConfidenceScore(
                    matched * timedShare,
                    "share of the file's words matched to recognized words, times the share of lines that got timing")
                { Metrics = metrics };
            default:
                return new ConfidenceScore(1.0, "user-supplied lyrics file, taken as correct (not verified against the audio)")
                { Metrics = metrics };
        }
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>0 at <paramref name="low"/>, 1 at <paramref name="high"/>, linear in between, clamped.</summary>
    internal static double Ramp(double value, double low, double high)
        => Math.Clamp((value - low) / (high - low), 0, 1);

    private static double Mean(params double[] values) => values.Average();
}
