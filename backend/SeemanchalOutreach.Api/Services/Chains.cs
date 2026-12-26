using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// Chains of centres: one organisation's hospital, clinics, labs and other centres, each with its own database. A chain
    /// admin signs in once, moves between centres, adds centres (copying settings from one they run), gives staff one
    /// centre or several, sees every centre on one board, and sends patients from one centre to another. The chain, its
    /// members and the patients sent are kept in the platform database; each centre's data stays in its own.
    /// </summary>
    public class ChainService
    {
        /// <summary>What a new centre can bring from the centre it is copied from. Patients, leads, chats and money never.</summary>
        public static readonly (string Key, string Label)[] CopyParts =
        {
            ("departments", "Departments and doctors"),
            ("roles", "Roles and what each can open"),
            ("whatsapp", "WhatsApp templates and reply rules"),
            ("playbooks", "Playbooks (the approved versions)"),
            ("spend", "Spend categories"),
            ("games", "QR games"),
        };

        public sealed record Centre(string Key, string Name, string? Kinds, string? Town, string Status, bool HeadOffice, bool Current, bool ChainAdmin);
        public sealed record Mine(Guid ChainId, string ChainName, Guid PersonId, bool ChainAdmin, List<Centre> Centres);

        public sealed class NewCentre
        {
            public string? Name { get; set; }
            public string? Kind { get; set; }
            public string? Town { get; set; }
            public string? Key { get; set; }
            public string? Address { get; set; }
            /// <summary>The centre to copy from (its sign-in name); empty = start empty.</summary>
            public string? CopyFrom { get; set; }
            public List<string> Copy { get; set; } = new();
            /// <summary>shared (use the chain's WhatsApp number) | own (connect its own later).</summary>
            public string? WhatsApp { get; set; }
            /// <summary>Staff of this centre (their User IDs here) who also work in the new one.</summary>
            public List<string> Staff { get; set; } = new();
        }

        private readonly IServiceScopeFactory _scopes;
        private readonly OrgDirectory _orgs;
        private readonly ILogger<ChainService> _log;
        private static readonly SemaphoreSlim OneAtATime = new(1, 1);
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        public ChainService(IServiceScopeFactory scopes, OrgDirectory orgs, ILogger<ChainService> log) { _scopes = scopes; _orgs = orgs; _log = log; }

        public string CurrentKey => OrgScope.Current?.Key ?? _orgs.Default.Key;

        // ─── Running work against the platform database, or one centre's own ───

        private async Task<T> PlatformAsync<T>(Func<IMarketingDbContext, Task<T>> work)
        {
            using var platform = OrgScope.Enter(null);
            using var scope = _scopes.CreateScope();
            return await work(scope.ServiceProvider.GetRequiredService<IMarketingDbContext>());
        }

        private async Task<T> InCentreAsync<T>(OrgInfo org, Func<IServiceProvider, Task<T>> work)
        {
            using var enter = OrgScope.Enter(org);
            using var scope = _scopes.CreateScope();
            return await work(scope.ServiceProvider);
        }

        // ─── Who I am in the chain ───

        /// <summary>The signed-in person's chain and the centres they may open, or null when this centre isn't in a chain for them.</summary>
        public Task<Mine?> MineAsync(string agentId, CancellationToken ct) => MineAsync(CurrentKey, agentId, ct);

        public async Task<Mine?> MineAsync(string orgKey, string agentId, CancellationToken ct) => await PlatformAsync(async db =>
        {
            var me = await db.ChainMembers.AsNoTracking().FirstOrDefaultAsync(m => m.OrgKey == orgKey && m.AgentId == agentId, ct);
            if (me == null) return null;
            var chain = await db.Chains.AsNoTracking().FirstOrDefaultAsync(c => c.Id == me.ChainId, ct);
            if (chain == null) return null;
            var mine = await db.ChainMembers.AsNoTracking().Where(m => m.ChainId == me.ChainId && m.PersonId == me.PersonId).ToListAsync(ct);
            var keys = mine.Select(m => m.OrgKey).ToList();
            var rows = await db.Organisations.AsNoTracking().Where(o => keys.Contains(o.Key)).ToListAsync(ct);
            var admin = mine.Any(m => m.ChainAdmin);
            var centres = mine.Select(m =>
            {
                var row = rows.FirstOrDefault(r => r.Key == m.OrgKey);
                var info = _orgs.Find(m.OrgKey);
                var isDefault = m.OrgKey == _orgs.Default.Key;
                var status = isDefault ? "active" : row?.Status ?? "missing";
                return new Centre(m.OrgKey, info?.Name ?? row?.Name ?? m.OrgKey, isDefault ? _orgs.Default.Kinds : row?.Kinds, row?.Town, status,
                    m.OrgKey == chain.HeadOfficeKey, m.OrgKey == orgKey, m.ChainAdmin);
            }).Where(c => c.Status is "active" or "setting_up" || c.Current)
              .OrderByDescending(c => c.HeadOffice).ThenBy(c => c.Name).ToList();
            return new Mine(chain.Id, chain.Name, me.PersonId, admin, centres);
        });

        /// <summary>
        /// Starts a chain from this centre, with the signed-in admin as its first chain admin. Done once, the first time an
        /// admin adds a centre; nothing changes for the centre itself.
        /// </summary>
        private async Task<(Chain Chain, ChainMember Me)> EnsureChainAsync(string agentId, string agentName, CancellationToken ct)
        {
            var key = CurrentKey;          // read before the work moves to the platform database
            var townHere = PracticeProfile.Current.City;
            return await PlatformAsync(async db =>
        {
            var me = await db.ChainMembers.FirstOrDefaultAsync(m => m.OrgKey == key && m.AgentId == agentId, ct);
            if (me != null)
            {
                var existing = await db.Chains.FirstAsync(c => c.Id == me.ChainId, ct);
                return (existing, me);
            }
            var info = _orgs.Find(key) ?? _orgs.Default;
            var chain = new Chain { Name = info.Name, HeadOfficeKey = key, CreatedBy = agentId };
            db.Chains.Add(chain);
            me = new ChainMember { ChainId = chain.Id, PersonId = Guid.NewGuid(), OrgKey = key, AgentId = agentId, ChainAdmin = true, Name = agentName, CreatedBy = agentId };
            db.ChainMembers.Add(me);
            var row = await db.Organisations.FirstOrDefaultAsync(o => o.Key == key, ct);
            if (row == null)
            {
                // The first organisation has no row of its own in the list: one is kept only to hold its chain and town.
                row = new Organisation { Key = key, Name = info.Name, Database = info.Database, Status = "active", Kinds = info.Kinds };
                db.Organisations.Add(row);
            }
            row.ChainId = chain.Id;
            if (row.Town == null) row.Town = string.IsNullOrWhiteSpace(townHere) ? null : townHere;
            await db.SaveChangesAsync(ct);
            return (chain, me);
        });
        }

        // ─── Switching ───

        /// <summary>The account to sign in as in another centre of the chain, or why not.</summary>
        public async Task<(OrgInfo? Org, string? AgentId, string? Problem)> SwitchTargetAsync(string agentId, string toKey, CancellationToken ct)
        {
            var mine = await MineAsync(agentId, ct);
            if (mine == null) return (null, null, "This centre isn't part of a chain.");
            var target = mine.Centres.FirstOrDefault(c => c.Key == toKey);
            if (target == null) return (null, null, "You don't have access to that centre. A chain admin can give it to you.");
            var org = _orgs.Find(toKey);
            if (org == null || target.Status != "active") return (null, null, "That centre isn't open yet.");
            var member = await PlatformAsync(db => db.ChainMembers.AsNoTracking().FirstOrDefaultAsync(m => m.ChainId == mine.ChainId && m.PersonId == mine.PersonId && m.OrgKey == toKey, ct));
            return member == null ? (null, null, "You don't have access to that centre.") : (org, member.AgentId, null);
        }

        // ─── A new centre ───

        public static Dictionary<string, string> Check(NewCentre d, string defaultKey, out string? key)
        {
            var bad = new Dictionary<string, string>();
            key = null;
            var name = (d.Name ?? "").Trim();
            if (name.Length < 3 || name.Length > 120) bad["name"] = "Give the centre's name (3 to 120 letters).";
            if (!Controllers.Signup.Kinds.Any(k => k.Key == (d.Kind ?? ""))) bad["kind"] = "Pick what kind of centre it is.";
            if ((d.Town ?? "").Trim().Length is < 2 or > 80) bad["town"] = "Give the town (2 to 80 letters).";
            if ((d.Address ?? "").Length > 300) bad["address"] = "The address is too long.";
            key = OrgNames.Key(string.IsNullOrWhiteSpace(d.Key) ? Controllers.Signup.Suggest(name) : d.Key);
            if (key == null || key == defaultKey || Controllers.Signup.Reserved.Contains(key)) bad["key"] = "Choose a sign-in name: 3 to 30 of a–z, 0–9 and dashes, starting with a letter.";
            if (d.WhatsApp is not (null or "shared" or "own")) bad["whatsapp"] = "Pick shared or own.";
            if (d.Copy.Any(c => CopyParts.All(p => p.Key != c))) bad["copy"] = "Unknown thing to copy.";
            return bad;
        }

        /// <summary>
        /// Adds a centre to the signed-in admin's chain: its own database, the admin's account there, the chosen staff, the
        /// names and the settings copied from a centre of the chain. Runs to the end once started, so nothing is left half made.
        /// </summary>
        public async Task<(string? Key, Dictionary<string, string>? Bad, string? Problem)> CreateAsync(NewCentre d, string agentId, CancellationToken ct)
        {
            var bad = Check(d, _orgs.Default.Key, out var key);
            if (bad.Count > 0 || key == null) return (null, bad, null);
            var name = d.Name!.Trim();
            var kind = d.Kind!;
            var town = d.Town!.Trim();

            // The admin and the staff, read from this centre's database.
            var here = OrgScope.Current ?? _orgs.Default;
            var people = await InCentreAsync(here, async sp =>
            {
                var db = sp.GetRequiredService<IMarketingDbContext>();
                var ids = d.Staff.Append(agentId).Distinct().ToList();
                return await db.Agents.AsNoTracking().Where(a => ids.Contains(a.AgentId) && a.IsActive).ToListAsync(ct);
            });
            var meAgent = people.FirstOrDefault(p => p.AgentId == agentId);
            if (meAgent == null || meAgent.Role != RoleChecks.Admin) return (null, null, "Only an admin can add a centre.");

            OrgInfo? from = null;
            if (!string.IsNullOrWhiteSpace(d.CopyFrom))
            {
                var mine = await MineAsync(agentId, ct);
                var allowed = mine?.Centres.Any(c => c.Key == d.CopyFrom) ?? d.CopyFrom == CurrentKey;
                from = allowed ? _orgs.Find(d.CopyFrom) : null;
                if (from == null) return (null, new() { ["copyFrom"] = "Pick a centre of your chain to copy from." }, null);
            }

            if (!await OneAtATime.WaitAsync(TimeSpan.FromSeconds(45), ct)) return (null, null, "Another centre is being set up. Try again in a minute.");
            try
            {
                var (chain, me) = await EnsureChainAsync(agentId, meAgent.Name, ct);
                var org = new OrgInfo(key, name, OrgNames.DatabaseFor(key), kind);

                // 1. Reserve the name in the platform's list.
                var rowId = await PlatformAsync(async db =>
                {
                    var since = DateTime.UtcNow.AddHours(-24);
                    if (await db.Organisations.CountAsync(o => o.CreatedAt > since && o.ChainId == chain.Id, ct) >= 10) return Guid.Empty;
                    var row = await db.Organisations.FirstOrDefaultAsync(o => o.Key == key, ct);
                    if (row != null && row.Status is not ("failed" or "setting_up")) return Guid.Empty;
                    if (row == null) { row = new Organisation { Key = key, CreatedAt = DateTime.UtcNow }; db.Organisations.Add(row); }
                    row.Name = name; row.Database = org.Database; row.Status = "setting_up"; row.Kinds = kind; row.Town = town; row.ChainId = chain.Id;
                    await db.SaveChangesAsync(ct);
                    return row.Id;
                });
                if (rowId == Guid.Empty) return (null, new() { ["key"] = "This sign-in name is taken, or ten centres were added today already." }, null);

                // 2. Its database, the people, the names and the copied settings. From here it runs to the end.
                ct = CancellationToken.None;
                var accounts = new Dictionary<string, string>();   // agentId here → agentId there
                try
                {
                    await InCentreAsync(org, async sp =>
                    {
                        await sp.GetRequiredService<IOrgDatabase>().SetUpAsync(ct);
                        var db = sp.GetRequiredService<IMarketingDbContext>();
                        foreach (var p in people) accounts[p.AgentId] = await CopyAccountAsync(db, p, p.AgentId == agentId ? RoleChecks.Admin : p.Role, town, ct);
                        await db.SaveChangesAsync(ct);
                        var settings = sp.GetRequiredService<IAppSettings>();
                        await new PracticeProfile { HospitalName = name, HospitalShort = name, City = town, Address = (d.Address ?? "").Trim() }.SaveAsync(settings, agentId, ct);
                        return true;
                    });
                    if (from != null && d.Copy.Count > 0) await CopySettingsAsync(from, org, d.Copy, agentId, name, town, d.Address, ct);
                }
                catch (Exception ex)
                {
                    _log.LogError(ex, "Could not set up centre {Org}", key);
                    await PlatformAsync(async db => { var r = await db.Organisations.FirstAsync(o => o.Id == rowId); r.Status = "failed"; await db.SaveChangesAsync(CancellationToken.None); return true; });
                    return (null, null, "The centre couldn't be set up. Nothing was lost: try again in a few minutes.");
                }

                // 3. Members, then open it.
                var hereKey = here.Key;
                await PlatformAsync(async db =>
                {
                    var persons = await db.ChainMembers.Where(m => m.ChainId == chain.Id && m.OrgKey == hereKey).ToListAsync(ct);
                    foreach (var (hereId, thereId) in accounts)
                    {
                        var person = persons.FirstOrDefault(m => m.AgentId == hereId);
                        if (person == null)
                        {
                            // A staff member joins the chain: their account here becomes part of it too.
                            person = new ChainMember { ChainId = chain.Id, PersonId = Guid.NewGuid(), OrgKey = hereKey, AgentId = hereId, Name = people.First(p => p.AgentId == hereId).Name, CreatedBy = agentId };
                            db.ChainMembers.Add(person);
                            persons.Add(person);
                        }
                        db.ChainMembers.Add(new ChainMember
                        {
                            ChainId = chain.Id, PersonId = person.PersonId, OrgKey = key, AgentId = thereId, ChainAdmin = person.ChainAdmin,
                            Name = person.Name, CreatedBy = agentId,
                        });
                    }
                    var row = await db.Organisations.FirstAsync(o => o.Id == rowId, ct);
                    row.Status = "active";
                    await db.SaveChangesAsync(ct);
                    return true;
                });
                _orgs.Refresh();
                _log.LogInformation("Centre {Org} added to chain {Chain} by {Agent}", key, chain.Id, agentId);
                return (key, null, null);
            }
            finally { OneAtATime.Release(); }
        }

        /// <summary>
        /// Gives a person an account in a centre's database: the same User ID, name, phone and password where they're free;
        /// the account already there when it is the same phone number. Returns the User ID there.
        /// </summary>
        private static async Task<string> CopyAccountAsync(IMarketingDbContext db, FieldAgent p, string role, string? town, CancellationToken ct)
        {
            var samePhone = await db.Agents.FirstOrDefaultAsync(a => a.Phone == p.Phone, ct);
            if (samePhone != null) { samePhone.IsActive = true; return samePhone.AgentId; }
            var id = p.AgentId;
            if (await db.Agents.AnyAsync(a => a.AgentId == id, ct)) id = $"{p.AgentId}-{Guid.NewGuid().ToString("N")[..4]}";
            db.Agents.Add(new FieldAgent
            {
                AgentId = id, Name = p.Name, Phone = p.Phone, Email = p.Email, Role = role, PasswordHash = p.PasswordHash,
                District = town ?? p.District, Block = p.Block, IsActive = true, MustChangePassword = false, PhotoUrl = p.PhotoUrl,
                ProfileCompleted = p.ProfileCompleted, FirstName = p.FirstName, LastName = p.LastName,
            });
            return id;
        }

        /// <summary>Copies the ticked settings from one centre to another. Names and the address become the new centre's.</summary>
        private async Task CopySettingsAsync(OrgInfo from, OrgInfo to, List<string> parts, string by, string name, string town, string? address, CancellationToken ct)
        {
            // Read everything from the source first, then write it into the new centre.
            var src = await InCentreAsync(from, async sp =>
            {
                var db = sp.GetRequiredService<IMarketingDbContext>();
                var s = sp.GetRequiredService<IAppSettings>();
                return new
                {
                    Departments = parts.Contains("departments") ? await db.Departments.AsNoTracking().ToListAsync(ct) : new(),
                    Doctors = parts.Contains("departments") ? await db.Doctors.AsNoTracking().ToListAsync(ct) : new(),
                    Roles = parts.Contains("roles") ? await db.RolePermissions.AsNoTracking().ToListAsync(ct) : new(),
                    Spend = parts.Contains("spend") ? await db.SpendCategories.AsNoTracking().ToListAsync(ct) : new(),
                    Games = parts.Contains("games") ? await db.Games.AsNoTracking().ToListAsync(ct) : new(),
                    Templates = parts.Contains("whatsapp") ? WhatsAppConfig.TemplateUses.Select(u => (Key: WhatsAppConfig.Prefix + "template." + u.Kind, Value: s.Get(WhatsAppConfig.Prefix + "template." + u.Kind))).Where(x => x.Value != null).ToList() : new(),
                    Desk = parts.Contains("whatsapp") ? ClaudeDeskSettings.Load(s) : null,
                    Playbooks = parts.Contains("playbooks") ? s.Get(Improve.PlaybooksKey) : null,
                    Names = PracticeProfile.Load(s),
                };
            });

            await InCentreAsync(to, async sp =>
            {
                var db = sp.GetRequiredService<IMarketingDbContext>();
                var s = sp.GetRequiredService<IAppSettings>();
                var deptIds = new Dictionary<Guid, Guid>();
                foreach (var dpt in src.Departments)
                {
                    var n = new Department { Name = dpt.Name, IsActive = dpt.IsActive, Order = dpt.Order };
                    deptIds[dpt.Id] = n.Id;
                    db.Departments.Add(n);
                }
                foreach (var doc in src.Doctors)
                    db.Doctors.Add(new Doctor
                    {
                        Name = doc.Name, Qualification = doc.Qualification, OpdDays = doc.OpdDays, OpdTimings = doc.OpdTimings, IsActive = doc.IsActive,
                        DepartmentId = doc.DepartmentId != null && deptIds.TryGetValue(doc.DepartmentId.Value, out var nd) ? nd : null,
                    });
                if (src.Roles.Count > 0)
                {
                    db.RolePermissions.RemoveRange(await db.RolePermissions.ToListAsync(ct));
                    foreach (var r in src.Roles) db.RolePermissions.Add(new RolePermission { Role = r.Role, PageKey = r.PageKey, Level = r.Level, UpdatedBy = by });
                }
                if (src.Spend.Count > 0)
                {
                    var have = await db.SpendCategories.ToListAsync(ct);
                    foreach (var c in src.Spend)
                    {
                        var row = have.FirstOrDefault(h => h.Key == c.Key);
                        if (row == null) { row = new SpendCategory { Key = c.Key, CreatedBy = by }; db.SpendCategories.Add(row); }
                        row.Label = c.Label; row.Nature = c.Nature; row.Color = c.Color; row.Order = c.Order; row.AgentCanUse = c.AgentCanUse; row.Archived = c.Archived;
                    }
                }
                foreach (var g in src.Games)
                {
                    var slug = g.Slug;
                    if (await db.Games.AnyAsync(x => x.Slug == slug, ct)) continue;
                    var copy = JsonSerializer.Deserialize<Game>(JsonSerializer.Serialize(g, Json), Json)!;
                    copy.Id = Guid.NewGuid();
                    db.Games.Add(copy);
                }
                await db.SaveChangesAsync(ct);

                var values = new Dictionary<string, string?>();
                foreach (var (k, v) in src.Templates) values[k] = v;
                if (src.Desk != null)
                {
                    // The reply rules carry the other centre's names: they become this centre's. The key, the documents
                    // and the map pin stay with the other centre; replies start switched off.
                    var desk = src.Desk;
                    var rules = desk.Rules;
                    if (!string.IsNullOrWhiteSpace(rules)) rules = Rename(rules, src.Names, name, town, address);
                    var fresh = new ClaudeDeskSettings
                    {
                        Mode = "off", Model = desk.Model, Rules = rules, DailyCap = desk.DailyCap, PerChatCap = desk.PerChatCap,
                        WaitSeconds = desk.WaitSeconds, StaffQuietMinutes = desk.StaffQuietMinutes,
                        Lat = 0, Lng = 0, PlaceName = name, PlaceAddress = address ?? "", MapsUrl = "",
                    };
                    values[ClaudeDeskSettings.Key] = JsonSerializer.Serialize(fresh, Json);
                }
                if (!string.IsNullOrWhiteSpace(src.Playbooks))
                {
                    List<Playbook>? books = null;
                    try { books = JsonSerializer.Deserialize<List<Playbook>>(src.Playbooks, Json); } catch (JsonException) { }
                    if (books != null)
                    {
                        var kept = books.Where(b => b.Active != null).Select(b => new Playbook
                        {
                            Key = b.Key, Title = b.Title, Area = b.Area,
                            Versions = new() { new PlaybookVersion { N = 1, Text = Rename(b.Active!.Text, src.Names, name, town, address), Why = "Copied from " + from.Name, Status = "active", By = by, DecidedBy = by, DecidedAt = DateTime.UtcNow } },
                        }).ToList();
                        values[Improve.PlaybooksKey] = JsonSerializer.Serialize(kept, Json);
                    }
                }
                if (values.Count > 0) await s.SetAsync(values, Array.Empty<string>(), by, ct);
                return true;
            });
        }

        /// <summary>The source centre's hospital name, town and address in copied text become the new centre's.</summary>
        public static string Rename(string text, PracticeProfile source, string name, string town, string? address)
        {
            var t = text;
            if (!string.IsNullOrWhiteSpace(source.Address) && !string.IsNullOrWhiteSpace(address)) t = t.Replace(source.Address, address.Trim());
            foreach (var old in new[] { source.HospitalName, source.HospitalShort }.Where(x => !string.IsNullOrWhiteSpace(x)).OrderByDescending(x => x.Length))
                t = t.Replace(old, name);
            if (!string.IsNullOrWhiteSpace(source.City) && source.City != town) t = t.Replace(source.City, town);
            return t;
        }

        // ─── The board ───

        public sealed record BoardRow(string Key, string Name, string? Kinds, string? Town, bool HeadOffice, string Status,
            int Leads, int Booked, int Came, double? MedianReplyMinutes, decimal? Spend, decimal? SpendPerPatient, int LateCallbacks, int ChatsWaiting,
            int SentOut, int ReceivedIn, string? Error);

        /// <summary>The Improve figures of every centre the person can open, side by side, with patients sent between centres.</summary>
        public async Task<(Mine? Mine, List<BoardRow> Rows)> BoardAsync(string agentId, int days, CancellationToken ct)
        {
            var mine = await MineAsync(agentId, ct);
            if (mine == null) return (null, new());
            var since = DateTime.UtcNow.AddDays(-days);
            var transfers = await PlatformAsync(db => db.ChainTransfers.AsNoTracking().Where(t => t.ChainId == mine.ChainId && t.At >= since).ToListAsync(ct));
            var rows = new List<BoardRow>();
            foreach (var c in mine.Centres)
            {
                var sent = transfers.Count(t => t.FromOrg == c.Key);
                var received = transfers.Count(t => t.ToOrg == c.Key);
                var org = _orgs.Find(c.Key);
                if (org == null || c.Status != "active")
                {
                    rows.Add(new BoardRow(c.Key, c.Name, c.Kinds, c.Town, c.HeadOffice, c.Status, 0, 0, 0, null, null, null, 0, 0, sent, received, null));
                    continue;
                }
                try
                {
                    var card = await InCentreAsync(org, sp => sp.GetRequiredService<Improve>().ScorecardAsync(days, ct));
                    decimal? spend = card.Spend.GoogleAds == null && card.Spend.Meta == null ? null : (card.Spend.GoogleAds ?? 0) + (card.Spend.Meta ?? 0);
                    rows.Add(new BoardRow(c.Key, c.Name, c.Kinds, c.Town, c.HeadOffice, c.Status, card.Now.Leads, card.Now.Booked, card.Now.Arrived,
                        card.Now.MedianReplyMinutes, spend, spend != null && card.Now.Arrived > 0 ? Math.Round(spend.Value / card.Now.Arrived) : null,
                        card.Callbacks.Late, card.ChatsUnanswered, sent, received, null));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log.LogWarning(ex, "Chain board: figures for {Org} failed", c.Key);
                    rows.Add(new BoardRow(c.Key, c.Name, c.Kinds, c.Town, c.HeadOffice, c.Status, 0, 0, 0, null, null, null, 0, 0, sent, received, "Figures couldn't be read just now."));
                }
            }
            return (mine, rows);
        }

        // ─── People ───

        public sealed record PersonRow(Guid PersonId, string Name, List<PersonCentre> Centres);
        public sealed record PersonCentre(string Key, string Name, string AgentId, string? Role, bool Active, bool ChainAdmin);

        /// <summary>Everyone in the chain and the centres they work in, with their role in each.</summary>
        public async Task<List<PersonRow>> PeopleAsync(Mine mine, CancellationToken ct)
        {
            var members = await PlatformAsync(db => db.ChainMembers.AsNoTracking().Where(m => m.ChainId == mine.ChainId).ToListAsync(ct));
            var roles = new Dictionary<(string, string), (string Role, bool Active)>();
            foreach (var c in mine.Centres.Where(c => c.Status == "active"))
            {
                var org = _orgs.Find(c.Key);
                if (org == null) continue;
                var ids = members.Where(m => m.OrgKey == c.Key).Select(m => m.AgentId).ToList();
                var found = await InCentreAsync(org, sp => sp.GetRequiredService<IMarketingDbContext>().Agents.AsNoTracking()
                    .Where(a => ids.Contains(a.AgentId)).Select(a => new { a.AgentId, a.Role, a.IsActive }).ToListAsync(ct));
                foreach (var f in found) roles[(c.Key, f.AgentId)] = (f.Role, f.IsActive);
            }
            return members.GroupBy(m => m.PersonId).Select(g => new PersonRow(g.Key, g.First().Name ?? g.First().AgentId,
                g.Select(m =>
                {
                    var r = roles.TryGetValue((m.OrgKey, m.AgentId), out var x) ? x : (Role: "", Active: false);
                    return new PersonCentre(m.OrgKey, mine.Centres.FirstOrDefault(c => c.Key == m.OrgKey)?.Name ?? m.OrgKey, m.AgentId, r.Role, r.Active, m.ChainAdmin);
                }).OrderBy(c => c.Name).ToList())).OrderBy(p => p.Name).ToList();
        }

        /// <summary>Staff of this centre who aren't in the chain yet, so an admin can give them more centres.</summary>
        public async Task<List<(string AgentId, string Name, string Role)>> NotYetInChainAsync(Mine mine, CancellationToken ct)
        {
            var key = CurrentKey;
            var inChain = await PlatformAsync(db => db.ChainMembers.AsNoTracking().Where(m => m.ChainId == mine.ChainId && m.OrgKey == key).Select(m => m.AgentId).ToListAsync(ct));
            var all = await InCentreAsync(OrgScope.Current ?? _orgs.Default, sp => sp.GetRequiredService<IMarketingDbContext>().Agents.AsNoTracking()
                .Where(a => a.IsActive).Select(a => new { a.AgentId, a.Name, a.Role }).ToListAsync(ct));
            // The role check is C#, so it runs after the rows are read (EF can't turn it into SQL).
            return all.Where(a => RoleChecks.IsDashboardRole(a.Role) && !inChain.Contains(a.AgentId)).Select(a => (a.AgentId, a.Name, a.Role)).ToList();
        }

        /// <summary>Gives a person (by their chain person id, or a User ID in this centre) access to another centre with a role there.</summary>
        public async Task<string?> GrantAsync(Mine mine, Guid? personId, string? agentIdHere, string toKey, string role, string by, CancellationToken ct)
        {
            if (!mine.ChainAdmin) return "Only a chain admin gives people centres.";
            if (RoleChecks.CanonicalDashboardRole(role) != role) return "Pick a role.";
            var target = mine.Centres.FirstOrDefault(c => c.Key == toKey && c.Status == "active");
            var org = target == null ? null : _orgs.Find(toKey);
            if (org == null) return "Pick a centre of the chain.";

            // Who they are: their account in a centre where they already work.
            var members = await PlatformAsync(db => db.ChainMembers.AsNoTracking().Where(m => m.ChainId == mine.ChainId).ToListAsync(ct));
            ChainMember? any = personId != null ? members.FirstOrDefault(m => m.PersonId == personId) : members.FirstOrDefault(m => m.OrgKey == CurrentKey && m.AgentId == agentIdHere);
            var sourceKey = any?.OrgKey ?? CurrentKey;
            var sourceId = any?.AgentId ?? agentIdHere;
            if (sourceId == null) return "Pick a person.";
            var sourceOrg = _orgs.Find(sourceKey);
            if (sourceOrg == null) return "That person's centre isn't open.";
            var agent = await InCentreAsync(sourceOrg, sp => sp.GetRequiredService<IMarketingDbContext>().Agents.AsNoTracking().FirstOrDefaultAsync(a => a.AgentId == sourceId, ct));
            if (agent == null) return "That person wasn't found.";

            var pid = any?.PersonId ?? Guid.NewGuid();
            var existing = members.FirstOrDefault(m => m.PersonId == pid && m.OrgKey == toKey);
            var thereId = await InCentreAsync(org, async sp =>
            {
                var db = sp.GetRequiredService<IMarketingDbContext>();
                string id;
                if (existing != null)
                {
                    var acc = await db.Agents.FirstOrDefaultAsync(a => a.AgentId == existing.AgentId, ct);
                    if (acc != null) { acc.Role = role; acc.IsActive = true; }
                    id = existing.AgentId;
                }
                else id = await CopyAccountAsync(db, agent, role, target!.Town, ct);
                var acct = await db.Agents.FirstOrDefaultAsync(a => a.AgentId == id, ct);
                if (acct != null) acct.Role = role;
                await db.SaveChangesAsync(ct);
                return id;
            });
            await PlatformAsync(async db =>
            {
                if (any == null)
                    db.ChainMembers.Add(new ChainMember { ChainId = mine.ChainId, PersonId = pid, OrgKey = sourceKey, AgentId = sourceId, Name = agent.Name, CreatedBy = by });
                if (existing == null)
                    db.ChainMembers.Add(new ChainMember { ChainId = mine.ChainId, PersonId = pid, OrgKey = toKey, AgentId = thereId, Name = agent.Name, CreatedBy = by });
                await db.SaveChangesAsync(ct);
                return true;
            });
            return null;
        }

        /// <summary>Takes a person out of one centre: their account there is switched off. A chain admin can't take away their own last centre.</summary>
        public async Task<string?> RevokeAsync(Mine mine, Guid personId, string fromKey, string by, CancellationToken ct)
        {
            if (!mine.ChainAdmin) return "Only a chain admin changes who works where.";
            var member = await PlatformAsync(db => db.ChainMembers.AsNoTracking().FirstOrDefaultAsync(m => m.ChainId == mine.ChainId && m.PersonId == personId && m.OrgKey == fromKey, ct));
            if (member == null) return "They don't work there.";
            if (personId == mine.PersonId && fromKey == CurrentKey) return "You can't take yourself out of the centre you are in.";
            var org = _orgs.Find(fromKey);
            if (org != null)
                await InCentreAsync(org, async sp =>
                {
                    var db = sp.GetRequiredService<IMarketingDbContext>();
                    var acc = await db.Agents.FirstOrDefaultAsync(a => a.AgentId == member.AgentId, ct);
                    if (acc != null) acc.IsActive = false;
                    await db.SaveChangesAsync(ct);
                    return true;
                });
            await PlatformAsync(async db =>
            {
                var m = await db.ChainMembers.FirstAsync(x => x.Id == member.Id, ct);
                db.ChainMembers.Remove(m);
                await db.SaveChangesAsync(ct);
                return true;
            });
            _log.LogInformation("{By} took person {Person} out of centre {Org}", by, personId, fromKey);
            return null;
        }

        // ─── Sending a patient to another centre ───

        public sealed class SendLead
        {
            public string? To { get; set; }
            public string? Note { get; set; }
            public bool WithReports { get; set; } = true;
            public bool WithChat { get; set; }
        }

        /// <summary>
        /// Sends a lead to another centre of the chain: the other centre gets a new lead with the name, phone and note (and,
        /// when ticked, what was read from their reports and the chat so far). Each centre keeps its own record.
        /// </summary>
        public async Task<(Guid? ToLeadId, string? Problem)> SendAsync(Mine mine, Guid leadId, SendLead d, string by, string byName, CancellationToken ct)
        {
            var toKey = (d.To ?? "").Trim();
            if (toKey == CurrentKey) return (null, "Pick another centre.");
            var target = mine.Centres.FirstOrDefault(c => c.Key == toKey && c.Status == "active");
            var org = target == null ? null : _orgs.Find(toKey);
            if (org == null) return (null, "Pick a centre of the chain that you work in.");
            var note = (d.Note ?? "").Trim();
            if (note.Length > 1000) note = note[..1000];
            var fromName = mine.Centres.FirstOrDefault(c => c.Current)?.Name ?? CurrentKey;

            var here = OrgScope.Current ?? _orgs.Default;
            var src = await InCentreAsync(here, async sp =>
            {
                var db = sp.GetRequiredService<IMarketingDbContext>();
                var l = await db.Leads.AsNoTracking().FirstOrDefaultAsync(x => x.Id == leadId, ct);
                if (l == null) return null;
                var reports = new List<string>();
                if (d.WithReports)
                {
                    // What the desk read from each report they sent (the values and a short observation), not the files.
                    var files = await db.WaMessages.AsNoTracking().Where(m => m.Phone == l.Phone && m.Direction == "in" && (m.Type == "image" || m.Type == "document") && m.ParamsJson != null)
                        .OrderBy(m => m.CreatedAt).Take(20).ToListAsync(ct);
                    foreach (var f in files.Where(PatientReports.IsReport))
                    {
                        var x = PatientReports.Fields(f);
                        var line = string.Join(" · ", new[] { x.GetValueOrDefault("reportData"), x.GetValueOrDefault("reportNote") }.Where(v => !string.IsNullOrWhiteSpace(v)));
                        if (line.Length > 0) reports.Add($"{(f.CreatedAt + IstClock.Offset):d MMM}: {line}");
                    }
                }
                var chat = !d.WithChat ? new List<WaMessage>() : await db.WaMessages.AsNoTracking()
                    .Where(m => m.Phone == l.Phone && m.Status != "blocked").OrderByDescending(m => m.CreatedAt).Take(30).ToListAsync(ct);
                return new { Lead = l, Reports = reports, Chat = chat };
            });
            if (src == null) return (null, "That lead wasn't found.");

            var toLead = await InCentreAsync(org, async sp =>
            {
                var db = sp.GetRequiredService<IMarketingDbContext>();
                // One lead per phone in each centre: when the other centre already knows this person (often the case with a
                // shared WhatsApp number), the patient is added to that lead instead of a second one.
                var lead = await db.Leads.FirstOrDefaultAsync(x => x.Phone == src.Lead.Phone, ct);
                var sentLine = $"Sent from {fromName} by {byName}" + (note.Length > 0 ? ": " + note : "");
                if (lead == null)
                {
                    lead = new Lead
                    {
                        Name = src.Lead.Name, Phone = src.Lead.Phone, Source = "centre", SourceRef = fromName, Department = src.Lead.Department,
                        Note = note.Length > 0 ? note : $"Sent from {fromName}", Status = "new", CreatedBy = null,
                    };
                    db.Leads.Add(lead);
                    db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "created", Text = sentLine });
                }
                else
                {
                    if (lead.Status is "lost" or "admitted" or "arrived")
                    {
                        db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "reopened", Text = $"Sent again from {fromName}; back to New (was {LeadInbox.StatusLabel(lead.Status).ToLowerInvariant()})." });
                        lead.Status = "new"; lead.LostReason = null; lead.ClosedAt = null;
                    }
                    lead.LastActivityAt = DateTime.UtcNow;
                    if (string.IsNullOrWhiteSpace(lead.Department)) lead.Department = src.Lead.Department;
                    db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "note", Text = sentLine });
                }
                foreach (var r in src.Reports)
                    db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "note", Text = "Report read at " + fromName + ": " + (r.Length > 1800 ? r[..1800] : r) });
                if (src.Chat.Count > 0)
                {
                    var chatText = ClaudeDesk.Transcript(src.Chat);
                    db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "note", Text = "WhatsApp chat at " + fromName + ":\n" + (chatText.Length > 1900 ? chatText[^1900..] : chatText) });
                }
                await db.SaveChangesAsync(ct);
                return lead.Id;
            });

            await InCentreAsync(here, async sp =>
            {
                var db = sp.GetRequiredService<IMarketingDbContext>();
                db.LeadActivities.Add(new LeadActivity { LeadId = leadId, Kind = "note", Text = $"Sent to {target!.Name}" + (note.Length > 0 ? ": " + note : ""), By = by });
                await db.SaveChangesAsync(ct);
                return true;
            });
            var fromKey = CurrentKey;
            await PlatformAsync(async db =>
            {
                db.ChainTransfers.Add(new ChainTransfer { ChainId = mine.ChainId, FromOrg = fromKey, FromLeadId = leadId, ToOrg = toKey, ToLeadId = toLead, Note = note.Length > 0 ? note : null, By = by });
                await db.SaveChangesAsync(ct);
                return true;
            });
            return (toLead, null);
        }

        public sealed record TransferRow(Guid Id, string FromKey, string FromName, string ToKey, string ToName, string? Name, string? Note, DateTime At, string? Status, Guid FromLeadId, Guid ToLeadId);

        /// <summary>Patients sent to or from this centre (or the whole chain, for a chain admin), with what happened at the other end.</summary>
        public async Task<List<TransferRow>> TransfersAsync(Mine mine, Guid? leadId, int days, CancellationToken ct)
        {
            var key = CurrentKey;
            var since = DateTime.UtcNow.AddDays(-Math.Clamp(days, 1, 365));
            var list = await PlatformAsync(db =>
            {
                var q = db.ChainTransfers.AsNoTracking().Where(t => t.ChainId == mine.ChainId && t.At >= since);
                if (leadId != null) q = q.Where(t => (t.FromOrg == key && t.FromLeadId == leadId) || (t.ToOrg == key && t.ToLeadId == leadId));
                else if (!mine.ChainAdmin) q = q.Where(t => t.FromOrg == key || t.ToOrg == key);
                return q.OrderByDescending(t => t.At).Take(200).ToListAsync(ct);
            });
            var names = mine.Centres.ToDictionary(c => c.Key, c => c.Name);
            var status = new Dictionary<Guid, (string Name, string Status)>();
            foreach (var g in list.GroupBy(t => t.ToOrg))
            {
                var org = _orgs.Find(g.Key);
                if (org == null || !names.ContainsKey(g.Key)) continue;
                var ids = g.Select(t => t.ToLeadId).ToList();
                var found = await InCentreAsync(org, sp => sp.GetRequiredService<IMarketingDbContext>().Leads.AsNoTracking()
                    .Where(l => ids.Contains(l.Id)).Select(l => new { l.Id, l.Name, l.Status }).ToListAsync(ct));
                foreach (var f in found) status[f.Id] = (f.Name, f.Status);
            }
            return list.Select(t => new TransferRow(t.Id, t.FromOrg, names.GetValueOrDefault(t.FromOrg, t.FromOrg), t.ToOrg, names.GetValueOrDefault(t.ToOrg, t.ToOrg),
                status.TryGetValue(t.ToLeadId, out var s) ? s.Name : null, t.Note, t.At, status.TryGetValue(t.ToLeadId, out var s2) ? s2.Status : null, t.FromLeadId, t.ToLeadId)).ToList();
        }
    }
}
