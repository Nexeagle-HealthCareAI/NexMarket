using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>The ABHA (Ayushman Bharat Health Account) number and address: checked by shape here; checked with ABDM later.</summary>
    public static class Abha
    {
        private static readonly Regex Address = new(@"^[a-z0-9][a-z0-9._]{2,31}@(abdm|sbx)$", RegexOptions.IgnoreCase);

        /// <summary>The 14 digits of an ABHA number, or null with why it doesn't fit.</summary>
        public static (string? Digits, string? Problem) Number(string? typed)
        {
            var d = new string((typed ?? "").Where(char.IsDigit).ToArray());
            if (d.Length == 0) return (null, null);
            if (d.Length != 14) return (null, $"That's {d.Length} digits; an ABHA number has 14.");
            return (d, null);
        }

        /// <summary>Shown as 91-4021-7738-5562.</summary>
        public static string? Show(string? digits) =>
            digits is { Length: 14 } d ? $"{d[..2]}-{d[2..6]}-{d[6..10]}-{d[10..]}" : digits;

        public static (string? Value, string? Problem) AddressOf(string? typed)
        {
            var t = (typed ?? "").Trim().ToLowerInvariant();
            if (t.Length == 0) return (null, null);
            return Address.IsMatch(t) ? (t, null) : (null, "An ABHA address looks like name@abdm (older ones end in @sbx).");
        }
    }

    /// <summary>
    /// Bringing in who came from the hospital software the front desk uses (an Insta export, a MocDoc list): matches each
    /// row to a lead by phone and visit day, and marks the ones who came as arrived.
    /// </summary>
    public static class Arrivals
    {
        public record Row(string? Phone, string? Name, string? Date, bool Came);
        public record Result(int Rows, int Matched, int MarkedArrived, int AlreadyArrived, int NoLead);

        private static readonly string[] Formats = { "yyyy-MM-dd", "dd-MM-yyyy", "dd/MM/yyyy", "d/M/yyyy", "dd-MMM-yyyy", "d-MMM-yyyy", "dd MMM yyyy", "yyyyMMdd", "MM/dd/yyyy" };

        public static DateOnly? DayOf(string? s, DateOnly fallback)
        {
            var t = (s ?? "").Trim();
            if (t.Length == 0) return fallback;
            if (t.Length > 10 && (t[10] == ' ' || t[10] == 'T')) t = t[..10];
            return DateOnly.TryParseExact(t, Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
        }

        public static async Task<Result> ApplyAsync(IMarketingDbContext db, IEnumerable<Row> rows, string source, string by, CancellationToken ct)
        {
            var today = DateOnly.FromDateTime(IstClock.NowIst);
            var list = rows.Take(5000).ToList();
            int matched = 0, marked = 0, already = 0, none = 0;
            var now = DateTime.UtcNow;
            foreach (var r in list)
            {
                var phone = LeadInbox.NormalizePhone(r.Phone);
                var day = DayOf(r.Date, today);
                if (phone == null || day == null) { none++; continue; }
                var lead = await db.Leads.Where(l => l.Phone == phone).OrderByDescending(l => l.VisitOn == day).ThenByDescending(l => l.LastActivityAt).FirstOrDefaultAsync(ct);
                if (lead == null) { none++; continue; }
                matched++;
                if (!r.Came) continue;
                if (lead.Status is "arrived" or "admitted") { already++; continue; }
                db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "status", CreatedAt = now, Text = $"{LeadInbox.StatusLabel(lead.Status)} → {LeadInbox.StatusLabel("arrived")} ({source}, {day:d MMM})" });
                lead.Status = "arrived";
                lead.VisitOn ??= day;
                lead.LastActivityAt = now;
                marked++;
            }
            await db.SaveChangesAsync(ct);
            return new Result(list.Count, matched, marked, already, none);
        }
    }

    /// <summary>MocDoc keys (Settings › Hospital software). The access key is kept encrypted.</summary>
    public sealed class MocDocConfig
    {
        public const string Prefix = "mocdoc.";
        public const string BaseUrl = "https://mocdoc.com";
        public static readonly string[] SecretKeys = { Prefix + "accessKey" };
        public string? EntityKey { get; set; }
        public string? AccessKeyId { get; set; }
        public string? AccessKey { get; set; }
        public string? Location { get; set; }
        public bool Ready => !string.IsNullOrWhiteSpace(EntityKey) && !string.IsNullOrWhiteSpace(AccessKeyId) && !string.IsNullOrWhiteSpace(AccessKey);

        public static MocDocConfig Load(IAppSettings s) => new()
        {
            EntityKey = s.Get(Prefix + "entityKey"), AccessKeyId = s.Get(Prefix + "accessKeyId"), AccessKey = s.Get(Prefix + "accessKey"), Location = s.Get(Prefix + "location"),
        };
    }

    /// <summary>
    /// MocDoc's public API (mocdoc.com/api/docs): each request is signed with the hospital's access key (HMAC over the
    /// method, path and the date, host and body-hash headers), as MocDoc's documentation describes. Reads the doctors (to
    /// check the keys) and the day's booked appointments.
    /// </summary>
    public class MocDocClient
    {
        private readonly IHttpClientFactory _http;
        public MocDocClient(IHttpClientFactory http) { _http = http; }

        /// <summary>The signed headers for one request (kept apart so it can be tested).</summary>
        public static (string Date, string ContentHash, string Authorization) Sign(string method, Uri uri, string body, string accessKeyId, string accessKeyB64, DateTime utc)
        {
            var date = utc.ToString("R", CultureInfo.InvariantCulture);
            var contentHash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
            var toSign = $"{method.ToUpperInvariant()}\n{uri.PathAndQuery}\n{date};{uri.Authority};{contentHash}";
            byte[] key;
            try { key = Convert.FromBase64String(accessKeyB64.Trim()); } catch (FormatException) { key = Encoding.UTF8.GetBytes(accessKeyB64.Trim()); }
            using var h = new HMACSHA256(key);
            var sig = Convert.ToBase64String(h.ComputeHash(Encoding.UTF8.GetBytes(toSign)));
            return (date, contentHash, $"MD {accessKeyId}:{sig}");
        }

        private async Task<(JsonElement? Body, string? Error)> PostFormAsync(MocDocConfig cfg, string path, Dictionary<string, string> form, CancellationToken ct)
        {
            if (!cfg.Ready) return (null, "MocDoc isn't set up: paste the three keys first.");
            var uri = new Uri(MocDocConfig.BaseUrl + path.Replace("{EntityKey}", Uri.EscapeDataString(cfg.EntityKey!)));
            var body = string.Join("&", form.Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value)));
            var (date, hash, auth) = Sign("POST", uri, body, cfg.AccessKeyId!, cfg.AccessKey!, DateTime.UtcNow);
            using var req = new HttpRequestMessage(HttpMethod.Post, uri) { Content = new StringContent(body, Encoding.UTF8, "application/x-www-form-urlencoded") };
            req.Headers.TryAddWithoutValidation("x-ms-date", date);
            req.Headers.TryAddWithoutValidation("x-ms-content-sha256", hash);
            req.Headers.TryAddWithoutValidation("Authorization", auth);
            try
            {
                var client = _http.CreateClient("mocdoc");
                client.Timeout = TimeSpan.FromSeconds(20);
                using var res = await client.SendAsync(req, ct);
                var text = await res.Content.ReadAsStringAsync(ct);
                if (!res.IsSuccessStatusCode)
                    return (null, (int)res.StatusCode is 401 or 403 ? "MocDoc didn't accept the keys. Check them with MocDoc support." : $"MocDoc answered {(int)res.StatusCode}.");
                try { return (JsonDocument.Parse(text).RootElement.Clone(), null); }
                catch (JsonException) { return (null, "MocDoc's answer couldn't be read."); }
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException)
            {
                return (null, "MocDoc couldn't be reached just now.");
            }
        }

        private static IEnumerable<JsonElement> Items(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Array) return e.EnumerateArray();
            foreach (var name in new[] { "data", "list", "drlist", "appts", "result" })
                if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var inner) && inner.ValueKind == JsonValueKind.Array) return inner.EnumerateArray();
            return Array.Empty<JsonElement>();
        }

        private static string? Str(JsonElement e, params string[] names)
        {
            foreach (var n in names)
                if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number) return v.ToString();
            return null;
        }

        /// <summary>The hospital's doctors in MocDoc: also the check that the keys work.</summary>
        public async Task<(List<(string Key, string Name)> Doctors, string? Error)> DoctorsAsync(MocDocConfig cfg, CancellationToken ct)
        {
            var form = new Dictionary<string, string>();
            if (!string.IsNullOrWhiteSpace(cfg.Location)) form["entitylocation"] = cfg.Location!;
            var (body, err) = await PostFormAsync(cfg, "/api/get/dr/{EntityKey}", form, ct);
            if (body == null) return (new(), err);
            return (Items(body.Value).Select(d => (Str(d, "drkey") ?? "", Str(d, "name", "drname") ?? "")).Where(d => d.Item2.Length > 0).ToList(), null);
        }

        /// <summary>One day's booked appointments, as rows for <see cref="Arrivals"/> (Came: the status says checked in or seen).</summary>
        public async Task<(List<Arrivals.Row> Rows, string? Error)> BookedAsync(MocDocConfig cfg, DateOnly day, CancellationToken ct)
        {
            var form = new Dictionary<string, string>
            {
                ["entitykey"] = cfg.EntityKey ?? "", ["entitylocation"] = cfg.Location ?? "",
                ["startdate"] = day.ToString("yyyyMMdd") + "00:00:00", ["enddate"] = day.ToString("yyyyMMdd") + "23:59:59",
            };
            var (body, err) = await PostFormAsync(cfg, "/api/bookedappts/{EntityKey}", form, ct);
            if (body == null) return (new(), err);
            var rows = Items(body.Value).Select(a =>
            {
                var status = (Str(a, "status", "apptstatus") ?? "").ToLowerInvariant();
                var came = status.Contains("check") || status.Contains("seen") || status.Contains("complete") || status.Contains("visited");
                return new Arrivals.Row(Str(a, "mobile", "phone"), Str(a, "name"), day.ToString("yyyy-MM-dd"), came);
            }).ToList();
            return (rows, null);
        }
    }
}
