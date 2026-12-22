using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// Lists of people uploaded in All contacts as a CSV (a name and a phone number per row, e.g. the radiology register).
    /// Each list keeps one row per number; uploading the same list again adds the new numbers and refreshes the names.
    /// </summary>
    public static class UploadedLists
    {
        public const int MaxRows = 20000;

        public record Row(string Name, string Phone, string? Note, DateTime? LastVisitAt);

        public record Parsed(List<Row> Rows, int Bad, int Repeats, string? Problem);

        public record Result(int Added, int Updated, int Bad, int Repeats, int Total);

        /// <summary>A list name people can read: trimmed, single spaces, up to 80 characters.</summary>
        public static string? CleanName(string? name)
        {
            var n = string.Join(' ', (name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return n.Length is < 2 or > 80 ? null : n;
        }

        /// <summary>Splits CSV text into rows of cells (quotes, commas and new lines inside quotes handled).</summary>
        public static List<List<string>> Cells(string text)
        {
            var rows = new List<List<string>>();
            var row = new List<string>();
            var cell = new StringBuilder();
            var quoted = false;
            for (var i = 0; i < text.Length; i++)
            {
                var ch = text[i];
                if (quoted)
                {
                    if (ch == '"' && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                    else if (ch == '"') quoted = false;
                    else cell.Append(ch);
                    continue;
                }
                switch (ch)
                {
                    case '"' when cell.Length == 0: quoted = true; break;
                    case ',' or ';' or '\t': row.Add(cell.ToString().Trim()); cell.Clear(); break;
                    case '\r': break;
                    case '\n':
                        row.Add(cell.ToString().Trim()); cell.Clear();
                        if (row.Any(c => c.Length > 0)) rows.Add(row);
                        row = new List<string>();
                        break;
                    case '\uFEFF': break;
                    default: cell.Append(ch); break;
                }
            }
            row.Add(cell.ToString().Trim());
            if (row.Any(c => c.Length > 0)) rows.Add(row);
            return rows;
        }

        private static int Col(List<string> head, params string[] words) =>
            head.FindIndex(h => words.Any(w => h.Contains(w, StringComparison.OrdinalIgnoreCase)));

        /// <summary>Names in capitals (as registers write them) become "Ayan Babu"; mixed case is kept as written.</summary>
        public static string Tidy(string name)
        {
            var n = string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (n.Length > 120) n = n[..120];
            return n.Any(char.IsLower) ? n : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(n.ToLowerInvariant());
        }

        /// <summary>
        /// Reads the CSV: the first row names the columns (a phone column such as Phone, Mobile, Contact or Number is
        /// needed; Name, Referred by / Note and Last visit / Date are used when there). Bad numbers are counted and left out;
        /// a number twice keeps its first row (put the newest first).
        /// </summary>
        public static Parsed Parse(string text)
        {
            var all = Cells(text ?? "");
            if (all.Count < 2) return new(new(), 0, 0, "The file needs a first row with column names and at least one person.");
            var head = all[0];
            var phone = Col(head, "phone", "mobile", "contact", "number", "whatsapp");
            if (phone < 0) return new(new(), 0, 0, "No phone column found. Name a column Phone, Mobile or Contact.");
            var name = head.FindIndex(h => h.Equals("name", StringComparison.OrdinalIgnoreCase));
            if (name < 0) name = Col(head, "patient name", "name");
            var note = Col(head, "referred", "referrer", "note");
            var visit = Col(head, "last visit", "visit", "date");
            if (all.Count - 1 > MaxRows) return new(new(), 0, 0, $"Up to {MaxRows:N0} people at a time. Split the file.");

            var rows = new List<Row>();
            var seen = new HashSet<string>();
            int bad = 0, repeats = 0;
            foreach (var r in all.Skip(1))
            {
                string at(int i) => i >= 0 && i < r.Count ? r[i] : "";
                var p = LeadInbox.NormalizePhone(at(phone));
                if (p == null || p[^10] < '6') { bad++; continue; }
                p = p[^10..];
                if (!seen.Add(p)) { repeats++; continue; }
                var n = Tidy(at(name));
                var nt = at(note);
                if (nt.StartsWith("self", StringComparison.OrdinalIgnoreCase)) nt = "";
                DateTime? v = DateTime.TryParse(at(visit), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : null;
                rows.Add(new Row(n, p, nt.Length == 0 ? null : (nt.Length > 200 ? nt[..200] : nt), v));
            }
            return new(rows, bad, repeats, rows.Count == 0 ? "No valid 10-digit Indian mobile numbers found." : null);
        }

        /// <summary>Adds the rows to the list (new numbers) and refreshes name, note and visit of numbers already on it.</summary>
        public static async Task<Result> SaveAsync(IMarketingDbContext db, string list, IReadOnlyList<Row> rows, bool consent, string by, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var have = await db.UploadedContacts.Where(u => u.ListName == list).ToDictionaryAsync(u => u.Phone, ct);
            int added = 0, updated = 0;
            foreach (var r in rows)
            {
                if (have.TryGetValue(r.Phone, out var u))
                {
                    if (r.Name.Length > 0) u.Name = r.Name;
                    u.Note = r.Note ?? u.Note;
                    if (r.LastVisitAt != null && (u.LastVisitAt == null || r.LastVisitAt > u.LastVisitAt)) u.LastVisitAt = r.LastVisitAt;
                    if (consent) u.Consent = true;
                    u.UpdatedAt = now;
                    updated++;
                }
                else
                {
                    var n = new UploadedContact { ListName = list, Name = r.Name, Phone = r.Phone, Note = r.Note, LastVisitAt = r.LastVisitAt, Consent = consent, CreatedAt = now, UpdatedAt = now, CreatedBy = by };
                    db.UploadedContacts.Add(n);
                    have[r.Phone] = n;
                    added++;
                }
            }
            await db.SaveChangesAsync(ct);
            return new Result(added, updated, 0, 0, have.Count);
        }
    }
}
