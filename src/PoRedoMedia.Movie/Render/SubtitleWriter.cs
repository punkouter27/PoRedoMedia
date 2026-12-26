using System.Globalization;
using System.Text;

namespace PoRedoMedia.Movie.Render;

/// <summary>One clip's spoken words and where the clip starts on the finished timeline.</summary>
public sealed record TimedCaptionSegment(TimeSpan Offset, IReadOnlyList<WordTiming> Words, string FallbackText, TimeSpan Duration);

/// <summary>
/// Builds word-synced caption chunks shared by SRT, VTT and ASS burned-in subtitles.
/// Pure and deterministic so every subtitle format stays aligned with the same audio timings.
/// </summary>
public static class SubtitleWriter
{
    private const int MaxWordsPerChunk = 6;
    private const int MaxCharsPerChunk = 42;

    public static IReadOnlyList<(TimeSpan Start, TimeSpan End, string Text)> GroupChunks(
        IReadOnlyList<WordTiming> words, string fallbackText, TimeSpan duration)
    {
        var list = words.Count > 0
            ? words
            : duration > TimeSpan.Zero && !string.IsNullOrWhiteSpace(fallbackText)
                ? WordTiming.Spread(fallbackText, duration)
                : [];
        if (list.Count == 0)
            return [];

        var chunks = new List<(TimeSpan Start, TimeSpan End, string Text)>();
        var bucket = new List<WordTiming>(MaxWordsPerChunk);
        var chars = 0;

        void Flush()
        {
            if (bucket.Count == 0)
                return;
            var start = bucket[0].Start;
            var last = bucket[^1];
            var end = last.Start + (last.Duration > TimeSpan.FromMilliseconds(80) ? last.Duration : TimeSpan.FromMilliseconds(250));
            if (duration > TimeSpan.Zero && end > duration)
                end = duration;
            if (end <= start)
                end = start + TimeSpan.FromMilliseconds(200);
            var text = string.Join(' ', bucket.Select(w => w.Text.Trim()).Where(w => w.Length > 0));
            if (text.Length > 0)
                chunks.Add((start, end, text));
            bucket.Clear();
            chars = 0;
        }

        foreach (var word in list)
        {
            var token = word.Text.Trim();
            if (token.Length == 0)
                continue;
            var added = chars == 0 ? token.Length : chars + 1 + token.Length;
            if (bucket.Count > 0 && (bucket.Count >= MaxWordsPerChunk || added > MaxCharsPerChunk))
                Flush();
            bucket.Add(word with { Text = token });
            chars = chars == 0 ? token.Length : chars + 1 + token.Length;
            if (token[^1] is '.' or '!' or '?' or ';')
                Flush();
        }
        Flush();
        return chunks;
    }

    public static string BuildSrt(IEnumerable<TimedCaptionSegment> segments)
    {
        var sb = new StringBuilder();
        var index = 1;
        foreach (var segment in segments)
        {
            foreach (var (start, end, text) in GroupChunks(segment.Words, segment.FallbackText, segment.Duration))
            {
                sb.AppendLine(index++.ToString(CultureInfo.InvariantCulture));
                sb.Append(FormatSrtTime(segment.Offset + start))
                    .Append(" --> ")
                    .AppendLine(FormatSrtTime(segment.Offset + end));
                sb.AppendLine(text);
                sb.AppendLine();
            }
        }
        return sb.ToString();
    }

    public static string BuildVtt(IEnumerable<TimedCaptionSegment> segments)
    {
        var sb = new StringBuilder();
        sb.AppendLine("WEBVTT");
        sb.AppendLine();
        foreach (var segment in segments)
        {
            foreach (var (start, end, text) in GroupChunks(segment.Words, segment.FallbackText, segment.Duration))
            {
                sb.Append(FormatVttTime(segment.Offset + start))
                    .Append(" --> ")
                    .AppendLine(FormatVttTime(segment.Offset + end));
                sb.AppendLine(text);
                sb.AppendLine();
            }
        }
        return sb.ToString();
    }

    private static string FormatSrtTime(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return string.Create(CultureInfo.InvariantCulture, $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00},{t.Milliseconds:000}");
    }

    private static string FormatVttTime(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return string.Create(CultureInfo.InvariantCulture, $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}.{t.Milliseconds:000}");
    }
}
