using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>One phone number in the contact book, with every list it is on.</summary>
    public class BookContact
    {
        public string Phone { get; set; } = "";
        public string Name { get; set; } = "";
        /// <summary>partners | camp | referred | cards | enquiries (the broadcast groups).</summary>
        public List<string> Groups { get; set; } = new();
        /// <summary>Partner types (rmp_doctor, asha_worker…).</summary>
        public List<string> Types { get; set; } = new();
        public string? PanchayatId { get; set; }
        public string? Panchayat { get; set; }
        public string? Block { get; set; }
        public string? District { get; set; }
        public Guid? LeadId { get; set; }
        public string? LeadStatus { get; set; }
        public string? LeadSource { get; set; }
        public string? PartnerId { get; set; }
        public DateTime? LastAt { get; set; }
        /// <summary>Said STOP on WhatsApp: no broadcasts, calls are still fine.</summary>
        public bool Stopped { get; set; }
        /// <summary>A camp person who didn't tick "send me messages".</summary>
        public bool NoConsent { get; set; }
    }

    /// <summary>
    /// Every person NexMarket knows by phone number, in one list: partners, people booked at camps, referred patients,
    /// health card holders and everyone who enquired (leads and WhatsApp chats). One row per number, carrying all the lists
    /// it is on, its place, its lead and whether it said STOP, so the desk can call from it and broadcasts can be aimed from it.
    /// </summary>
    public static class ContactBook
    {
        public static async Task<List<BookContact>> AllAsync(IMarketingDbContext db, CancellationToken ct)
        {
            var all = new BroadcastAudience { Groups = BroadcastPeople.Groups.Select(g => g.Code).ToList(), IncludeNoConsent = true };
            var order = BroadcastPeople.Groups.Select(g => g.Code).ToList();
            var rows = (await BroadcastPeople.RowsAsync(db, all, ct, keepStopped: true)).OrderBy(r => order.IndexOf(r.Group)).ToList();
            var stopped = await BroadcastPeople.StoppedAsync(db, ct);
            var names = await db.Panchayats.AsNoTracking().Select(p => new { p.PanchayatId, p.Name }).ToDictionaryAsync(p => p.PanchayatId, p => p.Name, ct);
            var leads = (await db.Leads.AsNoTracking().Select(l => new { l.Id, l.Phone, l.Status, l.Source, l.LastActivityAt }).ToListAsync(ct))
                .Where(l => LeadInbox.NormalizePhone(l.Phone) != null).GroupBy(l => LeadInbox.NormalizePhone(l.Phone)!)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(l => l.LastActivityAt).First());

            var book = new Dictionary<string, BookContact>();
            foreach (var r in rows)
            {
                var phone = LeadInbox.NormalizePhone(r.Phone);
                if (phone == null) continue;
                if (!book.TryGetValue(phone, out var c)) book[phone] = c = new BookContact { Phone = phone };
                if (c.Name.Length == 0 && !string.IsNullOrWhiteSpace(r.Name) && !r.Name.StartsWith("+")) c.Name = r.Name.Trim();
                if (!c.Groups.Contains(r.Group)) c.Groups.Add(r.Group);
                if (r.Type != null && !c.Types.Contains(r.Type)) c.Types.Add(r.Type);
                if (c.PanchayatId == null && r.Panchayat != null) { c.PanchayatId = r.Panchayat; c.Panchayat = names.GetValueOrDefault(r.Panchayat); }
                c.Block ??= r.Block; c.District ??= r.District;
                if (r.Group == "partners" && r.Key.StartsWith("p:")) c.PartnerId ??= r.Key[2..];
                if (r.Group is "camp" or "uploaded" && !r.Consent) c.NoConsent = true;
            }
            foreach (var c in book.Values)
            {
                c.Stopped = stopped.Contains(c.Phone);
                if (leads.TryGetValue(c.Phone, out var l)) { c.LeadId = l.Id; c.LeadStatus = l.Status; c.LeadSource = l.Source; c.LastAt = l.LastActivityAt; }
                if (c.Name.Length == 0) c.Name = "+91 " + c.Phone[^10..];
            }
            return book.Values.OrderByDescending(c => c.LastAt ?? DateTime.MinValue).ThenBy(c => c.Name).ToList();
        }

        /// <summary>The book narrowed by a search (name or number), lists, places, lead status and STOP.</summary>
        public static IEnumerable<BookContact> Filter(IEnumerable<BookContact> all, string? q, IReadOnlyCollection<string> groups, string? district, string? block,
            string? status, bool hideStopped)
        {
            var x = all;
            if (!string.IsNullOrWhiteSpace(q))
            {
                var t = q.Trim();
                var digits = new string(t.Where(char.IsDigit).ToArray());
                x = x.Where(c => c.Name.Contains(t, StringComparison.OrdinalIgnoreCase) || (digits.Length >= 3 && c.Phone.Contains(digits))
                    || (c.Panchayat?.Contains(t, StringComparison.OrdinalIgnoreCase) ?? false));
            }
            if (groups.Count > 0) x = x.Where(c => c.Groups.Any(groups.Contains));
            if (!string.IsNullOrWhiteSpace(district)) x = x.Where(c => string.Equals(c.District, district, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(block)) x = x.Where(c => string.Equals(c.Block, block, StringComparison.OrdinalIgnoreCase));
            if (status == "none") x = x.Where(c => c.LeadId == null);
            else if (status == "open") x = x.Where(c => c.LeadStatus is "new" or "contacted" or "appointment");
            else if (status == "came") x = x.Where(c => c.LeadStatus is "arrived" or "admitted");
            else if (!string.IsNullOrWhiteSpace(status)) x = x.Where(c => c.LeadStatus == status);
            if (hideStopped) x = x.Where(c => !c.Stopped);
            return x;
        }
    }
}
