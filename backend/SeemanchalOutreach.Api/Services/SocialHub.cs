using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// A platform Social → Publish can post to. Direct ones NexMarket posts to itself once connected; the rest (and any
    /// direct one that isn't connected) are assisted: NexMarket prepares the text, picture and tracked link, opens the
    /// platform, and a person posts it and pastes the link back.
    /// </summary>
    public sealed record SocialPlatform(
        string Key, string Label, string Prefix, string Channel, bool CanDirect, int MaxChars,
        bool NeedsPicture, bool LinkInText, bool HasTitle, string? PlaceLabel, string Note);

    public static class SocialPlatforms
    {
        public static readonly SocialPlatform[] All =
        {
            new("facebook", "Facebook Page", "FB", "facebook", true, 60000, false, true, false, null, "Uses the Page connected in Setup above."),
            new("instagram", "Instagram", "IG", "instagram", true, 2200, true, false, false, null, "Needs a JPG picture. Links in captions can't be clicked, so the post ends with the WhatsApp code line."),
            new("gbp", "Google Business Profile", "GBP", "google", true, 1500, false, false, false, null, "Shows on Google Search and Maps. The link becomes the post's Learn more button. No phone numbers in the text."),
            new("x", "X (Twitter)", "X", "x", true, 280, false, true, false, null, "280 characters; emoji count double. X bills each post to the developer account."),
            new("linkedin", "LinkedIn", "LI", "linkedin", true, 3000, false, true, false, null, "Posts as the company page (needs LinkedIn's Community Management API) or as one person's own profile, as chosen in Setup."),
            new("threads", "Threads", "TH", "threads", true, 500, false, true, false, null, "Posts as the Instagram-linked Threads profile."),
            new("telegram", "Telegram channel", "TG", "telegram", true, 4096, false, true, false, null, "Posts through a bot that is an admin of the channel."),
            new("quora", "Quora", "QR", "quora", false, 20000, false, true, false, "Question link (optional)", "No Quora API: copy the answer, paste it on Quora, then paste the answer's link here."),
            new("reddit", "Reddit", "RD", "reddit", false, 40000, false, true, true, "Subreddit", "Most subreddits remove promotion. Post helpful information in places that allow it."),
            new("substack", "Substack", "SS", "substack", false, 100000, false, true, true, "Substack address", "No Substack API: NexMarket opens the editor with nothing filled in; paste the text there."),
            new("sharechat", "ShareChat / Moj", "SC", "sharechat", false, 5000, false, true, false, null, "Posted from the phone app. Copy the text and save the picture first."),
            new("snapchat", "Snapchat", "SN", "snapchat", false, 250, false, false, false, null, "Posted from the Snapchat app as a Story or Spotlight on his public profile. Copy the text and save the picture first."),
            new("practo", "Practo", "PR", "practo", false, 3000, false, false, false, null, "Posted from his Practo doctor account (Practo Pro). Copy the text there, then paste the post's link here."),
            new("justdial", "Justdial", "JD", "justdial", false, 1000, false, false, false, null, "Added to the hospital's Justdial listing from the Justdial for Business app. No phone numbers: the listing has them."),
            new("wachannel", "WhatsApp Channel", "WC", "wachannel", false, 1500, false, true, false, null, "Posted from the WhatsApp Business app: Updates → his channel. Copy the text, then paste the post's link here."),
        };

        public static SocialPlatform? Find(string? key) => All.FirstOrDefault(p => p.Key == key);
        public static string Label(string key) => Find(key)?.Label ?? key;

        /// <summary>
        /// How long X counts a text: web addresses count 23, and characters above the first 4,352 (emoji, Chinese,
        /// Japanese) count 2 each, as X's own counter does. Hindi, Bengali and Urdu letters count 1.
        /// </summary>
        public static int XLength(string text)
        {
            var n = 0;
            var withoutUrls = UrlRx.Replace(text, m => { n += 23; return ""; });
            for (var i = 0; i < withoutUrls.Length; i++)
            {
                int cp = char.ConvertToUtf32(withoutUrls, i);
                if (char.IsHighSurrogate(withoutUrls[i])) i++;
                n += cp <= 4351 || (cp >= 8192 && cp <= 8205) || (cp >= 8208 && cp <= 8223) || (cp >= 8242 && cp <= 8247) ? 1 : 2;
            }
            return n;
        }

        public static int Length(string platform, string text) => platform == "x" ? XLength(text) : new StringInfo(text).LengthInTextElements;

        public static readonly Regex UrlRx = new(@"https?://\S+", RegexOptions.IgnoreCase);
        /// <summary>Ten or more digits in a row (spaces and dashes allowed): a phone number Google would refuse.</summary>
        public static readonly Regex PhoneRx = new(@"(?<!\d)(\+?\d[\d\s\-]{8,}\d)(?!\d)");

        /// <summary>A tracked-link code for a post on one platform: X-STONE-01, LI-PROSTAT-02.</summary>
        public static string Code(SocialPlatform p, string? topic, string body, Func<string, bool> taken)
        {
            var words = Regex.Replace(((topic ?? "") + " " + body).ToUpperInvariant(), @"[^A-Z0-9 ]", " ")
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(w => w.Length >= 3 && w is not ("THE" or "AND" or "FOR" or "WITH" or "YOUR" or "FROM" or "THIS" or "THAT" or "HTTP" or "HTTPS" or "WWW"))
                .ToList();
            var word = words.FirstOrDefault() ?? "POST";
            var room = 16 - p.Prefix.Length - 4;
            if (word.Length > room) word = word[..room];
            for (var i = 1; i < 100; i++)
            {
                var c = $"{p.Prefix}-{word}-{i:D2}";
                if (!taken(c)) return c;
            }
            return $"{p.Prefix}-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
        }
    }

    /// <summary>Connections for the platforms that aren't Meta or Google, saved as social.{platform}.{key}; secrets encrypted.</summary>
    public static class SocialKeys
    {
        public const string Prefix = "social.";
        private static readonly HashSet<string> Secret = new() { "clientSecret", "appSecret", "accessToken", "refreshToken", "botToken", "oauthState", "verifier" };

        public static string? Get(IAppSettings s, string platform, string key) => s.Get($"{Prefix}{platform}.{key}");
        public static bool Unreadable(IAppSettings s, string platform, string key) => s.Unreadable($"{Prefix}{platform}.{key}");

        public static DateTime? Date(IAppSettings s, string platform, string key) =>
            DateTime.TryParse(Get(s, platform, key), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : null;

        public static Task SaveAsync(IAppSettings s, string platform, Dictionary<string, string?> values, string by, CancellationToken ct) =>
            s.SetAsync(values.ToDictionary(kv => $"{Prefix}{platform}.{kv.Key}", kv => kv.Value),
                values.Keys.Where(Secret.Contains).Select(k => $"{Prefix}{platform}.{k}").ToList(), by, ct);

        /// <summary>Who is connected on a platform, for Setup and the composer; null when it isn't.</summary>
        public static (bool Connected, string? Account, DateTime? ExpiresAt) Status(IAppSettings s, string platform)
        {
            switch (platform)
            {
                case "facebook":
                {
                    var m = MetaConfig.Load(s);
                    return (m.PageConnected, m.PageName, null);
                }
                case "instagram":
                {
                    var m = MetaConfig.Load(s);
                    return (m.PageConnected && !string.IsNullOrWhiteSpace(m.IgId), m.IgUsername == null ? null : "@" + m.IgUsername, null);
                }
                case "gbp":
                {
                    var g = GoogleConfig.Load(s);
                    return (g.Connected && !string.IsNullOrWhiteSpace(g.GbpLocation) && !string.IsNullOrWhiteSpace(g.GbpAccount), g.GbpName, null);
                }
                case "x":
                    return (Get(s, "x", "refreshToken") != null, Get(s, "x", "handle") is { } h ? "@" + h : null, null);
                case "linkedin":
                {
                    var exp = Date(s, "linkedin", "expiresAt");
                    var person = Get(s, "linkedin", "postAs") == "person";
                    var ok = Get(s, "linkedin", "accessToken") != null && Get(s, "linkedin", person ? "personId" : "orgId") != null
                        && (exp == null || exp > DateTime.UtcNow || Get(s, "linkedin", "refreshToken") != null);
                    return (ok, Get(s, "linkedin", person ? "personName" : "orgName"), exp);
                }
                case "threads":
                    return (Get(s, "threads", "accessToken") != null && Get(s, "threads", "userId") != null,
                        Get(s, "threads", "username") is { } u ? "@" + u : null, Date(s, "threads", "expiresAt"));
                case "telegram":
                    return (Get(s, "telegram", "botToken") != null && Get(s, "telegram", "chatId") != null, Get(s, "telegram", "chatTitle"), null);
                default:
                    return (false, null, null);
            }
        }
    }

    public sealed record SocialPicture(byte[] Bytes, string Type, string Name, string? PublicUrl);
    public sealed record SocialResult(bool Ok, string? Id, string? Url, string? Error)
    {
        public static SocialResult Fail(string error) => new(false, null, null, error);
    }

    /// <summary>
    /// Posting to each platform's own API, with the hospital's own connection. Nothing goes through a third-party
    /// service. Each call returns the post's ID and address, or what the platform said.
    /// </summary>
    public class SocialAdapters
    {
        public const string XApi = "https://api.x.com";
        public const string LinkedInApi = "https://api.linkedin.com";
        public const string ThreadsApi = "https://graph.threads.net";
        public const string DefaultLinkedInVersion = "202605";
        private static readonly JsonSerializerOptions NoNulls = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
        /// <summary>X turns its refresh token over on every use, so two refreshes at once would lose the connection.</summary>
        private static readonly SemaphoreSlim XRefresh = new(1, 1);

        private readonly IHttpClientFactory _http;
        private readonly IAppSettings _settings;
        private readonly GoogleApi _google;
        private readonly ILogger<SocialAdapters> _log;

        public SocialAdapters(IHttpClientFactory http, IAppSettings settings, GoogleApi google, ILogger<SocialAdapters> log)
        {
            _http = http; _settings = settings; _google = google; _log = log;
        }

        private HttpClient Client => _http.CreateClient("social");

        public Task<SocialResult> PublishAsync(string platform, string text, string? linkUrl, SocialPicture? picture, CancellationToken ct) => platform switch
        {
            "x" => XAsync(text, picture, ct),
            "linkedin" => LinkedInAsync(text, picture, ct),
            "threads" => ThreadsAsync(text, picture, ct),
            "telegram" => TelegramAsync(text, picture, ct),
            "facebook" => FacebookAsync(text, picture, ct),
            "instagram" => InstagramAsync(text, picture, ct),
            "gbp" => GbpAsync(text, linkUrl, picture, ct),
            _ => Task.FromResult(SocialResult.Fail($"{SocialPlatforms.Label(platform)} can't be posted to from NexMarket.")),
        };

        // ───────────────────────────── HTTP ─────────────────────────────

        public sealed record Reply(int Status, JsonDocument? Doc, string Text, HttpResponseHeaders? Headers)
        {
            public bool Ok => Status is >= 200 and < 300;
            public JsonElement Root => Doc?.RootElement ?? default;
        }

        public async Task<Reply> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            try
            {
                using (req)
                {
                    using var res = await Client.SendAsync(req, ct);
                    var text = await res.Content.ReadAsStringAsync(ct);
                    JsonDocument? doc = null;
                    try { doc = string.IsNullOrWhiteSpace(text) ? null : JsonDocument.Parse(text); } catch (JsonException) { /* not JSON */ }
                    return new Reply((int)res.StatusCode, doc, text, res.Headers);
                }
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException)
            {
                _log.LogWarning(ex, "Social platform call failed: {Host}", req.RequestUri?.Host);
                return new Reply(0, null, "", null);
            }
        }

        private static HttpRequestMessage Json(HttpMethod m, string url, object body, string? bearer = null)
        {
            var req = new HttpRequestMessage(m, url) { Content = new StringContent(JsonSerializer.Serialize(body, NoNulls), Encoding.UTF8, "application/json") };
            if (bearer != null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            return req;
        }

        private static HttpRequestMessage Form(string url, Dictionary<string, string> form, string? bearer = null)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(form) };
            if (bearer != null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            return req;
        }

        private static ByteArrayContent FileContent(SocialPicture p)
        {
            var c = new ByteArrayContent(p.Bytes);
            c.Headers.ContentType = new MediaTypeHeaderValue(p.Type);
            return c;
        }

        public static string? Str(JsonElement e, params string[] path)
        {
            foreach (var p in path)
            {
                if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out e)) return null;
            }
            return e.ValueKind switch { JsonValueKind.String => e.GetString(), JsonValueKind.Number => e.GetRawText(), _ => null };
        }

        private static string Problem(Reply r, string who)
        {
            if (r.Status == 0) return $"Could not reach {who}. Try again in a minute.";
            var root = r.Root;
            string? msg = null;
            if (root.ValueKind == JsonValueKind.Object)
            {
                msg = Str(root, "error", "message") ?? Str(root, "error_description") ?? Str(root, "detail") ?? Str(root, "message") ?? Str(root, "description") ?? Str(root, "title");
                if (msg == null && root.TryGetProperty("errors", out var errs) && errs.ValueKind == JsonValueKind.Array && errs.GetArrayLength() > 0)
                    msg = Str(errs[0], "message") ?? Str(errs[0], "detail");
                if (msg == null && root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String) msg = e.GetString();
            }
            msg ??= r.Text.Length is > 0 and < 300 ? r.Text : null;
            return r.Status switch
            {
                401 => $"{who} refused the sign-in{(msg != null ? $" ({msg})" : "")}. Connect it again in Setup.",
                402 => $"{who} wants payment on the developer account before it posts{(msg != null ? $" ({msg})" : "")}.",
                403 => $"{who} said this account isn't allowed to post{(msg != null ? $": {msg}" : ".")}",
                429 => $"{who} says too many posts for now. Try again later.",
                _ => $"{who} said {(msg ?? r.Status.ToString(CultureInfo.InvariantCulture))}",
            };
        }

        // ───────────────────────────── X ─────────────────────────────

        public async Task<(string? Token, string? Error)> XTokenAsync(CancellationToken ct, bool force = false)
        {
            var exp = SocialKeys.Date(_settings, "x", "expiresAt");
            var token = SocialKeys.Get(_settings, "x", "accessToken");
            if (!force && token != null && exp > DateTime.UtcNow.AddMinutes(2)) return (token, null);
            await XRefresh.WaitAsync(ct);
            try
            {
                exp = SocialKeys.Date(_settings, "x", "expiresAt");
                token = SocialKeys.Get(_settings, "x", "accessToken");
                if (!force && token != null && exp > DateTime.UtcNow.AddMinutes(2)) return (token, null);
                var refresh = SocialKeys.Get(_settings, "x", "refreshToken");
                var id = SocialKeys.Get(_settings, "x", "clientId");
                var secret = SocialKeys.Get(_settings, "x", "clientSecret");
                if (refresh == null || id == null || secret == null) return (null, "X isn't connected. Connect it in Social → Setup.");
                var req = Form($"{XApi}/2/oauth2/token", new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refresh, ["client_id"] = id });
                req.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{id}:{secret}")));
                var r = await SendAsync(req, ct);
                if (!r.Ok || Str(r.Root, "access_token") is not { } access)
                {
                    if (r.Status is 400 or 401) await SocialKeys.SaveAsync(_settings, "x", new() { ["accessToken"] = null, ["refreshToken"] = null }, "x", ct);
                    return (null, r.Status is 400 or 401 ? "X ended the connection. Connect it again in Social → Setup." : Problem(r, "X"));
                }
                var secs = int.TryParse(Str(r.Root, "expires_in"), out var s) ? s : 7200;
                await SocialKeys.SaveAsync(_settings, "x", new()
                {
                    ["accessToken"] = access, ["refreshToken"] = Str(r.Root, "refresh_token") ?? refresh,
                    ["expiresAt"] = DateTime.UtcNow.AddSeconds(secs).ToString("o"),
                }, "x", ct);
                return (access, null);
            }
            finally { XRefresh.Release(); }
        }

        private async Task<SocialResult> XAsync(string text, SocialPicture? picture, CancellationToken ct)
        {
            var (token, err) = await XTokenAsync(ct);
            if (token == null) return SocialResult.Fail(err!);
            string? mediaId = null;
            if (picture != null)
            {
                var form = new MultipartFormDataContent
                {
                    { FileContent(picture), "media", picture.Name },
                    { new StringContent("tweet_image"), "media_category" },
                    { new StringContent(picture.Type), "media_type" },
                };
                var up = await SendAsync(new HttpRequestMessage(HttpMethod.Post, $"{XApi}/2/media/upload") { Content = form, Headers = { Authorization = new AuthenticationHeaderValue("Bearer", token) } }, ct);
                mediaId = Str(up.Root, "data", "id") ?? Str(up.Root, "media_id_string");
                if (!up.Ok || mediaId == null) return SocialResult.Fail("X didn't take the picture: " + Problem(up, "X"));
            }
            var body = new Dictionary<string, object> { ["text"] = text };
            if (mediaId != null) body["media"] = new { media_ids = new[] { mediaId } };
            var r = await SendAsync(Json(HttpMethod.Post, $"{XApi}/2/tweets", body, token), ct);
            if (!r.Ok || Str(r.Root, "data", "id") is not { } id) return SocialResult.Fail(Problem(r, "X"));
            var handle = SocialKeys.Get(_settings, "x", "handle");
            return new SocialResult(true, id, handle != null ? $"https://x.com/{handle}/status/{id}" : $"https://x.com/i/web/status/{id}", null);
        }

        // ───────────────────────────── LinkedIn ─────────────────────────────

        public HttpRequestMessage LinkedIn(HttpMethod m, string path, string token, object? body = null)
        {
            var req = body == null ? new HttpRequestMessage(m, LinkedInApi + path) : Json(m, LinkedInApi + path, body);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Headers.TryAddWithoutValidation("LinkedIn-Version", SocialKeys.Get(_settings, "linkedin", "version") ?? DefaultLinkedInVersion);
            req.Headers.TryAddWithoutValidation("X-Restli-Protocol-Version", "2.0.0");
            return req;
        }

        public async Task<(string? Token, string? Error)> LinkedInTokenAsync(CancellationToken ct)
        {
            var token = SocialKeys.Get(_settings, "linkedin", "accessToken");
            var exp = SocialKeys.Date(_settings, "linkedin", "expiresAt");
            if (token != null && (exp == null || exp > DateTime.UtcNow.AddMinutes(5))) return (token, null);
            var refresh = SocialKeys.Get(_settings, "linkedin", "refreshToken");
            if (refresh == null) return (null, "The LinkedIn sign-in has ended (LinkedIn asks again every 60 days). Press Connect in Social → Setup.");
            var r = await SendAsync(Form("https://www.linkedin.com/oauth/v2/accessToken", new()
            {
                ["grant_type"] = "refresh_token", ["refresh_token"] = refresh,
                ["client_id"] = SocialKeys.Get(_settings, "linkedin", "clientId") ?? "", ["client_secret"] = SocialKeys.Get(_settings, "linkedin", "clientSecret") ?? "",
            }), ct);
            if (!r.Ok || Str(r.Root, "access_token") is not { } access) return (null, "LinkedIn didn't renew the sign-in. Press Connect in Social → Setup.");
            var secs = int.TryParse(Str(r.Root, "expires_in"), out var s) ? s : 5184000;
            await SocialKeys.SaveAsync(_settings, "linkedin", new()
            {
                ["accessToken"] = access, ["refreshToken"] = Str(r.Root, "refresh_token") ?? refresh, ["expiresAt"] = DateTime.UtcNow.AddSeconds(secs).ToString("o"),
            }, "linkedin", ct);
            return (access, null);
        }

        /// <summary>
        /// LinkedIn reads post text as "little text", where ( ) [ ] { } &lt; &gt; @ | * _ ~ \ are commands, so each is escaped;
        /// #word becomes a real hashtag.
        /// </summary>
        public static string LinkedInText(string text)
        {
            var sb = new StringBuilder(text.Length + 16);
            for (var i = 0; i < text.Length; i++)
            {
                var ch = text[i];
                if (ch == '#')
                {
                    var j = i + 1;
                    while (j < text.Length && (char.IsLetterOrDigit(text[j]) || text[j] == '_' || char.GetUnicodeCategory(text[j]) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark)) j++;
                    if (j > i + 1)
                    {
                        sb.Append("{hashtag|\\#|").Append(text, i + 1, j - i - 1).Append('}');
                        i = j - 1;
                        continue;
                    }
                }
                if ("\\|{}@[]()<>#*_~".IndexOf(ch) >= 0) sb.Append('\\');
                sb.Append(ch);
            }
            return sb.ToString();
        }

        private async Task<SocialResult> LinkedInAsync(string text, SocialPicture? picture, CancellationToken ct)
        {
            var (token, err) = await LinkedInTokenAsync(ct);
            if (token == null) return SocialResult.Fail(err!);
            // As the company page, or as one person's own profile (Setup → LinkedIn → "Post as").
            string org;
            if (SocialKeys.Get(_settings, "linkedin", "postAs") == "person")
            {
                var personId = SocialKeys.Get(_settings, "linkedin", "personId");
                if (personId == null) return SocialResult.Fail("Sign in to LinkedIn again in Social → Setup, with the profile the posts go out from.");
                org = $"urn:li:person:{personId}";
            }
            else
            {
                var orgId = SocialKeys.Get(_settings, "linkedin", "orgId");
                if (orgId == null) return SocialResult.Fail("Pick the LinkedIn page in Social → Setup.");
                org = $"urn:li:organization:{orgId}";
            }
            object? content = null;
            if (picture != null)
            {
                var init = await SendAsync(LinkedIn(HttpMethod.Post, "/rest/images?action=initializeUpload", token, new { initializeUploadRequest = new { owner = org } }), ct);
                var uploadUrl = Str(init.Root, "value", "uploadUrl");
                var image = Str(init.Root, "value", "image");
                if (!init.Ok || uploadUrl == null || image == null) return SocialResult.Fail("LinkedIn didn't take the picture: " + Problem(init, "LinkedIn"));
                var put = new HttpRequestMessage(HttpMethod.Put, uploadUrl) { Content = FileContent(picture) };
                put.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                var up = await SendAsync(put, ct);
                if (!up.Ok) return SocialResult.Fail("LinkedIn didn't take the picture: " + Problem(up, "LinkedIn"));
                content = new { media = new { id = image } };
            }
            var body = new
            {
                author = org,
                commentary = LinkedInText(text),
                visibility = "PUBLIC",
                distribution = new { feedDistribution = "MAIN_FEED", targetEntities = Array.Empty<object>(), thirdPartyDistributionChannels = Array.Empty<object>() },
                content,
                lifecycleState = "PUBLISHED",
                isReshareDisabledByAuthor = false,
            };
            var r = await SendAsync(LinkedIn(HttpMethod.Post, "/rest/posts", token, body), ct);
            if (!r.Ok) return SocialResult.Fail(Problem(r, "LinkedIn"));
            var urn = r.Headers != null && r.Headers.TryGetValues("x-restli-id", out var v) ? v.FirstOrDefault() : null;
            return new SocialResult(true, urn, urn != null ? $"https://www.linkedin.com/feed/update/{urn}/" : null, null);
        }

        // ───────────────────────────── Threads ─────────────────────────────

        public async Task<(string? Token, string? Error)> ThreadsTokenAsync(CancellationToken ct)
        {
            var token = SocialKeys.Get(_settings, "threads", "accessToken");
            if (token == null) return (null, "Threads isn't connected. Connect it in Social → Setup.");
            var exp = SocialKeys.Date(_settings, "threads", "expiresAt");
            var got = SocialKeys.Date(_settings, "threads", "connectedAt");
            if (exp != null && exp < DateTime.UtcNow) return (null, "The Threads sign-in has ended. Press Connect in Social → Setup.");
            // Long-lived Threads tokens last 60 days and can be renewed once they are a day old.
            if (exp != null && exp < DateTime.UtcNow.AddDays(10) && (got == null || got < DateTime.UtcNow.AddDays(-1)))
            {
                var r = await SendAsync(new HttpRequestMessage(HttpMethod.Get, $"{ThreadsApi}/refresh_access_token?grant_type=th_refresh_token&access_token={Uri.EscapeDataString(token)}"), ct);
                if (r.Ok && Str(r.Root, "access_token") is { } fresh)
                {
                    var secs = int.TryParse(Str(r.Root, "expires_in"), out var s) ? s : 5184000;
                    await SocialKeys.SaveAsync(_settings, "threads", new()
                    {
                        ["accessToken"] = fresh, ["expiresAt"] = DateTime.UtcNow.AddSeconds(secs).ToString("o"), ["connectedAt"] = DateTime.UtcNow.ToString("o"),
                    }, "threads", ct);
                    return (fresh, null);
                }
            }
            return (token, null);
        }

        private async Task<SocialResult> ThreadsAsync(string text, SocialPicture? picture, CancellationToken ct)
        {
            var (token, err) = await ThreadsTokenAsync(ct);
            if (token == null) return SocialResult.Fail(err!);
            var user = SocialKeys.Get(_settings, "threads", "userId") ?? "me";
            var form = new Dictionary<string, string> { ["text"] = text, ["access_token"] = token };
            if (picture?.PublicUrl != null) { form["media_type"] = "IMAGE"; form["image_url"] = picture.PublicUrl; }
            else form["media_type"] = "TEXT";
            var make = await SendAsync(Form($"{ThreadsApi}/v1.0/{user}/threads", form), ct);
            if (!make.Ok || Str(make.Root, "id") is not { } container) return SocialResult.Fail(Problem(make, "Threads"));
            if (picture?.PublicUrl != null)
            {
                var ready = await WaitAsync(async () =>
                {
                    var s = await SendAsync(new HttpRequestMessage(HttpMethod.Get, $"{ThreadsApi}/v1.0/{container}?fields=status,error_message&access_token={Uri.EscapeDataString(token)}"), ct);
                    var st = Str(s.Root, "status");
                    return st == "FINISHED" ? (true, null) : st is "ERROR" or "EXPIRED" ? (true, Str(s.Root, "error_message") ?? "Threads couldn't use the picture.") : (false, (string?)null);
                }, ct);
                if (ready != null) return SocialResult.Fail(ready);
            }
            var pub = await SendAsync(Form($"{ThreadsApi}/v1.0/{user}/threads_publish", new() { ["creation_id"] = container, ["access_token"] = token }), ct);
            if (!pub.Ok || Str(pub.Root, "id") is not { } id) return SocialResult.Fail(Problem(pub, "Threads"));
            var link = await SendAsync(new HttpRequestMessage(HttpMethod.Get, $"{ThreadsApi}/v1.0/{id}?fields=permalink&access_token={Uri.EscapeDataString(token)}"), ct);
            return new SocialResult(true, id, Str(link.Root, "permalink"), null);
        }

        /// <summary>Asks every 3 seconds for up to 45 seconds; null when it's ready, else why it isn't.</summary>
        private static async Task<string?> WaitAsync(Func<Task<(bool Done, string? Error)>> check, CancellationToken ct)
        {
            for (var i = 0; i < 15; i++)
            {
                var (done, error) = await check();
                if (done) return error;
                await Task.Delay(TimeSpan.FromSeconds(3), ct);
            }
            return "The platform is still working on the picture. Press Try again in a minute.";
        }

        // ───────────────────────────── Telegram ─────────────────────────────

        public static string TelegramUrl(string token, string method) => $"https://api.telegram.org/bot{token}/{method}";

        private async Task<SocialResult> TelegramAsync(string text, SocialPicture? picture, CancellationToken ct)
        {
            var token = SocialKeys.Get(_settings, "telegram", "botToken");
            var chat = SocialKeys.Get(_settings, "telegram", "chatId");
            if (token == null || chat == null) return SocialResult.Fail("Telegram isn't connected. Add the bot and channel in Social → Setup.");
            Reply r;
            if (picture != null)
            {
                // A photo caption holds 1,024 characters; longer text goes as its own message under the photo.
                var caption = new StringInfo(text).LengthInTextElements <= 1024 ? text : null;
                var form = new MultipartFormDataContent { { new StringContent(chat), "chat_id" }, { FileContent(picture), "photo", picture.Name } };
                if (caption != null) form.Add(new StringContent(caption), "caption");
                r = await SendAsync(new HttpRequestMessage(HttpMethod.Post, TelegramUrl(token, "sendPhoto")) { Content = form }, ct);
                if (r.Ok && caption == null)
                    r = await SendAsync(Json(HttpMethod.Post, TelegramUrl(token, "sendMessage"), new { chat_id = chat, text }), ct);
            }
            else r = await SendAsync(Json(HttpMethod.Post, TelegramUrl(token, "sendMessage"), new { chat_id = chat, text }), ct);
            if (!r.Ok || Str(r.Root, "result", "message_id") is not { } id) return SocialResult.Fail(Problem(r, "Telegram"));
            var user = SocialKeys.Get(_settings, "telegram", "chatUsername");
            return new SocialResult(true, id, user != null ? $"https://t.me/{user}/{id}" : null, null);
        }

        // ───────────────────────────── Facebook and Instagram ─────────────────────────────

        private static string Graph(MetaConfig cfg, string path) => $"https://graph.facebook.com/{cfg.ApiVersion}/{path}";

        private async Task<SocialResult> FacebookAsync(string text, SocialPicture? picture, CancellationToken ct)
        {
            var cfg = MetaConfig.Load(_settings);
            if (!cfg.PageConnected || cfg.PageToken == null) return SocialResult.Fail("The Facebook Page isn't connected. Connect it in Social → Setup.");
            Reply r;
            if (picture != null)
            {
                var form = new MultipartFormDataContent { { new StringContent(text), "message" }, { FileContent(picture), "source", picture.Name } };
                r = await SendAsync(new HttpRequestMessage(HttpMethod.Post, Graph(cfg, $"{cfg.PageId}/photos")) { Content = form, Headers = { Authorization = new AuthenticationHeaderValue("Bearer", cfg.PageToken) } }, ct);
            }
            else r = await SendAsync(Json(HttpMethod.Post, Graph(cfg, $"{cfg.PageId}/feed"), new { message = text }, cfg.PageToken), ct);
            var id = Str(r.Root, "post_id") ?? Str(r.Root, "id");
            if (!r.Ok || id == null) return SocialResult.Fail(Problem(r, "Facebook") + (r.Status == 403 ? " The token needs pages_manage_posts." : ""));
            var link = await SendAsync(new HttpRequestMessage(HttpMethod.Get, Graph(cfg, $"{id}?fields=permalink_url")) { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", cfg.PageToken) } }, ct);
            return new SocialResult(true, id, Str(link.Root, "permalink_url"), null);
        }

        private async Task<SocialResult> InstagramAsync(string text, SocialPicture? picture, CancellationToken ct)
        {
            var cfg = MetaConfig.Load(_settings);
            if (!cfg.PageConnected || cfg.PageToken == null || string.IsNullOrWhiteSpace(cfg.IgId)) return SocialResult.Fail("Instagram isn't connected. Connect the Page with its Instagram account in Social → Setup.");
            if (picture?.PublicUrl == null) return SocialResult.Fail("Instagram needs a picture.");
            if (picture.Type != "image/jpeg") return SocialResult.Fail("Instagram only takes JPG pictures. Save the picture as JPG and add it again.");
            var make = await SendAsync(Json(HttpMethod.Post, Graph(cfg, $"{cfg.IgId}/media"), new { image_url = picture.PublicUrl, caption = text }, cfg.PageToken), ct);
            if (!make.Ok || Str(make.Root, "id") is not { } container)
                return SocialResult.Fail(Problem(make, "Instagram") + (make.Status == 403 ? " The token needs instagram_content_publish." : ""));
            var ready = await WaitAsync(async () =>
            {
                var s = await SendAsync(new HttpRequestMessage(HttpMethod.Get, Graph(cfg, $"{container}?fields=status_code")) { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", cfg.PageToken) } }, ct);
                var st = Str(s.Root, "status_code");
                return st is "FINISHED" or "PUBLISHED" ? (true, null) : st is "ERROR" or "EXPIRED" ? (true, "Instagram couldn't use the picture.") : (false, (string?)null);
            }, ct);
            if (ready != null) return SocialResult.Fail(ready);
            var pub = await SendAsync(Json(HttpMethod.Post, Graph(cfg, $"{cfg.IgId}/media_publish"), new { creation_id = container }, cfg.PageToken), ct);
            if (!pub.Ok || Str(pub.Root, "id") is not { } id) return SocialResult.Fail(Problem(pub, "Instagram"));
            var link = await SendAsync(new HttpRequestMessage(HttpMethod.Get, Graph(cfg, $"{id}?fields=permalink")) { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", cfg.PageToken) } }, ct);
            return new SocialResult(true, id, Str(link.Root, "permalink"), null);
        }

        // ───────────────────────────── Google Business Profile ─────────────────────────────

        private async Task<SocialResult> GbpAsync(string text, string? linkUrl, SocialPicture? picture, CancellationToken ct)
        {
            var g = GoogleConfig.Load(_settings);
            if (!g.Connected || g.GbpAccount == null || g.GbpLocation == null) return SocialResult.Fail("Google Business Profile isn't connected. Pick the profile in Google → Setup.");
            var body = new Dictionary<string, object> { ["languageCode"] = Regex.IsMatch(text, @"[\u0900-\u097F]") ? "hi" : "en", ["summary"] = text, ["topicType"] = "STANDARD" };
            if (linkUrl != null) body["callToAction"] = new { actionType = "LEARN_MORE", url = linkUrl };
            if (picture?.PublicUrl != null) body["media"] = new[] { new { mediaFormat = "PHOTO", sourceUrl = picture.PublicUrl } };
            var r = await _google.PostAsync(g, $"https://mybusiness.googleapis.com/v4/{g.GbpAccount}/{g.GbpLocation}/localPosts", body, ct);
            if (!r.Ok || r.Doc == null) return SocialResult.Fail("Google said " + (r.Error ?? r.Status.ToString(CultureInfo.InvariantCulture)));
            using (r.Doc) return new SocialResult(true, Str(r.Doc.RootElement, "name"), Str(r.Doc.RootElement, "searchUrl"), null);
        }

        /// <summary>Where a person posts it by hand: the platform's own share page with the text filled in where it allows that.</summary>
        public static string HandUrl(string platform, string text, string? title, string? place, string? linkUrl, MetaConfig meta)
        {
            static string E(string? s) => Uri.EscapeDataString(s ?? "");
            switch (platform)
            {
                case "x": return "https://x.com/intent/post?text=" + E(text);
                case "linkedin": return "https://www.linkedin.com/feed/?shareActive=true&text=" + E(text);
                case "threads": return "https://www.threads.net/intent/post?text=" + E(text);
                case "telegram": return "https://t.me/share/url?url=" + E(linkUrl ?? "") + "&text=" + E(text);
                case "facebook": return meta.PageId != null ? $"https://www.facebook.com/{meta.PageId}" : "https://www.facebook.com/";
                case "instagram": return "https://www.instagram.com/";
                case "gbp": return "https://business.google.com/";
                case "reddit":
                {
                    var sub = (place ?? "").Trim().TrimStart('/');
                    if (sub.StartsWith("r/", StringComparison.OrdinalIgnoreCase)) sub = sub[2..];
                    sub = Regex.Replace(sub, @"[^A-Za-z0-9_]", "");
                    var root = sub.Length > 0 ? $"https://www.reddit.com/r/{sub}/submit" : "https://www.reddit.com/submit";
                    return $"{root}?type=TEXT&title={E(title)}&text={E(text)}";
                }
                case "quora":
                    return place != null && place.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && new Uri(place).Host.EndsWith("quora.com", StringComparison.OrdinalIgnoreCase) ? place : "https://www.quora.com/";
                case "substack":
                {
                    var p = (place ?? "").Trim().TrimEnd('/');
                    if (p.Length > 0 && !p.StartsWith("http", StringComparison.OrdinalIgnoreCase)) p = "https://" + p;
                    return Uri.TryCreate(p, UriKind.Absolute, out var u) && u.Scheme == "https" ? $"{u.Scheme}://{u.Host}/publish/post" : "https://substack.com/";
                }
                case "sharechat": return "https://sharechat.com/";
                case "snapchat": return "https://www.snapchat.com/";
                case "practo": return "https://www.practo.com/";
                case "justdial": return "https://www.justdial.com/";
                case "wachannel": return "https://web.whatsapp.com/";
                default: return "https://www.google.com/";
            }
        }
    }

    /// <summary>
    /// Social → Publish: writes the final text for each platform (with its tracked link), posts the direct ones, sets up
    /// the assisted ones for a person, and records every result in All posts and Lead sources.
    /// </summary>
    public class SocialHubService
    {
        private readonly IMarketingDbContext _db;
        private readonly IAppSettings _settings;
        private readonly IConfiguration _config;
        private readonly IFileStore _files;
        private readonly SocialAdapters _adapters;
        private readonly ILogger<SocialHubService> _log;

        public SocialHubService(IMarketingDbContext db, IAppSettings settings, IConfiguration config, IFileStore files, SocialAdapters adapters, ILogger<SocialHubService> log)
        {
            _db = db; _settings = settings; _config = config; _files = files; _adapters = adapters; _log = log;
        }

        public sealed record Composed(string Text, string? LinkUrl, string? Code, int Length, int Max, List<string> Problems, List<string> Warnings);

        /// <summary>The website or WhatsApp address a code's link opens, or null when there is nowhere to send people.</summary>
        public (string? Url, string Kind) LinkFor(SocialHubPost post, SocialPlatform p, string code)
        {
            if (post.LinkTo == "none") return (null, "none");
            var site = SiteConfig.Load(_settings).SiteUrl?.TrimEnd('/');
            if (post.LinkTo == "website" && site != null)
            {
                var path = string.IsNullOrWhiteSpace(post.PagePath) ? "/" : post.PagePath;
                return ($"{site}{path}?utm_source={Uri.EscapeDataString(p.Channel)}&utm_medium=social&utm_campaign={Uri.EscapeDataString(code)}", "website");
            }
            var wa = LeadInbox.Wa(_settings, _config);
            var link = LeadInbox.WaLink(wa, LeadInbox.QrMessage(wa, code, null));
            return link != null ? (link, "whatsapp") : (null, "none");
        }

        /// <summary>The text that goes out on one platform, and what would stop it or should be checked first.</summary>
        public Composed Compose(SocialHubPost post, SocialHubTarget t, string? code, bool hasPicture)
        {
            var p = SocialPlatforms.Find(t.Platform)!;
            var problems = new List<string>();
            var warnings = new List<string>();
            var text = (t.Text ?? post.Body).Trim();
            string? linkUrl = null;
            if (code != null)
            {
                var (url, kind) = LinkFor(post, p, code);
                linkUrl = url;
                if (p.Key == "instagram")
                {
                    if (post.LinkTo != "none") text += "\n\n" + Attribution.CaptionLine(code, null);
                }
                else if (p.LinkInText && url != null) text += "\n\n" + url;
                if (post.LinkTo == "website" && kind != "website" && url != null) warnings.Add("No website is set in Website → Setup, so the link opens WhatsApp.");
            }
            var len = SocialPlatforms.Length(p.Key, text);
            var max = p.Key == "telegram" && hasPicture && t.Mode == "direct" ? 4096 : p.MaxChars;
            if (text.Length == 0) problems.Add("Write the post first.");
            if (len > max) problems.Add($"{p.Label} takes {max:N0} characters; this is {len:N0}.");
            if (p.NeedsPicture && !hasPicture) problems.Add($"{p.Label} needs a picture.");
            if (p.Key == "instagram" && hasPicture && post.MediaType != "image/jpeg") problems.Add("Instagram only takes JPG pictures.");
            if (p.Key == "gbp" && SocialPlatforms.PhoneRx.IsMatch(text)) problems.Add("Google refuses posts with a phone number in the text. Take it out for Google; the profile's Call button has it.");
            if (p.HasTitle && t.Mode == "assisted" && string.IsNullOrWhiteSpace(t.Title)) problems.Add($"{p.Label} needs a title.");
            if (p.Key == "reddit" && string.IsNullOrWhiteSpace(t.Place)) warnings.Add("Pick a subreddit that allows posts like this, or it may be removed.");
            if (t.Mode == "direct")
            {
                var (connected, _, _) = SocialKeys.Status(_settings, p.Key);
                if (!p.CanDirect) problems.Add($"{p.Label} can only be posted by hand.");
                else if (!connected) problems.Add($"{p.Label} isn't connected. Connect it in Setup or post it by hand.");
            }
            return new Composed(text, linkUrl, code, len, max, problems, warnings);
        }

        /// <summary>A code as it would be given now, for the preview (the real one is given when the post goes out).</summary>
        public async Task<Func<SocialPlatform, string>> PreviewCodesAsync(SocialHubPost post, CancellationToken ct)
        {
            var taken = (await _db.TrackedLinks.AsNoTracking().Select(l => l.Code).ToListAsync(ct)).ToHashSet();
            return p => SocialPlatforms.Code(p, post.Topic, post.Body, taken.Contains);
        }

        private async Task<SocialPicture?> PictureAsync(SocialHubPost post, CancellationToken ct)
        {
            if (post.MediaKey == null) return null;
            var f = await _files.OpenAsync(post.MediaKey, ct);
            if (f == null) return null;
            await using var s = f.Value.Content;
            using var ms = new MemoryStream();
            await s.CopyToAsync(ms, ct);
            return new SocialPicture(ms.ToArray(), post.MediaType ?? f.Value.ContentType, post.MediaName ?? "picture.jpg", post.MediaUrl);
        }

        /// <summary>Gives a target its tracked link (once), so every lead from it is credited to this post on this platform.</summary>
        private async Task<TrackedLink?> EnsureLinkAsync(SocialHubPost post, SocialHubTarget t, string by, CancellationToken ct)
        {
            if (t.LinkId != null) return await _db.TrackedLinks.FirstOrDefaultAsync(l => l.Id == t.LinkId, ct);
            var p = SocialPlatforms.Find(t.Platform)!;
            var taken = (await _db.TrackedLinks.AsNoTracking().Select(l => l.Code).ToListAsync(ct)).ToHashSet();
            foreach (var l in _db.TrackedLinks.Local) taken.Add(l.Code);
            var code = SocialPlatforms.Code(p, post.Topic, post.Body, taken.Contains);
            var first = Regex.Replace(post.Body, @"\s+", " ").Trim();
            var link = new TrackedLink
            {
                Code = code, Name = $"{p.Label}: {(first.Length > 60 ? first[..60] + "…" : first)}", Channel = p.Channel, Kind = "post",
                TopicId = post.TopicId, CreatedBy = by, OwnerId = post.CreatedBy, PagePath = post.LinkTo == "website" ? post.PagePath ?? "/" : null,
                Note = "Made by Social → Publish.",
            };
            _db.TrackedLinks.Add(link);
            t.LinkId = link.Id;
            return link;
        }

        /// <summary>Sends a post now: direct platforms are posted, assisted ones wait for a person. Returns the targets' results.</summary>
        public async Task SendAsync(Guid postId, string by, CancellationToken ct)
        {
            var post = await _db.SocialHubPosts.FirstOrDefaultAsync(p => p.Id == postId, ct);
            if (post == null) return;
            var targets = await _db.SocialHubTargets.Where(t => t.PostId == postId && (t.Status == "queued" || t.Status == "draft")).ToListAsync(ct);
            foreach (var t in targets)
            {
                if (post.LinkTo != "none") await EnsureLinkAsync(post, t, by, ct);
                t.Status = t.Mode == "direct" ? "queued" : "todo";
                t.UpdatedAt = DateTime.UtcNow;
            }
            post.Status = "sent";
            post.ScheduledAt ??= DateTime.UtcNow;
            post.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            await PostQueuedAsync(post, by, ct);
        }

        /// <summary>Posts every direct target of a post that is waiting. Each target is taken once, so two workers never post it twice.</summary>
        public async Task PostQueuedAsync(SocialHubPost post, string by, CancellationToken ct)
        {
            var ids = await _db.SocialHubTargets.AsNoTracking().Where(t => t.PostId == post.Id && t.Status == "queued").Select(t => t.Id).ToListAsync(ct);
            if (ids.Count == 0) return;
            SocialPicture? picture = null;
            var loaded = false;
            foreach (var id in ids)
            {
                var claimed = await _db.SocialHubTargets.Where(t => t.Id == id && t.Status == "queued")
                    .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, "posting").SetProperty(t => t.UpdatedAt, DateTime.UtcNow), ct);
                if (claimed == 0) continue;
                var t = await _db.SocialHubTargets.FirstAsync(x => x.Id == id, ct);
                if (!loaded) { picture = await PictureAsync(post, ct); loaded = true; }
                await PostOneAsync(post, t, picture, by, ct);
            }
        }

        private async Task PostOneAsync(SocialHubPost post, SocialHubTarget t, SocialPicture? picture, string by, CancellationToken ct)
        {
            var link = post.LinkTo == "none" ? null : await EnsureLinkAsync(post, t, by, ct);
            var c = Compose(post, t, link?.Code, picture != null);
            t.Attempts++;
            SocialResult r;
            if (c.Problems.Count > 0) r = SocialResult.Fail(c.Problems[0]);
            else
            {
                try { r = await _adapters.PublishAsync(t.Platform, c.Text, c.LinkUrl, picture, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log.LogWarning(ex, "Posting to {Platform} failed", t.Platform);
                    r = SocialResult.Fail("Something went wrong while posting. Press Try again.");
                }
            }
            t.UpdatedAt = DateTime.UtcNow;
            if (!r.Ok)
            {
                t.Status = "failed"; t.Error = r.Error;
                await _db.SaveChangesAsync(ct);
                return;
            }
            await RecordAsync(post, t, link, c.Text, r.Id, r.Url, by, ct);
        }

        /// <summary>Marks a target posted and adds it to All posts; the tracked link gets the post's ID and date.</summary>
        private async Task RecordAsync(SocialHubPost post, SocialHubTarget t, TrackedLink? link, string text, string? externalId, string? url, string by, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            t.Status = "posted"; t.Error = null; t.ExternalId = externalId; t.Url = url; t.PostedAt = now; t.PostedBy = by; t.UpdatedAt = now;
            if (link != null)
            {
                link.PublishedOn = DateOnly.FromDateTime(IstClock.NowIst);
                if (externalId != null && t.Platform is "facebook" or "instagram") link.MediaId = externalId;
                link.UpdatedAt = now;
            }
            // Facebook and Instagram posts are the same rows the daily fetch updates, so they get its reach and views.
            var channel = t.Platform;
            SocialPost? row = externalId == null ? null : await _db.SocialPosts.FirstOrDefaultAsync(x => x.Channel == channel && x.ExternalId == externalId, ct);
            if (row == null)
            {
                row = new SocialPost
                {
                    Channel = channel, ExternalId = externalId, Source = t.Platform is "facebook" or "instagram" ? "synced" : "hub",
                    PostedAt = now, CreatedBy = by, MetricsAt = null,
                };
                _db.SocialPosts.Add(row);
            }
            row.Text = text.Length > 4000 ? text[..4000] : text;
            row.Permalink = url;
            row.Topic ??= post.Topic;
            row.MediaType ??= post.MediaKey != null ? "photo" : "text";
            row.UpdatedAt = now;
            t.SocialPostId = row.Id;
            await _db.SaveChangesAsync(ct);
        }

        /// <summary>A person posted an assisted target by hand and pasted its address.</summary>
        public async Task<string?> MarkDoneAsync(SocialHubTarget t, string url, string by, CancellationToken ct)
        {
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http")) return "Paste the post's full link, starting with https://";
            var post = await _db.SocialHubPosts.FirstAsync(p => p.Id == t.PostId, ct);
            var link = t.LinkId == null ? null : await _db.TrackedLinks.FirstOrDefaultAsync(l => l.Id == t.LinkId, ct);
            var c = Compose(post, t, link?.Code, post.MediaKey != null);
            await RecordAsync(post, t, link, c.Text, null, u.ToString(), by, ct);
            return null;
        }

        /// <summary>Posts whose time has come, and direct targets left waiting (a restart in the middle, say).</summary>
        public async Task RunDueAsync(CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var due = await _db.SocialHubPosts.Where(p => p.Status == "scheduled" && p.ScheduledAt <= now).Select(p => p.Id).ToListAsync(ct);
            foreach (var id in due)
            {
                var taken = await _db.SocialHubPosts.Where(p => p.Id == id && p.Status == "scheduled")
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, "sending"), ct);
                if (taken == 0) continue;
                var post = await _db.SocialHubPosts.FirstAsync(p => p.Id == id, ct);
                await SendAsync(id, post.CreatedBy, ct);
            }
            // Targets stuck in "posting" for over 10 minutes were cut off (a restart); they are shown as failed to try again.
            var stuck = now.AddMinutes(-10);
            await _db.SocialHubTargets.Where(t => t.Status == "posting" && t.UpdatedAt < stuck)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, "failed").SetProperty(t => t.Error, "Posting was cut off. Check the platform before you press Try again, in case it went out."), ct);
            var waiting = await _db.SocialHubTargets.AsNoTracking().Where(t => t.Status == "queued").Select(t => t.PostId).Distinct().ToListAsync(ct);
            foreach (var pid in waiting)
            {
                var post = await _db.SocialHubPosts.FirstOrDefaultAsync(p => p.Id == pid && p.Status == "sent", ct);
                if (post != null) await PostQueuedAsync(post, post.CreatedBy, ct);
            }
        }
    }

    /// <summary>Sends scheduled posts when their time comes and keeps the Threads sign-in fresh. Runs every minute.</summary>
    public class SocialHubWorker : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<SocialHubWorker> _log;
        private readonly OrgDirectory _orgs;
        public SocialHubWorker(IServiceScopeFactory scopes, ILogger<SocialHubWorker> log, OrgDirectory orgs) { _scopes = scopes; _log = log; _orgs = orgs; }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(40), stoppingToken); } catch (OperationCanceledException) { return; }
            var lastRefresh = DateTime.MinValue;
            while (!stoppingToken.IsCancellationRequested)
            {
                var refresh = DateTime.UtcNow - lastRefresh > TimeSpan.FromHours(12);
                try
                {
                    await _orgs.ForEachAsync(async _ =>
                    {
                        using var scope = _scopes.CreateScope();
                        var sp = scope.ServiceProvider;
                        await sp.GetRequiredService<SocialHubService>().RunDueAsync(stoppingToken);
                        if (refresh && SocialKeys.Get(sp.GetRequiredService<IAppSettings>(), "threads", "accessToken") != null)
                            await sp.GetRequiredService<SocialAdapters>().ThreadsTokenAsync(stoppingToken);
                    });
                    if (refresh) lastRefresh = DateTime.UtcNow;
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogWarning(ex, "Social publishing run failed"); }
                try { await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
    }
}
