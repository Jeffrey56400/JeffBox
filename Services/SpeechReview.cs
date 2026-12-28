using System.Text.Json;
using static TodoApp.Services.ToolFiles;

namespace TodoApp.Services;

internal sealed record SpeechCandidate(string Text, string? Before = null, string? After = null)
{
    public override string ToString() => Before == null ? T("整段", "Phrase") + "   ·   " + Text :
        T("单词", "Word") + "   ·   " + Before + "  →  " + After;
}

internal sealed record SpeechReview(double Confidence, string Language, string[] Suspects, SpeechCandidate[] Candidates)
{
    public IEnumerable<SpeechCandidate> Ranked(string terms)
    {
        var hints = terms.Split([' ', '\t', ',', '，', ';', '；', '、'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(24).ToArray();
        return Candidates.OrderByDescending(c => hints.Count(t => c.Text.Contains(t, StringComparison.OrdinalIgnoreCase)))
            .ThenBy(c => c.Before == null);
    }

    internal static Subtitle Parse(JsonElement row, bool keepDetails = true)
    {
        var start = row.GetProperty("Start").GetInt64();
        var duration = row.GetProperty("Duration").GetInt64();
        var body = row.GetProperty("Text").GetString() ?? "";
        bool rejected = row.GetProperty("Rejected").GetBoolean() || string.IsNullOrWhiteSpace(body);
        if (string.IsNullOrWhiteSpace(body)) body = T("[请试听]", "[Review audio]");
        double score = Math.Clamp(row.GetProperty("Score").GetDouble(), 0, 1);
        var language = row.TryGetProperty("Language", out var culture) ? culture.GetString() ?? "" : "";
        var alternatives = new List<string>();
        if (keepDetails && row.TryGetProperty("Alternatives", out var options) && options.ValueKind == JsonValueKind.Array)
            foreach (var option in options.EnumerateArray().Take(11))
                if (option.ValueKind == JsonValueKind.String && option.GetString() is { Length: > 0 and <= 1024 } value &&
                    !string.IsNullOrWhiteSpace(value) && value != body && !alternatives.Contains(value)) alternatives.Add(value);

        var suspects = new List<string>();
        var candidates = new List<SpeechCandidate>();
        if (row.TryGetProperty("Words", out var tokens) && tokens.ValueKind == JsonValueKind.Array)
        {
            int offset = 0;
            foreach (var word in tokens.EnumerateArray().Take(96))
            {
                if (word.GetProperty("Text").GetString() is not { Length: > 0 } text) continue;
                int index = body.IndexOf(text, offset, StringComparison.Ordinal);
                if (index < 0) continue;
                offset = index + text.Length;
                if (word.GetProperty("Score").GetDouble() >= 0.45) continue;
                if (suspects.Count < 6 && !suspects.Contains(text)) suspects.Add(text);
                var head = body.AsSpan(0, index);
                var tail = body.AsSpan(offset);
                foreach (var variant in alternatives)
                {
                    if (variant.Length <= head.Length + tail.Length ||
                        !variant.AsSpan().StartsWith(head) || !variant.AsSpan().EndsWith(tail)) continue;
                    var replacement = variant.Substring(head.Length, variant.Length - head.Length - tail.Length);
                    if (replacement.Length > Math.Max(10, text.Length * 2) || string.IsNullOrWhiteSpace(replacement)) continue;
                    if (!candidates.Any(c => c.Text == variant)) candidates.Add(new(variant, text, replacement));
                }
            }
        }
        foreach (var variant in alternatives)
            if (!candidates.Any(c => c.Text == variant)) candidates.Add(new(variant));
        return new(start, checked(start + Math.Max(1, duration)), body, rejected || score < .55 || suspects.Count > 0)
        {
            Hints = keepDetails ? new(score, language, suspects.ToArray(), candidates.ToArray()) : null
        };
    }
}
