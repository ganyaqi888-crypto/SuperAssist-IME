using System;
using System.Text.RegularExpressions;

namespace SuperAssist;

// Insert punctuation only. Do not normalize model numbers, decimals or words.
// Endpoints supply the strongest boundary. During speech, only mark clauses
// with a visible continuation so the partial doesn't end in a moving period.
internal static class VoicePunctuation
{
    static readonly Regex Clause = new(
        @"(?<=[\u3400-\u9fff]{4})(?=(?:但是|不过|然后|所以|接下来|另外|如果|因为|请问)[\u3400-\u9fff])",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    static readonly Regex Question = new(
        @"^(?:who|what|when|where|why|how|can you|could you|would you|do you|did you|is it|are you)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    internal static string Format(string raw, bool final)
    {
        string s = raw.Trim();
        if (s.Length == 0) return s;
        bool chinese = DraftTranslator.ToEnglish(s, TranslationMode.Auto);
        if (chinese) s = Clause.Replace(s, "，");
        if (!final || "。？！.!?,，;；、：:…".Contains(s[^1])) return s;
        if (chinese)
        {
            bool question = s[^1] is '吗' or '呢' || s.StartsWith("请问",StringComparison.Ordinal)
                || s.EndsWith("什么",StringComparison.Ordinal) || s.EndsWith("行不行",StringComparison.Ordinal)
                || s.EndsWith("好不好",StringComparison.Ordinal);
            return s + (question ? "？" : "。");
        }
        return s + (Question.IsMatch(s) ? "?" : ".");
    }
}
