using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>Where 1HMS is and which doctor NexMarket books for (Leads → 1HMS appointments setup).</summary>
    public sealed class HmsConfig
    {
        public const string Prefix = "hms.";
        public const string DefaultUrl = "https://1hms-api.nexeagle.com";
        public static readonly string[] SecretKeys = { Prefix + "apiKey" };

        public string ApiUrl { get; set; } = DefaultUrl;
        public string? ApiKey { get; set; }
        public string? DoctorId { get; set; }
        public string? DoctorName { get; set; }
        public string? HospitalName { get; set; }
        public bool Ready => !string.IsNullOrWhiteSpace(DoctorId);

        public static HmsConfig Load(IAppSettings s)
        {
            string? g(string k) { var v = s.Get(Prefix + k); return string.IsNullOrWhiteSpace(v) ? null : v.Trim(); }
            return new HmsConfig
            {
                ApiUrl = (g("apiUrl") ?? DefaultUrl).TrimEnd('/'), ApiKey = g("apiKey"), DoctorId = g("doctorId"), DoctorName = g("doctorName"), HospitalName = g("hospitalName"),
            };
        }
    }

    /// <summary>
    /// Books OPD appointments in 1HMS, the hospital's own system, through its public booking API (the same one Doctor Dekho and
    /// the WhatsApp bot use). 1HMS keeps each one as an appointment request until the front desk confirms the slot, and sends
    /// the patient its usual SMS and WhatsApp confirmation. NexMarket keeps its own record (HmsBooking) beside the lead.
    /// </summary>
    public class HmsService
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
        private readonly IHttpClientFactory _http;
        private readonly IAppSettings _settings;
        private readonly IMarketingDbContext _db;
        private readonly ILogger<HmsService> _log;

        public HmsService(IHttpClientFactory http, IAppSettings settings, IMarketingDbContext db, ILogger<HmsService> log)
        {
            _http = http; _settings = settings; _db = db; _log = log;
        }

        public HmsConfig Cfg => HmsConfig.Load(_settings);

        public sealed record Reply(bool Ok, JsonElement? Body, string? Error, int Status);

        private async Task<Reply> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct, HmsConfig? cfg = null)
        {
            var c = cfg ?? Cfg;
            using var req = new HttpRequestMessage(method, c.ApiUrl + path);
            if (!string.IsNullOrWhiteSpace(c.ApiKey)) req.Headers.Add("X-Api-Key", c.ApiKey);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (body != null) req.Content = new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json");
            try
            {
                using var res = await _http.CreateClient("hms").SendAsync(req, ct);
                var text = await res.Content.ReadAsStringAsync(ct);
                JsonElement? doc = null;
                if (!string.IsNullOrWhiteSpace(text)) { try { doc = JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { } }
                if (res.IsSuccessStatusCode) return new Reply(true, doc, null, (int)res.StatusCode);
                var msg = doc is { ValueKind: JsonValueKind.Object } d ? Str(d, "message") ?? Str(d, "Message") : null;
                return new Reply(false, doc, msg ?? $"1HMS answered {(int)res.StatusCode}.", (int)res.StatusCode);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                _log.LogWarning(ex, "1HMS call failed: {Path}", path);
                return new Reply(false, null, "Couldn't reach 1HMS. Try again in a minute.", 0);
            }
        }

        public static string? Str(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString() : null;

        /// <summary>Publicly listed doctors in 1HMS matching a name (to pick the one NexMarket books for).</summary>
        public async Task<(List<object> Doctors, string? Error)> DoctorsAsync(string? search, CancellationToken ct, HmsConfig? cfg = null)
        {
            var q = string.IsNullOrWhiteSpace(search) ? "" : "&search=" + Uri.EscapeDataString(search.Trim());
            var r = await SendAsync(HttpMethod.Get, $"/public/doctors?page=1&pageSize=24{q}", null, ct, cfg);
            if (!r.Ok || r.Body == null) return (new(), r.Error);
            var list = new List<object>();
            if (r.Body.Value.TryGetProperty("doctors", out var ds) && ds.ValueKind == JsonValueKind.Array)
                foreach (var d in ds.EnumerateArray())
                    list.Add(new
                    {
                        doctorId = Str(d, "doctorId"), name = Str(d, "fullName"), qualification = Str(d, "qualification"), department = Str(d, "departmentName"),
                        hospital = Str(d, "hospitalName"), city = Str(d, "city"), photo = Str(d, "photoUrl"),
                    });
            return (list, null);
        }

        /// <summary>Whether the doctor sits on a day, and his shifts (from the doctor's schedule in 1HMS).</summary>
        public async Task<(bool? Available, string? Reason, List<object> Shifts, string? Error)> AvailabilityAsync(string doctorId, DateOnly date, CancellationToken ct)
        {
            var r = await SendAsync(HttpMethod.Get, $"/public/doctors/{Uri.EscapeDataString(doctorId)}/availability?date={date:yyyy-MM-dd}", null, ct);
            if (!r.Ok || r.Body == null) return (null, null, new(), r.Error);
            var b = r.Body.Value;
            var shifts = new List<object>();
            if (b.TryGetProperty("shifts", out var ss) && ss.ValueKind == JsonValueKind.Array)
                foreach (var s in ss.EnumerateArray()) shifts.Add(new { name = Str(s, "name"), start = Hm(Str(s, "startTime")), end = Hm(Str(s, "endTime")) });
            var ok = b.TryGetProperty("isAvailable", out var a) && a.ValueKind == JsonValueKind.True;
            return (ok, Str(b, "reason"), shifts, null);
        }

        private static string? Hm(string? ts) => ts != null && TimeSpan.TryParse(ts, CultureInfo.InvariantCulture, out var t) ? t.ToString(@"hh\:mm", CultureInfo.InvariantCulture) : ts;

        /// <summary>10 digits, as 1HMS keeps Indian mobile numbers.</summary>
        public static string? Mobile10(string? phone)
        {
            var d = Regex.Replace(phone ?? "", @"\D", "");
            if (d.Length == 12 && d.StartsWith("91")) d = d[2..];
            else if (d.Length == 11 && d.StartsWith("0")) d = d[1..];
            return d.Length == 10 && "6789".Contains(d[0]) ? d : null;
        }

        public sealed class BookInput
        {
            public Guid? LeadId { get; set; }
            public string? Phone { get; set; }
            public string? Name { get; set; }
            public int? Age { get; set; }
            public string? Sex { get; set; }
            public string? Address { get; set; }
            public string? City { get; set; }
            public DateOnly? Date { get; set; }
            /// <summary>HH:mm, optional: the desk confirms the real slot.</summary>
            public string? Time { get; set; }
            public string? Reason { get; set; }
            /// <summary>en | hi | hinglish: the language of 1HMS's confirmation and reminders.</summary>
            public string? Language { get; set; }
            public string? DoctorId { get; set; }
            /// <summary>Book even if the doctor isn't sitting that day or the person already has a booking that day.</summary>
            public bool Force { get; set; }
        }

        public sealed record BookResult(HmsBooking? Booking, string? Error, bool NeedsConfirm = false);

        public async Task<BookResult> BookAsync(BookInput x, string by, string? byName, CancellationToken ct)
        {
            var cfg = Cfg;
            var doctorId = string.IsNullOrWhiteSpace(x.DoctorId) ? cfg.DoctorId : x.DoctorId.Trim();
            if (string.IsNullOrWhiteSpace(doctorId)) return new(null, "Pick the doctor to book for in 1HMS setup first.");
            if (!Guid.TryParse(doctorId, out _)) return new(null, "That isn't a 1HMS doctor ID.");

            Lead? lead = x.LeadId != null ? await _db.Leads.FirstOrDefaultAsync(l => l.Id == x.LeadId, ct) : null;
            if (x.LeadId != null && lead == null) return new(null, "Lead not found.");
            var phone = LeadInbox.NormalizePhone(x.Phone) ?? lead?.Phone;
            var mobile = Mobile10(phone);
            if (mobile == null) return new(null, "Give the patient's 10-digit mobile number.");
            lead ??= await _db.Leads.FirstOrDefaultAsync(l => l.Phone == "91" + mobile, ct);
            var name = (x.Name ?? "").Trim();
            if (name.Length < 2) name = lead != null && !lead.Name.StartsWith('+') ? lead.Name.Trim() : "";
            if (name.Length < 2) return new(null, "Give the patient's name as it should be in 1HMS.");
            if (name.Length > 80) name = name[..80];

            var today = DateOnly.FromDateTime(IstClock.NowIst);
            if (x.Date == null) return new(null, "Pick the day.");
            var date = x.Date.Value;
            if (date < today) return new(null, "That day has passed.");
            if (date > today.AddDays(60)) return new(null, "Book up to 60 days ahead.");
            TimeSpan? time = null;
            if (!string.IsNullOrWhiteSpace(x.Time))
            {
                if (!TimeSpan.TryParseExact(x.Time.Trim(), new[] { @"hh\:mm", @"h\:mm" }, CultureInfo.InvariantCulture, out var t)) return new(null, "Give the time as HH:mm, e.g. 11:30.");
                time = t;
                if (date == today && t < IstClock.NowIst.TimeOfDay) return new(null, "That time has passed today.");
            }
            var sex = x.Sex?.Trim().ToUpperInvariant() switch { "M" or "MALE" => "Male", "F" or "FEMALE" => "Female", "O" or "OTHER" => "Other", _ => null };
            if (x.Age is < 0 or > 120) return new(null, "Check the age.");

            if (!x.Force)
            {
                var same = await _db.HmsBookings.AsNoTracking().Where(b => b.Phone == "91" + mobile && b.Date == date && b.Status == "requested").Select(b => b.Name).FirstOrDefaultAsync(ct);
                if (same != null) return new(null, $"{same} already has a 1HMS booking on {date:d MMM}. Book again anyway?", true);
                var (avail, why, _, aErr) = await AvailabilityAsync(doctorId, date, ct);
                if (aErr == null && avail == false) return new(null, $"The doctor isn't sitting on {date:ddd d MMM}{(string.IsNullOrWhiteSpace(why) ? "" : $" ({why})")}. Book anyway?", true);
            }

            // They missed a booked day in the last two weeks and weren't marked as arrived: the new day moves that same 1HMS
            // appointment (the desk keeps one record per patient) instead of adding another.
            if (!x.Force && (x.DoctorId == null || x.DoctorId == cfg.DoctorId) && (lead == null || lead.Status == "appointment"))
            {
                var missed = await _db.HmsBookings.Where(b => b.Phone == "91" + mobile && b.Status == "requested" && b.AppointmentId != null
                    && b.Date < today && b.Date >= today.AddDays(-14)).OrderByDescending(b => b.Date).FirstOrDefaultAsync(ct);
                if (missed != null && !Seen(missed.HmsStatus))
                {
                    var err = await RescheduleAsync(missed, date, time?.ToString(@"hh\:mm", CultureInfo.InvariantCulture), by, ct);
                    if (err == null) return new(missed, null);
                    _log.LogInformation("Couldn't move missed 1HMS booking {Id}, booking a new one: {Error}", missed.Id, err);
                }
            }

            var lang = x.Language?.Trim().ToLowerInvariant() switch { "hi" or "hindi" => "hi", "hinglish" => "hinglish", "en" or "english" => "en", _ => "hinglish" };
            var booking = new HmsBooking
            {
                LeadId = lead?.Id, Phone = "91" + mobile, Name = name, Age = x.Age, Sex = sex?[..1], DoctorId = doctorId,
                DoctorName = doctorId == cfg.DoctorId ? cfg.DoctorName : null, Date = date, Time = time?.ToString(@"hh\:mm", CultureInfo.InvariantCulture),
                Reason = string.IsNullOrWhiteSpace(x.Reason) ? null : x.Reason.Trim().Length > 300 ? x.Reason.Trim()[..300] : x.Reason.Trim(),
                Language = lang, BookedBy = by, BookedByName = byName,
            };
            var r = await SendAsync(HttpMethod.Post, "/public/appointments", new
            {
                patient = new
                {
                    fullName = name, mobile, age = x.Age, ageUnit = x.Age != null ? "Y" : null, sex,
                    addressLine1 = string.IsNullOrWhiteSpace(x.Address) ? null : x.Address.Trim(), city = string.IsNullOrWhiteSpace(x.City) ? null : x.City.Trim(),
                    country = "India",
                },
                doctorId, preferredDate = date.ToDateTime(TimeOnly.MinValue).ToString("yyyy-MM-dd'T'00:00:00", CultureInfo.InvariantCulture),
                preferredTime = time?.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture), reason = booking.Reason ?? "OPD consultation", language = lang,
                utmCampaign = "nexmarket", referrerUrl = lead != null ? $"nexmarket:lead/{lead.Id}" : "nexmarket",
            }, ct, cfg);
            var now = DateTime.UtcNow;
            if (!r.Ok || r.Body == null || !(r.Body.Value.TryGetProperty("success", out var s) && s.ValueKind == JsonValueKind.True))
            {
                booking.Status = "failed";
                booking.Error = r.Body is { } b0 ? Str(b0, "message") ?? r.Error : r.Error;
            }
            else
            {
                booking.AppointmentId = Str(r.Body.Value, "appointmentId");
                booking.PatientId = Str(r.Body.Value, "patientId");
                booking.HmsStatus = "PRE_APPOINTMENT";
            }
            _db.HmsBookings.Add(booking);
            if (lead != null && booking.Status == "requested")
            {
                var when = $"{date:ddd d MMM}{(booking.Time != null ? " at " + DateTime.Today.Add(time!.Value).ToString("h:mm tt", CultureInfo.InvariantCulture) : "")}";
                _db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "note", By = by, CreatedAt = now, Text = $"OPD appointment requested in 1HMS for {when}. The desk confirms the slot in 1HMS." });
                if (lead.Status is "new" or "contacted" or "lost")
                {
                    _db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "status", By = by, CreatedAt = now.AddMilliseconds(1), Text = $"{LeadInbox.StatusLabel(lead.Status)} → {LeadInbox.StatusLabel("appointment")} (booked in 1HMS)" });
                    lead.Status = "appointment"; lead.ClosedAt = null; lead.LostReason = null;
                }
                LeadVisits.Set(_db, lead, date, booking.Time, booking.DoctorName, by, "booked in 1HMS");
                lead.LastActivityAt = now;
            }
            await _db.SaveChangesAsync(ct);
            return booking.Status == "failed" ? new(booking, "1HMS refused the booking: " + booking.Error) : new(booking, null);
        }

        /// <summary>Cancels a booking in 1HMS (its public cancel, checked against the patient's mobile).</summary>
        public async Task<string?> CancelAsync(HmsBooking b, string? reason, string by, CancellationToken ct)
        {
            if (b.AppointmentId == null || b.Status != "requested") return "Only a booking that is in 1HMS can be cancelled.";
            var r = await SendAsync(new HttpMethod("PATCH"), $"/public/appointments/{b.AppointmentId}/cancel", new { mobile = Mobile10(b.Phone), reason = reason ?? "Cancelled from NexMarket" }, ct);
            if (!r.Ok) return r.Body is { } e ? Str(e, "message") ?? r.Error : r.Error;
            var now = DateTime.UtcNow;
            b.Status = "cancelled"; b.HmsStatus = "CANCELLED"; b.UpdatedAt = now;
            if (b.LeadId != null && await _db.Leads.FirstOrDefaultAsync(l => l.Id == b.LeadId, ct) is { } cl && cl.VisitOn == b.Date)
                LeadVisits.Set(_db, cl, null, null, null, by, "1HMS booking cancelled");
            if (b.LeadId != null) _db.LeadActivities.Add(new LeadActivity { LeadId = b.LeadId.Value, Kind = "note", By = by, CreatedAt = now, Text = $"1HMS appointment for {b.Date:ddd d MMM} cancelled{(string.IsNullOrWhiteSpace(reason) ? "" : $": {reason}")}" });
            await _db.SaveChangesAsync(ct);
            return null;
        }

        /// <summary>Moves a booking to another day (and time) in 1HMS.</summary>
        public async Task<string?> RescheduleAsync(HmsBooking b, DateOnly date, string? time, string by, CancellationToken ct)
        {
            if (b.AppointmentId == null || b.Status != "requested") return "Only a booking that is in 1HMS can be moved.";
            var today = DateOnly.FromDateTime(IstClock.NowIst);
            if (date < today || date > today.AddDays(60)) return "Pick a day from today up to 60 days ahead.";
            TimeSpan? t = null;
            if (!string.IsNullOrWhiteSpace(time))
            {
                if (!TimeSpan.TryParseExact(time.Trim(), new[] { @"hh\:mm", @"h\:mm" }, CultureInfo.InvariantCulture, out var tt)) return "Give the time as HH:mm.";
                t = tt;
            }
            var r = await SendAsync(new HttpMethod("PATCH"), $"/public/appointments/{b.AppointmentId}/reschedule", new
            {
                mobile = Mobile10(b.Phone), toApptDate = date.ToDateTime(TimeOnly.MinValue).ToString("yyyy-MM-dd'T'00:00:00", CultureInfo.InvariantCulture),
                toStartAt = t != null ? date.ToDateTime(TimeOnly.FromTimeSpan(t.Value)).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) : null,
                reason = "Moved from NexMarket",
            }, ct);
            if (!r.Ok) return r.Body is { } e ? Str(e, "message") ?? r.Error : r.Error;
            var now = DateTime.UtcNow;
            var old = b.Date;
            b.Date = date; b.Time = t?.ToString(@"hh\:mm", CultureInfo.InvariantCulture); b.UpdatedAt = now;
            if (b.LeadId != null && await _db.Leads.FirstOrDefaultAsync(l => l.Id == b.LeadId, ct) is { } ml && (ml.VisitOn == null || ml.VisitOn == old))
                LeadVisits.Set(_db, ml, date, b.Time, b.DoctorName, by, "moved in 1HMS");
            if (b.LeadId != null) _db.LeadActivities.Add(new LeadActivity { LeadId = b.LeadId.Value, Kind = "note", By = by, CreatedAt = now, Text = $"1HMS appointment moved from {old:ddd d MMM} to {date:ddd d MMM}{(b.Time != null ? " " + b.Time : "")}" });
            await _db.SaveChangesAsync(ct);
            return null;
        }

        /// <summary>1HMS says the patient came (checked in, seen, completed, billed).</summary>
        public static bool Seen(string? hmsStatus) =>
            hmsStatus != null && Regex.IsMatch(hmsStatus, "CHECK|ARRIV|SEEN|COMPLET|CONSULT|VISIT|BILL|DONE", RegexOptions.IgnoreCase) && !Regex.IsMatch(hmsStatus, "NO_?SHOW|MISS|CANCEL", RegexOptions.IgnoreCase);

        /// <summary>Reads the booking's current state in 1HMS (request, confirmed, checked in, seen…).</summary>
        public async Task<(string? Status, string? Error)> RefreshAsync(HmsBooking b, CancellationToken ct)
        {
            if (b.AppointmentId == null) return (null, "Not in 1HMS.");
            var r = await SendAsync(HttpMethod.Get, $"/public/appointments/{b.AppointmentId}", null, ct);
            if (!r.Ok || r.Body == null) return (null, r.Error);
            var a = r.Body.Value.TryGetProperty("appointment", out var ap) ? ap : r.Body.Value;
            var st = Str(a, "statusCode") ?? Str(a, "status");
            if (st != null && st != b.HmsStatus)
            {
                b.HmsStatus = st; b.UpdatedAt = DateTime.UtcNow;
                if (st.Contains("CANCEL", StringComparison.OrdinalIgnoreCase)) b.Status = "cancelled";
                await _db.SaveChangesAsync(ct);
            }
            return (st, null);
        }

        public static object View(HmsBooking b) => new
        {
            b.Id, b.LeadId, b.Phone, b.Name, b.Age, b.Sex, b.DoctorId, b.DoctorName, date = b.Date.ToString("yyyy-MM-dd"), b.Time, b.Reason, b.Language,
            b.AppointmentId, b.PatientId, b.Status, b.HmsStatus, b.Error, b.BookedBy, b.BookedByName, b.CreatedAt, b.UpdatedAt,
        };
    }
}
