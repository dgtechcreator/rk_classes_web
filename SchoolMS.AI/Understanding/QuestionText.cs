using System.Text;
using System.Text.RegularExpressions;

namespace SchoolMS.AI.Understanding;

/// <summary>
/// The question after normalising (lower case, Hindi words and digits mapped), with a record of which words have been
/// understood. Whatever is left over is reported to the user instead of being silently ignored.
/// </summary>
public sealed class QuestionText
{
    const char Used = '·';
    const string Before = @"(?<![\p{L}\p{M}\p{N}·])";
    const string After = @"(?![\p{L}\p{M}\p{N}])";

    /// <summary>The whole normalised question (never changes) - used to decide the topic.</summary>
    public string Full { get; }
    /// <summary>The question with understood words blanked out.</summary>
    public string Rest { get; private set; }

    public QuestionText(string question)
    {
        Full = Normalise(question);
        Rest = Full;
    }

    static readonly (string Hindi, string Latin)[] Words =
    {
        ("फीस", "fees"), ("शुल्क", "fees"), ("पेंडिंग", "pending"), ("बकाया", "pending"), ("बाकी", "pending"), ("जमा", "collection"), ("कलेक्शन", "collection"),
        ("उपस्थिति", "attendance"), ("हाजिरी", "attendance"), ("हाज़िरी", "attendance"), ("अनुपस्थित", "absent"), ("उपस्थित", "present"),
        ("विद्यार्थियों", "students"), ("विद्यार्थी", "students"), ("छात्रों", "students"), ("छात्र", "students"), ("बच्चों", "students"), ("बच्चे", "students"),
        ("कक्षा", "class"), ("क्लास", "class"), ("खर्चा", "expense"), ("खर्च", "expense"), ("आज", "aaj"), ("कल", "kal"), ("महीने", "mahine"), ("महीना", "mahina"),
        ("हफ्ते", "hafte"), ("साल", "saal"), ("पिछले", "pichle"), ("इस", "is"), ("रिपोर्ट", "report"), ("चार्ट", "chart"), ("रिजल्ट", "result"), ("अंक", "marks"),
        ("परीक्षा", "exam"), ("शिक्षक", "teacher"), ("अध्यापक", "teacher"), ("वेतन", "salary"), ("सैलरी", "salary"), ("जन्मदिन", "birthday"), ("कितने", "kitne"),
        ("कितना", "kitna"), ("कितनी", "kitni"), ("का", "ka"), ("की", "ki"), ("के", "ke"), ("को", "ko"), ("से", "se"), ("तक", "tak"), ("में", "me"), ("है", "hai"),
        ("हैं", "hain"), ("दिखाओ", "dikhao"), ("बताओ", "batao"), ("और", "aur"), ("नहीं", "nahi"), ("सभी", "sabhi"), ("वाइज", "wise"), ("तारीख", "tarikh"),
        ("दिन", "din"), ("मुझे", "mujhe"), ("दो", "do"), ("सबसे", "sabse"), ("ज्यादा", "jyada"), ("ज़्यादा", "jyada"), ("कम", "kam"),
    };

    static string Normalise(string question)
    {
        var s = (question ?? "").Normalize(NormalizationForm.FormC).ToLowerInvariant();
        if (s.Length > 600) s = s[..600];
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s) sb.Append(ch is >= '०' and <= '९' ? (char)('0' + (ch - '०')) : ch == '·' ? ' ' : ch);
        s = sb.ToString();
        foreach (var (hindi, latin) in Words)
            s = Regex.Replace(s, $@"(?<![\p{{L}}\p{{M}}]){hindi}(?![\p{{L}}\p{{M}}])", latin);
        s = Regex.Replace(s, @"(?<=\d),(?=\d{2,3}(\D|$))", "");            // 1,50,000 -> 150000
        s = Regex.Replace(s, @"['’]s\b", "");
        s = Regex.Replace(s, @"[^\p{L}\p{M}\p{N}\s\-/.%<>=,&₹]", " ");
        s = Regex.Replace(s, @"(?<!\d)\.|\.(?!\d)", " ");                    // keep only decimal points
        s = Regex.Replace(s, @"\b(std|standard|kaksha|grade)\b", "class");
        return Regex.Replace(s, @"\s+", " ").Trim();
    }

    public static string Bounded(string pattern) => $"{Before}(?:{pattern}){After}";

    public bool Has(string pattern) => Regex.IsMatch(Full, Bounded(pattern));
    public Match MatchFull(string pattern) => Regex.Match(Full, Bounded(pattern));
    public bool Peek(string pattern) => Regex.IsMatch(Rest, Bounded(pattern));

    /// <summary>Finds the pattern in what is not yet understood and marks it as understood.</summary>
    public bool Take(string pattern) => Take(pattern, out _);

    public bool Take(string pattern, out Match match)
    {
        match = Regex.Match(Rest, Bounded(pattern));
        if (!match.Success) return false;
        Mark(match.Index, match.Length);
        return true;
    }

    public List<Match> TakeAll(string pattern)
    {
        var found = Regex.Matches(Rest, Bounded(pattern)).ToList();
        foreach (var m in found) Mark(m.Index, m.Length);
        return found;
    }

    public void Mark(int index, int length)
    {
        var chars = Rest.ToCharArray();
        for (int i = index; i < index + length && i < chars.Length; i++)
            if (chars[i] != ' ') chars[i] = Used;
        Rest = new string(chars);
    }

    public IEnumerable<string> Leftover() =>
        Regex.Matches(Rest, @"[\p{L}\p{M}\p{N}]+").Select(m => m.Value);
}
