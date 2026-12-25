using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace BorrowMimic
{
    /// <summary>What the speech recognizer understood of a phrase. Without the recognizer there is none.</summary>
    internal class Meaning
    {
        internal string Text = "", Language;
        internal string Asks;                                  // the subject, or null when it asks for nothing
        internal HashSet<string> Says = new HashSet<string>(); // "yes", "here", "coming" ...
        internal HashSet<string> Stems = new HashSet<string>();
        internal bool Telling;                                 // they talk about a mimic: said by one, that would give it away
        internal bool Clear => Text.Length > 0;
        internal bool Is(string kind) => Asks == kind || Says.Contains(kind);
    }

    /// <summary>
    /// Finds out what a phrase asks for and what it says, with the patterns in the word files, and which phrases answer which question.
    /// No Unity code in here, tests/Choice uses it as well.
    /// </summary>
    internal class Words
    {
        private readonly List<(string Kind, Regex Pattern, Regex Joined)> _asks = new List<(string, Regex, Regex)>();
        private readonly List<(string Kind, string Sentence)> _close = new List<(string, string)>();
        private readonly List<(string Kind, Regex Pattern)> _says = new List<(string, Regex)>();

        private static readonly Dictionary<string, Words> Books = new Dictionary<string, Words>();

        /// <summary>Two letters each, as the recognizer names them.</summary>
        internal static string[] Languages => Books.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();

        internal static void Load(string folder, Action<string> problem)
        {
            Books.Clear();
            if (!Directory.Exists(folder)) { problem("The 'words' folder is missing."); return; }
            foreach (var file in Directory.GetFiles(folder, "??.txt"))
            {
                var book = new Words();
                string part = "";
                foreach (var raw in File.ReadAllLines(file))
                {
                    var line = raw.TrimStart();
                    if (line.Length == 0 || line[0] == '#') continue;
                    if (line[0] == '[') { part = line.Trim(); continue; }
                    int at = line.IndexOf(" = ", StringComparison.Ordinal);
                    try
                    {
                        if (at < 1) throw new FormatException("no ' = '");
                        string kind = line.Substring(0, at), value = line.Substring(at + 3);
                        if (part == "[asks]") book._asks.Add((kind, new Regex(value, RegexOptions.CultureInvariant), Joined(value)));
                        else if (part == "[close]") book._close.AddRange(value.Split('|').Select(s => (kind, s.Trim())));
                        else if (part == "[says]") book._says.Add((kind, new Regex(value, RegexOptions.CultureInvariant)));
                        else throw new FormatException("not below [asks], [close] or [says]");
                    }
                    catch (ArgumentException e) { problem($"{Path.GetFileName(file)}: '{line}' is not a pattern: {e.Message}"); }
                    catch (FormatException e) { problem($"{Path.GetFileName(file)}: '{line}': {e.Message}"); }
                }
                Books[Path.GetFileNameWithoutExtension(file).ToLowerInvariant()] = book;
            }
        }

        private static readonly Regex AboutMimics = new Regex(@"mimi[ck]|taklit|robot|sahte|\bfake|impost[eo]r");

        internal static Meaning Understand(string text, string language, bool laugh)
        {
            string simple = Simplify(text ?? "");
            var meaning = new Meaning { Text = simple, Language = language, Telling = AboutMimics.IsMatch(simple) };
            if (laugh) meaning.Says.Add("laugh");
            if (simple.Length == 0 || language == null || !Books.TryGetValue(language, out var book)) return meaning;
            foreach (var word in simple.Split(' ')) if (word.Length > 2) meaning.Stems.Add(word.Length > 5 ? word.Substring(0, 5) : word);
            string joined = simple.Replace(" ", "");
            meaning.Asks = book._asks.Where(a => a.Pattern.IsMatch(simple) || (a.Joined != null && a.Joined.IsMatch(joined))).Select(a => a.Kind).FirstOrDefault();
            // "Tiplar misin" is a question, but almost certainly a misheard "ziplar misin".
            if (meaning.Asks == null || General(meaning.Asks)) meaning.Asks = book.Closest(joined) ?? meaning.Asks;
            foreach (var (kind, pattern) in book._says) if (pattern.IsMatch(simple)) meaning.Says.Add(kind);
            return meaning;
        }

        /// <summary>Only that it is a question is known, not what about.</summary>
        internal static bool General(string subject) => subject == "yesno" || subject == "question";

        // The recognizer sometimes puts the gaps between words in the wrong place ("nere desin"), so longer plain patterns are tried once more without gaps.
        private static Regex Joined(string value)
        {
            var parts = value.Split('|').Where(p => p.All(c => char.IsLetterOrDigit(c) || c == ' ')).Select(p => p.Replace(" ", "")).Where(p => p.Length >= 6).ToArray();
            return parts.Length == 0 ? null : new Regex(string.Join("|", parts), RegexOptions.CultureInvariant);
        }

        private string Closest(string text)
        {
            string best = null;
            int least = int.MaxValue;
            foreach (var (kind, sentence) in _close)
            {
                int wrong = Distance(text, sentence);
                if (wrong > Math.Max(1, Math.Max(text.Length, sentence.Length) / 5) || wrong >= least) continue;
                least = wrong;
                best = kind;
            }
            return best;
        }

        // Letters to change, add or leave out.
        private static int Distance(string a, string b)
        {
            var row = Enumerable.Range(0, b.Length + 1).ToArray();
            for (int i = 1; i <= a.Length; i++)
            {
                int corner = row[0];
                row[0] = i;
                for (int j = 1; j <= b.Length; j++)
                {
                    int above = row[j];
                    row[j] = Math.Min(Math.Min(above, row[j - 1]) + 1, corner + (a[i - 1] == b[j - 1] ? 0 : 1));
                    corner = above;
                }
            }
            return row[b.Length];
        }

        internal static string Simplify(string text)
        {
            var result = new StringBuilder(text.Length);
            foreach (char raw in text)
            {
                char c = raw;
                switch (c)
                {
                    case 'ç': case 'Ç': c = 'c'; break;
                    case 'ğ': case 'Ğ': c = 'g'; break;
                    case 'ı': case 'I': case 'İ': case 'î': c = 'i'; break;
                    case 'ö': case 'Ö': c = 'o'; break;
                    case 'ş': case 'Ş': c = 's'; break;
                    case 'ü': case 'Ü': case 'û': c = 'u'; break;
                    case 'â': case 'Â': c = 'a'; break;
                    case '\'': case '’': case '\u0307': continue;
                    default: c = char.ToLowerInvariant(c); break;
                }
                if (char.IsLetterOrDigit(c)) result.Append(c);
                else if (result.Length > 0 && result[result.Length - 1] != ' ') result.Append(' ');
            }
            return result.ToString().TrimEnd();
        }

        /// <summary>What a fitting answer says, best first.</summary>
        private static readonly Dictionary<string, string[]> Answers = new Dictionary<string, string[]>
        {
            ["where"] = new[] { "here", "coming", "truck", "look" },
            ["wait"] = new[] { "waiting", "ok", "hurry" },
            ["come"] = new[] { "coming", "ok", "waiting", "no" },
            ["help"] = new[] { "coming", "ok", "here" },
            ["carry"] = new[] { "coming", "ok", "heavy" },
            ["show"] = new[] { "look", "here", "no", "yes" },
            ["real"] = new[] { "me", "yes", "laugh", "what" },
            ["who"] = new[] { "me", "here" },
            ["okay"] = new[] { "fine", "ill", "yes" },
            ["money"] = new[] { "money", "unknown" },
            ["monster"] = new[] { "fear", "ok" },
            ["thanks"] = new[] { "welcome", "ok" },
            ["sorry"] = new[] { "forgive", "ok", "laugh" },
            ["greet"] = new[] { "hello" },
            ["yesno"] = new[] { "yes", "no", "unknown" },
            ["question"] = new[] { "unknown" },
            ["jump"] = new[] { "ok", "laugh" }, ["crouch"] = new[] { "ok" }, ["light"] = new[] { "ok" },
            [""] = new[] { "ok", "yes", "laugh" } // something that asks for nothing
        };

        /// <summary>
        /// How well a phrase answers this, below 0 not at all. The best answer is one that the same player really gave to the same question.
        /// said: the phrase, askedThen: what somebody had said to them just before it, or null.
        /// </summary>
        internal static float Fit(Meaning asked, Meaning said, Meaning askedThen)
        {
            if (said == null || (!said.Clear && said.Says.Count == 0) || said.Telling) return -1f;
            float points = -1f;
            bool special = asked.Asks != null && !General(asked.Asks);
            // An answer that is a question itself, or an order, was hardly an answer.
            bool asks = said.Asks != null && !said.Says.Overlaps(Answers[""]) && !said.Says.Contains("here") && !said.Says.Contains("coming");
            if (askedThen != null && askedThen.Clear)
            {
                int shared = asked.Stems.Count(askedThen.Stems.Contains), most = Math.Max(asked.Stems.Count, askedThen.Stems.Count);
                float alike = most == 0 ? 0f : (float)shared / most;
                if (special && askedThen.Asks == asked.Asks) points = 5f + 2f * alike;
                else if (alike >= 0.5f) points = 3f + 3f * alike;
                if (asks) points -= 2f;
            }
            if (!Answers.TryGetValue(asked.Asks ?? "", out var kinds)) return points;
            for (int i = 0; i < kinds.Length; i++)
                if (said.Says.Contains(kinds[i])) { points = Math.Max(points, 0f) + 4f - 0.7f * i; break; }
            return points;
        }
    }
}
