using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// The consent register (India's data protection rules, fully in force from 13 May 2027): for each number, whether
    /// they agreed to WhatsApp messages, to marketing, and to being shared with another centre, with how and when.
    /// Every change is a new row; nothing is overwritten.
    /// </summary>
    public static class Consents
    {
        public static readonly (string Key, string Label, string What)[] Kinds =
        {
            ("whatsapp", "WhatsApp messages", "Replies, reminders, feedback and follow-ups about their own visits"),
            ("marketing", "Marketing", "Broadcasts, camp invites and wishes"),
            ("share", "Sharing with other centres", "Sending their details to another centre of the chain"),
        };
        public static bool IsKind(string? k) => k != null && Kinds.Any(x => x.Key == k);

        public static readonly (string Key, string Label)[] Sources =
        {
            ("wrote_first", "Wrote to the hospital first"), ("stop", "Wrote STOP"), ("desk", "Recorded by the desk"),
            ("call", "Said so on a call"), ("form", "Filled a form"), ("booking", "When booking"), ("import", "Uploaded list"),
            ("erase", "Asked for their data to be erased"), ("wrote_again", "Wrote again after stopping"),
        };
        public static string SourceLabel(string s) => Sources.FirstOrDefault(x => x.Key == s).Label ?? s;

        public static void Add(IMarketingDbContext db, string phone, Guid? leadId, string kind, bool given, string source, string? note, string? by)
        {
            note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
            if (note != null && note.Length > 300) note = note[..300];
            db.ConsentRecords.Add(new ConsentRecord { Phone = phone, LeadId = leadId, Kind = kind, Given = given, Source = source, Note = note, By = by, At = DateTime.UtcNow });
        }

        /// <summary>STOP: no to WhatsApp messages and to marketing, at once.</summary>
        public static void Stopped(IMarketingDbContext db, string phone, Guid? leadId, string? text)
        {
            Add(db, phone, leadId, "whatsapp", false, "stop", text, null);
            Add(db, phone, leadId, "marketing", false, "stop", text, null);
        }

        /// <summary>
        /// Someone writes in: a first message is a yes to WhatsApp replies about their own care (not to marketing);
        /// writing again after STOP is a yes again. Nothing is added when a yes is already the latest answer.
        /// </summary>
        public static async Task WroteAsync(IMarketingDbContext db, string phone, Guid? leadId, bool afterStop, CancellationToken ct)
        {
            var last = await db.ConsentRecords.Where(c => c.Phone == phone && c.Kind == "whatsapp").OrderByDescending(c => c.At).Select(c => (bool?)c.Given).FirstOrDefaultAsync(ct);
            if (db.ConsentRecords.Local.Any(c => c.Phone == phone && c.Kind == "whatsapp")) return;
            if (last == true) return;
            if (last == false && !afterStop) return;
            Add(db, phone, leadId, "whatsapp", true, last == false ? "wrote_again" : "wrote_first", null, null);
        }

        public sealed record State(string Kind, string Label, string What, bool? Given, string? Source, string? SourceLabel, DateTime? At, string? By, string? Note);

        /// <summary>The current answer for each kind (null = no record yet), and the full history, newest first.</summary>
        public static async Task<(List<State> Now, List<ConsentRecord> History)> ForAsync(IMarketingDbContext db, string phone, CancellationToken ct)
        {
            var rows = await db.ConsentRecords.AsNoTracking().Where(c => c.Phone == phone).OrderByDescending(c => c.At).Take(200).ToListAsync(ct);
            var now = Kinds.Select(k =>
            {
                var r = rows.FirstOrDefault(x => x.Kind == k.Key);
                return new State(k.Key, k.Label, k.What, r?.Given, r?.Source, r == null ? null : SourceLabel(r.Source), r?.At, r?.By, r?.Note);
            }).ToList();
            return (now, rows);
        }

        /// <summary>Numbers whose latest answer to marketing is no (left out of broadcasts, though reminders still go).</summary>
        public static async Task<HashSet<string>> MarketingNoAsync(IMarketingDbContext db, CancellationToken ct)
        {
            var rows = await db.ConsentRecords.AsNoTracking().Where(c => c.Kind == "marketing").Select(c => new { c.Phone, c.Given, c.At }).ToListAsync(ct);
            return rows.GroupBy(r => r.Phone).Where(g => !g.OrderByDescending(r => r.At).First().Given).Select(g => g.Key).ToHashSet();
        }

        /// <summary>For a list of numbers: who has a current yes to marketing.</summary>
        public static async Task<HashSet<string>> MarketingYesAsync(IMarketingDbContext db, IReadOnlyCollection<string> phones, CancellationToken ct)
        {
            var rows = await db.ConsentRecords.AsNoTracking().Where(c => c.Kind == "marketing" && phones.Contains(c.Phone))
                .Select(c => new { c.Phone, c.Given, c.At }).ToListAsync(ct);
            return rows.GroupBy(r => r.Phone).Where(g => g.OrderByDescending(r => r.At).First().Given).Select(g => g.Key).ToHashSet();
        }
    }
}
