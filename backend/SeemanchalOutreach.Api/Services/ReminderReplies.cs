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
    /// For the Visits strip: the last visit reminder each person got, whether WhatsApp shows it read, and what they wrote
    /// back after it (yes, a new day, or a question), so the desk sees who confirmed without opening every chat.
    /// </summary>
    public static class ReminderReplies
    {
        public record Info(DateTime At, string Status, string? Reply, DateTime? RepliedAt, string Answer);

        /// <summary>Reads a reply as yes (coming), no (not coming or a new day) or other.</summary>
        public static string AnswerOf(string? text)
        {
            var t = (text ?? "").Trim().ToLowerInvariant();
            if (t.Length == 0) return "none";
            // Whole words for the short ones ("ha", "ok"), so "hai" or "book" don't read as a yes.
            var words = System.Text.RegularExpressions.Regex.Split(t, @"[\s,.!?।]+").Where(w => w.Length > 0).ToHashSet();
            string[] noPhrases = { "नहीं", "nahi", "nahin", "not coming", "cancel", "कैंसिल", "रद्द", "दूसरा दिन", "दिन बदल", "change", "बाद में", "later", "अगले" };
            string[] noWords = { "no", "na", "ना" };
            string[] yesPhrases = { "आ रहे", "आएंगे", "आऊंगा", "आऊँगा", "aa rahe", "aayenge", "aaenge", "confirm", "ठीक है", "theek hai", "👍", "🙏" };
            string[] yesWords = { "हाँ", "हां", "haan", "han", "ha", "ji", "जी", "yes", "ok", "okay", "ओके", "ठीक", "theek" };
            if (noPhrases.Any(t.Contains) || noWords.Any(words.Contains)) return "no";
            if (yesPhrases.Any(t.Contains) || yesWords.Any(words.Contains)) return "yes";
            return "other";
        }

        public static async Task<Dictionary<Guid, Info>> ForAsync(IMarketingDbContext db, List<Lead> leads, CancellationToken ct)
        {
            var ids = leads.Select(l => l.Id).ToList();
            var since = DateTime.UtcNow.AddDays(-15);
            var sent = await db.WaMessages.AsNoTracking()
                .Where(w => w.Direction == "out" && w.Source == "reminder" && w.LeadId != null && ids.Contains(w.LeadId.Value) && w.CreatedAt >= since)
                .Select(w => new { LeadId = w.LeadId!.Value, w.Phone, w.CreatedAt, w.Status }).ToListAsync(ct);
            var last = sent.GroupBy(w => w.LeadId).ToDictionary(g => g.Key, g => g.OrderByDescending(w => w.CreatedAt).First());
            if (last.Count == 0) return new();
            var phones = last.Values.Select(v => v.Phone).Distinct().ToList();
            var first = last.Values.Min(v => v.CreatedAt);
            var ins = await db.WaMessages.AsNoTracking()
                .Where(w => w.Direction == "in" && phones.Contains(w.Phone) && w.CreatedAt > first)
                .Select(w => new { w.Phone, w.Text, w.Type, w.CreatedAt }).ToListAsync(ct);
            var result = new Dictionary<Guid, Info>();
            foreach (var (id, r) in last)
            {
                var reply = ins.Where(i => i.Phone == r.Phone && i.CreatedAt > r.CreatedAt).OrderBy(i => i.CreatedAt).FirstOrDefault();
                var text = reply == null ? null : reply.Type is "text" or "button" ? reply.Text : $"[{reply.Type}]";
                if (text != null && text.Length > 140) text = text[..140] + "…";
                result[id] = new Info(r.CreatedAt, r.Status, text, reply?.CreatedAt, reply == null ? "none" : AnswerOf(reply.Text));
            }
            return result;
        }
    }
}
