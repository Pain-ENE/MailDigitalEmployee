using System.Text;

namespace MailDigitalEmployee.App.Services;

public static class ChineseTextRepair
{
    private static readonly Encoding Windows1252;
    private static readonly Encoding Gb18030;
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

    static ChineseTextRepair()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Windows1252 = Encoding.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        Gb18030 = Encoding.GetEncoding("GB18030", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    public static string Repair(string? value)
    {
        if (string.IsNullOrEmpty(value)) return value ?? "";

        // Repair per line and per reversible Western span, preserving normal Chinese and emoji.
        var lines = value.Split('\n');
        var changed = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var candidate = RepairSpans(lines[i]);
            if (candidate == lines[i]) continue;
            lines[i] = candidate;
            changed = true;
        }
        return changed ? string.Join('\n', lines) : value;
    }

    private static string RepairSpans(string line)
    {
        var result = new StringBuilder();
        var span = new StringBuilder();
        foreach (var ch in line)
        {
            var reversible = ch <= 255;
            if (!reversible)
            {
                try { Windows1252.GetByteCount(ch.ToString()); reversible = true; }
                catch (EncoderFallbackException) { }
            }
            if (reversible) span.Append(ch);
            else
            {
                if (span.Length > 0) { result.Append(TryRepair(span.ToString())); span.Clear(); }
                result.Append(ch);
            }
        }
        if (span.Length > 0) result.Append(TryRepair(span.ToString()));
        return result.ToString();
    }

    private static string TryRepair(string value)
    {
        var highChars = value.Count(ch => ch > 127);
        if (highChars < 2) return value;
        var originalScore = Score(value);
        var best = value;
        var bestScore = originalScore;
        foreach (var source in new[] { Windows1252, Encoding.GetEncoding("ISO-8859-1", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback) })
        {
            byte[] sourceBytes;
            try { sourceBytes = source.GetBytes(value); }
            catch (EncoderFallbackException) { continue; }
            foreach (var encoding in new[] { StrictUtf8, Gb18030 })
            {
                try
                {
                    var candidate = encoding.GetString(sourceBytes);
                    var han = candidate.Count(ch => ch is >= '\u3400' and <= '\u9FFF');
                    if (han == 0) continue;
                    // Valid UTF-8 takes precedence over GBK interpreting UTF-8 as extra Han characters.
                    if (encoding == StrictUtf8 && Score(candidate) > originalScore) return candidate;
                    // GB2312 Chinese usually consumes two high bytes; avoid rewriting accented names.
                    if (han > highChars * 0.75) continue;
                    var candidateScore = Score(candidate);
                    if (candidateScore >= bestScore + 4) { best = candidate; bestScore = candidateScore; }
                }
                catch (DecoderFallbackException) { }
            }
        }
        return best;
    }

    private static int Score(string value)
    {
        var score = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            var codePoint = rune.Value;
            if (codePoint is >= 0x3400 and <= 0x9FFF) score += 3;
            else if (codePoint is >= 0x00A0 and <= 0x00FF) score -= 2;
            else if (codePoint == 0xFFFD) score -= 8;
            else if (char.IsControl((char)codePoint) && codePoint is not '\r' and not '\n' and not '\t') score -= 4;
        }
        return score;
    }
    public static int ReadabilityScore(string value) => Score(value);
}
