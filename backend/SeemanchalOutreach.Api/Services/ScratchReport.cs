using System.Text.Json;
using System.Text.RegularExpressions;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// All contacts → Scratch report: publicly listed business contacts across the districts the hospital serves. The rules
    /// that keep it to numbers offered to the public (never personal mobiles), and the shapes the screens and Claude use.
    /// </summary>
    public static class ScratchReport
    {
        public static readonly string[] Districts = { "Purnia", "Kishanganj", "Katihar", "Araria", "Madhepura", "Uttar Dinajpur", "Malda" };

        public static readonly (string Key, string Label)[] Types =
        {
            ("doctor", "Doctor / clinic"), ("nursing_home", "Nursing home / hospital"), ("pharmacy", "Medical store"), ("lab", "Lab / X-ray / USG"),
            ("rmp", "RMP / village clinic"), ("ambulance", "Ambulance"), ("shop", "Shop / business"), ("other", "Other public service"),
        };

        public static readonly (string Key, string Label)[] Statuses =
        {
            ("review", "To check"), ("new", "Not called"), ("interested", "Interested"), ("callback", "Call back"), ("not_interested", "Not interested"),
            ("wrong", "Wrong number"), ("closed", "Closed down"), ("partner", "Partner"),
        };

        public static readonly (string Key, string Label)[] Sources =
        {
            ("listings", "Justdial, IndiaMART pages"), ("government", "Government health facility lists"), ("websites", "Clinics' own websites, pages"),
            ("signboards", "Photos of signboards (team uploads)"), ("lists", "A list someone gives us"),
        };

        public static string TypeLabel(string k) => Types.FirstOrDefault(t => t.Key == k).Label ?? k;
        public static string StatusLabel(string k) => Statuses.FirstOrDefault(t => t.Key == k).Label ?? k;

        /// <summary>The district as listed here, matched loosely ("purnea", "Dinajpur Uttar", "katihar dist").</summary>
        public static string? District(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            var t = Regex.Replace(s.ToLowerInvariant(), @"[^a-z]", "");
            if (t.Contains("purni") || t.Contains("purnea")) return "Purnia";
            if (t.Contains("kishan")) return "Kishanganj";
            if (t.Contains("katih")) return "Katihar";
            if (t.Contains("araria")) return "Araria";
            if (t.Contains("madhep")) return "Madhepura";
            if (t.Contains("dinaj")) return "Uttar Dinajpur";
            if (t.Contains("malda") || t.Contains("maldah")) return "Malda";
            return null;
        }

        /// <summary>
        /// A listed number, kept as 91XXXXXXXXXX for a mobile or 0 and the STD code for a landline ("06454 222333").
        /// Null when it isn't a whole Indian number.
        /// </summary>
        public static string? Phone(string? s)
        {
            var d = Regex.Replace(s ?? "", @"\D", "");
            if (d.Length == 12 && d.StartsWith("91") && "6789".Contains(d[2])) return d;
            // 0 and 10 digits: a mobile when it starts 07, 08 or 09; 06… and 03… are Bihar and Bengal landline STD codes.
            if (d.Length == 11 && d.StartsWith("0") && "789".Contains(d[1])) return "91" + d[1..];
            if (d.Length == 10 && "6789".Contains(d[0])) return "91" + d;
            if (d.Length is 10 or 11 && d.StartsWith("0")) return d;      // landline with STD code
            if (d.Length == 12 && d.StartsWith("91") && !"6789".Contains(d[2])) return "0" + d[2..]; // +91 and a landline
            return null;
        }

        public static string ShowPhone(string p) => p.StartsWith("91") && p.Length == 12 ? $"+91 {p[2..7]} {p[7..]}" : p.StartsWith("0") && p.Length >= 10 ? $"{p[..5]} {p[5..]}" : p;

        private static readonly Regex Personal = new(@"facebook|fb\.com|instagram|whatsapp|wa\.me|chat\.whatsapp|telegram|truecaller|sharechat|people\s*search|personal|friend|relative|\bgroups?\s+(post|chat|member)", RegexOptions.IgnoreCase);

        /// <summary>Why a row can't go in, or null. Only business numbers offered to the public, each with where it came from.</summary>
        public static string? Refuse(string? name, string? type, string? source, string? sourceUrl)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Trim().Length < 2) return "No name of the clinic, shop or centre.";
            if (Types.All(t => t.Key != type)) return "Pick a type: " + string.Join(", ", Types.Select(t => t.Key)) + ".";
            if (string.IsNullOrWhiteSpace(source)) return "Say where the number is listed.";
            if (Personal.IsMatch(source) || (sourceUrl != null && Personal.IsMatch(sourceUrl)))
                return "Looks like a personal number from social media or a chat group: kept out. Only numbers a business lists for the public.";
            if (sourceUrl != null && !(Uri.TryCreate(sourceUrl, UriKind.Absolute, out var u) && (u.Scheme == "https" || u.Scheme == "http"))) return "The source link isn't a web address.";
            return null;
        }

        public sealed record Src(string Label, string? Url, DateTime At);
        public sealed record Hist(DateTime At, string By, string Text);

        public static List<Src> SourcesOf(ScratchContact c)
        {
            if (string.IsNullOrEmpty(c.SourcesJson)) return new() { new Src(c.Source, c.SourceUrl, c.CreatedAt) };
            try { return JsonSerializer.Deserialize<List<Src>>(c.SourcesJson) ?? new(); } catch (JsonException) { return new(); }
        }

        public static List<Hist> HistoryOf(ScratchContact c)
        {
            if (string.IsNullOrEmpty(c.HistoryJson)) return new();
            try { return JsonSerializer.Deserialize<List<Hist>>(c.HistoryJson) ?? new(); } catch (JsonException) { return new(); }
        }

        public static void AddHistory(ScratchContact c, string by, string text)
        {
            var h = HistoryOf(c);
            h.Insert(0, new Hist(DateTime.UtcNow, by, text));
            c.HistoryJson = JsonSerializer.Serialize(h.Take(60));
        }

        public static void AddSource(ScratchContact c, string label, string? url)
        {
            var s = SourcesOf(c);
            if (s.Any(x => string.Equals(x.Label, label, StringComparison.OrdinalIgnoreCase) && x.Url == url)) return;
            s.Add(new Src(label, url, DateTime.UtcNow));
            c.SourcesJson = JsonSerializer.Serialize(s.Take(12));
        }

        public static Dictionary<string, int> ProgressOf(ScratchRun r)
        {
            if (string.IsNullOrEmpty(r.ProgressJson)) return new();
            try { return JsonSerializer.Deserialize<Dictionary<string, int>>(r.ProgressJson) ?? new(); } catch (JsonException) { return new(); }
        }

        public static string? Clip(string? s, int n) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length > n ? s.Trim()[..n] : s.Trim();
    }
}
