using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// One thing Claude can do in NexMarket. Each tool is a call to an endpoint the CRM itself uses, made with the
    /// person's own token, so Claude gets exactly their permissions, the same checks and the same activity log.
    /// </summary>
    public sealed record McpTool(
        string Name, string Title, string Description, string Method, string Path, JsonObject Schema,
        bool ReadOnly, bool Destructive = false, bool OpenWorld = false, Func<JsonObject, JsonNode?>? Body = null);

    public static class McpCatalog
    {
        public const string Instructions =
            "NexMarket is the hospital's marketing CRM: leads (people who may become patients), the WhatsApp inbox, " +
            "Facebook and Instagram messages, Google reviews and Search data, the website's pages, keywords, Meta ads and the team's work board. " +
            "You act as the signed-in person, with their permissions; every change is in NexMarket's activity log under their name. " +
            "Rules: show the person the exact text before sending any message to a patient or replying to a review, and send only after they agree. " +
            "Never give medical advice or mention a patient's condition or treatment in public replies. Write to patients in the language they wrote in (often Hindi). " +
            "Website edits are saved as drafts and go for approval (website_page_submit); never present a draft as live. " +
            "Ad changes spend real money: state the campaign and the amount, and ask first. Dates are yyyy-MM-dd in India time.";

        private static JsonObject TemplateSchema(bool create)
        {
            var props = new List<(string, JsonObject)>
            {
                ("name", P("string", "Template name, e.g. nx_lead_followup.")),
                ("language", P("string", "Language code, e.g. hi or en.")),
                ("category", P("string", "MARKETING or UTILITY.", "MARKETING", "UTILITY")),
                ("header", P("string", "Text at the top (up to 60 characters), or empty.")),
                ("body", P("string", "The message, with {{1}}, {{2}}… for the values filled in when sending.")),
                ("footer", P("string", "Small text at the bottom, or empty.")),
                ("examples", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "A sample value for each {{n}}, in order, for Meta's review." }),
            };
            if (!create) props.Insert(0, ("id", P("string", "The template's id from whatsapp_templates.")));
            return S(create ? new[] { "name", "language", "category", "body" } : new[] { "id", "name", "language", "category", "body" }, props.ToArray());
        }

        private static JsonObject P(string type, string description, params string[] options)
        {
            var o = new JsonObject { ["type"] = type, ["description"] = description };
            if (options.Length > 0) o["enum"] = new JsonArray(options.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray());
            return o;
        }

        private static JsonObject S(string[] required, params (string Name, JsonObject Prop)[] props)
        {
            var p = new JsonObject();
            foreach (var (n, prop) in props) p[n] = prop;
            return new JsonObject
            {
                ["type"] = "object",
                ["properties"] = p,
                ["required"] = new JsonArray(required.Select(r => (JsonNode)JsonValue.Create(r)!).ToArray()),
                ["additionalProperties"] = false,
            };
        }

        private static readonly string[] None = Array.Empty<string>();
        private static (string, JsonObject) Id(string what) => ("id", P("string", $"The {what}'s id (a GUID from a list call)."));
        private static (string, JsonObject) From => ("from", P("string", "First day, yyyy-MM-dd. Optional."));
        private static (string, JsonObject) To => ("to", P("string", "Last day, yyyy-MM-dd. Optional."));
        private static (string, JsonObject) Page => ("page", P("integer", "Page number, from 1."));

        public static readonly IReadOnlyList<McpTool> Tools = new List<McpTool>
        {
            // ── Overview ──
            new("dashboard_summary", "Dashboard summary", "Today's numbers: new leads, replies waiting, arrivals and admissions, spend, and what needs attention.",
                "GET", "/api/v1/dashboard/summary", S(None), true),
            new("dashboard_insight", "Dashboard insight", "The written analysis on a dashboard tab (what changed and why).",
                "GET", "/api/v1/dashboard/insight", S(None, ("tab", P("string", "Which tab. Default overview.")), ("refresh", P("boolean", "Write a fresh one instead of the saved one."))), true),

            // ── Leads ──
            new("leads_list", "List leads", "Leads inbox: people who may become patients, newest first, with status, source and owner.",
                "GET", "/api/v1/leads", S(None,
                    ("status", P("string", "Only this status.", "new", "contacted", "appointment", "arrived", "admitted", "lost")),
                    ("source", P("string", "Only this source, e.g. whatsapp, web, google_listing, google_ads, meta_ads, camp, partner.")),
                    ("q", P("string", "Search name, phone or message.")),
                    ("mine", P("boolean", "Only leads owned by me.")),
                    ("unassigned", P("boolean", "Only leads with no owner.")),
                    Page, ("pageSize", P("integer", "Up to 100. Default 30."))), true),
            new("leads_summary", "Leads summary", "Counts by status and source this month, and reply times.",
                "GET", "/api/v1/leads/summary", S(None), true),
            new("lead_get", "Open a lead", "One lead with its history, notes and WhatsApp messages.",
                "GET", "/api/v1/leads/{id}", S(new[] { "id" }, Id("lead")), true),
            new("lead_update", "Update a lead", "Change a lead's status, owner, department or name. Status lost needs lostReason.",
                "PATCH", "/api/v1/leads/{id}", S(new[] { "id" }, Id("lead"),
                    ("status", P("string", "New status.", "new", "contacted", "appointment", "arrived", "admitted", "lost")),
                    ("lostReason", P("string", "Why, when status is lost.")),
                    ("ownerId", P("string", "Owner's user id; empty string for nobody.")),
                    ("department", P("string", "Department.")),
                    ("name", P("string", "Corrected name."))), false),
            new("lead_add_note", "Add a note to a lead", "Adds a note or a call record to a lead's history.",
                "POST", "/api/v1/leads/{id}/notes", S(new[] { "id", "text" }, Id("lead"),
                    ("text", P("string", "The note.")), ("kind", P("string", "note or call.", "note", "call"))), false),

            // ── WhatsApp ──
            new("whatsapp_conversations", "WhatsApp conversations", "Conversations on the hospital's WhatsApp number, newest first.",
                "GET", "/api/v1/whatsapp/conversations", S(None,
                    ("filter", P("string", "Default open.", "open", "unread", "mine", "unassigned", "leads", "partners", "done", "all")),
                    ("q", P("string", "Search name, number or message.")), Page, ("pageSize", P("integer", "Up to 100."))), true),
            new("whatsapp_conversation", "Open a WhatsApp conversation", "All messages with one number, and whether a free reply is still possible (24-hour window).",
                "GET", "/api/v1/whatsapp/conversations/{phone}", S(new[] { "phone" }, ("phone", P("string", "The number as listed, e.g. 919876543210."))), true),
            new("whatsapp_suggest_reply", "Suggest a WhatsApp reply", "NexMarket's own suggested reply for a conversation, as a starting point.",
                "POST", "/api/v1/whatsapp/conversations/{phone}/suggest", S(new[] { "phone" }, ("phone", P("string", "The number."))), true),
            new("whatsapp_send_text", "Send a WhatsApp reply", "Sends a text from the hospital's number. Only within 24 hours of the person's last message; otherwise use a template. Show the text to the user first.",
                "POST", "/api/v1/whatsapp/conversations/{phone}/text", S(new[] { "phone", "text" }, ("phone", P("string", "The number.")), ("text", P("string", "The message."))),
                false, OpenWorld: true),
            new("whatsapp_templates", "WhatsApp templates", "Approved message templates, their languages and placeholders.",
                "GET", "/api/v1/whatsapp/templates", S(None), true),
            new("whatsapp_send_template", "Send a WhatsApp template", "Sends an approved template (works outside the 24-hour window; charged by Meta). Show the filled message to the user first.",
                "POST", "/api/v1/whatsapp/conversations/{phone}/template", S(new[] { "phone", "template" },
                    ("phone", P("string", "The number.")), ("template", P("string", "Template name.")),
                    ("language", P("string", "Language code, e.g. hi or en.")),
                    ("values", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "Values for {{1}}, {{2}}…" }),
                    ("preview", P("string", "The message as the person will read it."))), false, OpenWorld: true),
            new("whatsapp_update_conversation", "Update a WhatsApp conversation", "Assign it, mark it done or reopen it, or rename the contact.",
                "PATCH", "/api/v1/whatsapp/conversations/{phone}", S(new[] { "phone" }, ("phone", P("string", "The number.")),
                    ("assignedTo", P("string", "User id; empty string for nobody.")), ("status", P("string", "open or done.", "open", "done")),
                    ("name", P("string", "Contact name."))), false),
            new("whatsapp_greetings_set", "Set WhatsApp greetings", "Admins only. Changes the instant auto-reply, the message a QR scan pre-fills, or the hospital name filled into templates. Leave out what stays the same. Show the user the new text first.",
                "PUT", "/api/v1/settings/whatsapp", S(None,
                    ("autoReply", P("string", "Instant reply to a new message (up to 1000 characters).")),
                    ("qrGreeting", P("string", "Message pre-filled when someone scans the WhatsApp QR code (up to 300 characters).")),
                    ("hospitalName", P("string", "Name filled into templates as {{2}} where they name the hospital."))),
                false, OpenWorld: true,
                Body: a =>
                {
                    var f = new JsonObject();
                    foreach (var k in new[] { "autoReply", "qrGreeting", "hospitalName" })
                        if (a[k] is JsonNode v) f[k] = v.DeepClone();
                    return new JsonObject { ["fields"] = f };
                }),
            new("website_page_picture", "Set an article's picture", "Sets the picture at the top of an article (JPG, PNG or WebP, up to 2 MB, ideally 1200×630). The article goes back to draft and needs sending for review again. Show the user the picture first.",
                "POST", "/api/v1/website/{id}/picture-data", S(new[] { "id", "data", "mimeType" },
                    ("id", P("string", "The article's id.")), ("data", P("string", "The picture as base64.")),
                    ("mimeType", P("string", "image/webp, image/png or image/jpeg.", "image/webp", "image/png", "image/jpeg"))), false),
            new("whatsapp_template_create", "Create a WhatsApp template", "Sends a new message template to Meta for approval (minutes to a day). Name: lowercase letters, numbers and underscores. Show the user the full template first.",
                "POST", "/api/v1/whatsapp/templates", TemplateSchema(true), false, OpenWorld: true),
            new("whatsapp_template_edit", "Edit a WhatsApp template", "Rewrites an existing template (id from whatsapp_templates); Meta reviews it again and allows only a few edits a day. Keep the same number of {{n}} placeholders: NexMarket fills them when sending. Show the user the full template first.",
                "POST", "/api/v1/whatsapp/templates/{id}", TemplateSchema(false), false, OpenWorld: true),

            // ── Facebook & Instagram ──
            new("social_conversations", "Facebook & Instagram messages", "Messages to the hospital's Facebook Page and Instagram account.",
                "GET", "/api/v1/social/conversations", S(None,
                    ("channel", P("string", "messenger or instagram. Default both.", "messenger", "instagram")),
                    ("filter", P("string", "Default open.", "open", "unread", "mine", "leads", "done", "all")),
                    ("q", P("string", "Search.")), Page), true),
            new("social_conversation", "Open a Facebook/Instagram conversation", "All messages in one conversation.",
                "GET", "/api/v1/social/conversations/{id}", S(new[] { "id" }, Id("conversation")), true),
            new("social_reply", "Reply on Facebook/Instagram", "Sends a reply in the conversation (within Meta's 24-hour window). Show the text to the user first.",
                "POST", "/api/v1/social/conversations/{id}/reply", S(new[] { "id", "text" }, Id("conversation"), ("text", P("string", "The reply."))),
                false, OpenWorld: true),
            new("social_update_conversation", "Update a Facebook/Instagram conversation", "Assign it or mark it done.",
                "PATCH", "/api/v1/social/conversations/{id}", S(new[] { "id" }, Id("conversation"),
                    ("status", P("string", "open or done.", "open", "done")), ("assignedTo", P("string", "User id; empty for nobody."))), false),

            // ── Google ──
            new("google_overview", "Google overview", "Calls, directions and website clicks from the Google listing, Search clicks, website visits, YouTube and Google Ads, with the leads Google brought.",
                "GET", "/api/v1/google/overview", S(None, From, To), true),
            new("google_search_terms", "Google Search terms", "What people searched before clicking to the website (Search Console): clicks, impressions, position, per query and page.",
                "GET", "/api/v1/google/search", S(None, From, To, ("q", P("string", "Only queries containing this."))), true),
            new("google_website", "Website traffic", "Google Analytics: visits, pages and key events.",
                "GET", "/api/v1/google/website", S(None, From, To), true),
            new("google_reviews", "Google reviews", "Reviews on the Google listing with any replies.",
                "GET", "/api/v1/google/reviews", S(None, ("show", P("string", "unanswered, low (3 stars or less) or all.", "unanswered", "low", "all"))), true),
            new("google_review_reply", "Reply to a Google review", "Posts a public reply on Google. Never mention treatment or health details. Show the reply to the user first.",
                "POST", "/api/v1/google/reviews/{id}/reply", S(new[] { "id", "text" }, Id("review"), ("text", P("string", "The reply, up to 4,000 characters."))),
                false, OpenWorld: true),

            // ── Website & SEO ──
            new("website_pages", "Website pages", "Everything on the website: articles, services, doctors, FAQs, areas served, camps, notices, with status (draft, waiting, live).",
                "GET", "/api/v1/website", S(None), true),
            new("website_page", "Open a website page", "One page's full content (data) and its version, to edit with website_page_save.",
                "GET", "/api/v1/website/{id}", S(new[] { "id" }, Id("page")), true),
            new("website_page_insights", "Page search performance", "How one page does on Google: queries, clicks, position.",
                "GET", "/api/v1/website/{id}/insights", S(new[] { "id" }, Id("page")), true),
            new("website_insights", "Website search performance", "Every page's Google clicks and position, and pages that need work.",
                "GET", "/api/v1/website/insights", S(None), true),
            new("website_gaps", "Website gaps", "Topics people search for that the website doesn't cover yet.",
                "GET", "/api/v1/website/gaps", S(None), true),
            new("website_page_check", "Check a page draft", "Checks content before saving: missing fields, claims, length, SEO title and description.",
                "POST", "/api/v1/website/{id}/check", S(new[] { "id", "data" }, Id("page"),
                    ("data", new JsonObject { ["type"] = "object", ["description"] = "The page's data, as from website_page, with your changes." })), true),
            new("website_page_save", "Save a page draft", "Saves changes as a draft (nothing goes live). Send the whole data object from website_page with your changes, and its version.",
                "PUT", "/api/v1/website/{id}", S(new[] { "id", "data", "version" }, Id("page"),
                    ("type", P("string", "The page type, as in website_page.")),
                    ("data", new JsonObject { ["type"] = "object", ["description"] = "The whole data object." }),
                    ("version", P("integer", "The version website_page returned, so nobody's edits are overwritten."))),
                false, Body: a => { a["aiDrafted"] = true; return a; }),
            new("website_page_create", "Add a website page", "Adds a new draft: an article, service page, FAQ, area served, notice and so on. Read a page of the same type first to copy its data shape.",
                "POST", "/api/v1/website", S(new[] { "type", "data" },
                    ("type", P("string", "Page type.", "article", "faq", "doctor", "camp", "notice", "testimonial", "service", "location", "redirect")),
                    ("data", new JsonObject { ["type"] = "object", ["description"] = "The page's fields." })),
                false, Body: a => { a["aiDrafted"] = true; return a; }),
            new("website_page_submit", "Send a page for approval", "Sends a saved draft to the reviewer. It goes live only after approval and publishing.",
                "POST", "/api/v1/website/{id}/submit", S(new[] { "id" }, Id("page")), false),

            // ── Keywords ──
            new("keyword_opportunities", "Keyword opportunities", "Searches worth targeting, by department, area and language, with volume and how the website ranks.",
                "GET", "/api/v1/keywords/opportunities", S(None,
                    ("department", P("string", "Department.")), ("district", P("string", "District.")), ("lang", P("string", "hi or en.")),
                    ("intent", P("string", "Search intent.")), ("all", P("boolean", "Include ones already covered."))), true),
            new("keyword_plan", "Keyword plan", "The content and SEO action plan with owners and due dates.",
                "GET", "/api/v1/keywords/plan", S(None), true),

            // ── Meta ads ──
            new("meta_ads_campaigns", "Meta ad campaigns", "Facebook/Instagram campaigns: spend, leads, patients who came, cost per patient, daily budget, running/paused/ended.",
                "GET", "/api/v1/social/meta-ads/campaigns", S(None, From, To), true),
            new("meta_ads_campaign", "Open a Meta campaign", "One campaign day by day, its ads and its change history.",
                "GET", "/api/v1/social/meta-ads/campaigns/{id}", S(new[] { "id" }, ("id", P("string", "Meta campaign id.")), ("days", P("integer", "How many days, default 14."))), true),
            new("meta_ads_switch", "Switch a Meta campaign on or off", "Pauses or starts a campaign on Meta straight away. Switching on spends money: ask the user first.",
                "POST", "/api/v1/social/meta-ads/campaigns/{id}/status", S(new[] { "id", "on" }, ("id", P("string", "Meta campaign id.")), ("on", P("boolean", "true to run, false to pause."))),
                false, Destructive: true, OpenWorld: true),
            new("meta_ads_budget", "Change a Meta daily budget", "Sets the daily budget in rupees. A raise of more than half needs confirm=true after the user agrees.",
                "PUT", "/api/v1/social/meta-ads/campaigns/{id}/budget", S(new[] { "id", "daily" }, ("id", P("string", "Meta campaign id.")),
                    ("daily", P("number", "New daily budget in rupees.")), ("confirm", P("boolean", "The user agreed to a big raise."))),
                false, Destructive: true, OpenWorld: true),

            // ── Health camps: disease data ──
            new("camp_disease_options", "Disease data options", "What the disease register accepts: the condition list, age bands, districts with their blocks and panchayats, recent camps (id, title, date, block) and the most rows one save takes.",
                "GET", "/api/v1/camps/disease/options", S(None), true),
            new("camp_disease_rows", "Disease data records", "The disease register as a table, newest first: date, disease, age group, gender, place, count, readings and the camp. No names are kept.",
                "GET", "/api/v1/camps/disease/rows", S(None, From, To,
                    ("block", P("string", "Only this block.")), ("campId", P("string", "Only rows linked to this camp.")),
                    ("disease", P("string", "Only this disease.")), Page, ("pageSize", P("integer", "10 to 200. Default 50.")))), true),
            new("camp_disease_add", "Add disease data", "Adds rows to the disease register, as the Add data grid does: one row per person (count 1, with readings) or per group. Never put names or phone numbers in any field. Run with dryRun true first: every row is checked and nothing is saved if any row needs fixing. Show the user what will be added before saving for real.",
                "POST", "/api/v1/camps/disease/rows", S(new[] { "rows" },
                    ("rows", new JsonObject
                    {
                        ["type"] = "array",
                        ["description"] = "The rows. Every value is text.",
                        ["items"] = S(new[] { "disease" },
                            ("date", P("string", "yyyy-MM-dd. Default today.")),
                            ("disease", P("string", "Disease or complaint as written, up to 80 characters.")),
                            ("age", P("string", "Age in years, or a band: 0-5, 6-14, 15-29, 30-44, 45-59, 60+. Empty if not noted.")),
                            ("sex", P("string", "M, F or O. Empty if not noted.")),
                            ("district", P("string", "District.")), ("block", P("string", "Block (needed).")),
                            ("panchayat", P("string", "Panchayat; kept as text if not in the list.")),
                            ("count", P("string", "How many people. Default 1; must be 1 when readings are given.")),
                            ("bp", P("string", "e.g. 140/90.")), ("sugar", P("string", "mg/dL.")), ("weight", P("string", "kg.")),
                            ("height", P("string", "cm.")), ("spo2", P("string", "%.")), ("pulse", P("string", "Per minute.")), ("temp", P("string", "°F."))),
                    }),
                    ("campId", P("string", "The camp these rows came from (id from camp_disease_options).")),
                    ("dryRun", P("boolean", "true to check without saving.")),
                    ("source", P("string", "upload for a typed-up sheet, grid for a few rows.", "upload", "grid"))),
                false, Body: a => { a["source"] ??= "upload"; return a; }),
            new("camp_disease_batch_remove", "Undo a disease data save", "Takes every row of one save (its batchId from camp_disease_add) out of the counts. Rows are kept, marked removed. Ask the user first.",
                "POST", "/api/v1/camps/disease/batches/{batchId}/remove", S(new[] { "batchId" }, ("batchId", P("string", "The batchId camp_disease_add returned."))),
                false, Destructive: true),

            // ── Team ──
            new("work_board", "Work board", "The team's work board: cards by status, owner and due date.",
                "GET", "/api/v1/work", S(None), true),
            new("work_card_create", "Add a work card", "Adds a task to the team's work board.",
                "POST", "/api/v1/work/cards", S(new[] { "title" },
                    ("title", P("string", "What needs doing.")), ("description", P("string", "Details.")),
                    ("status", P("string", "Column.", "idea", "todo", "doing", "review", "done")),
                    ("priority", P("string", "low, normal or high.")), ("dueDate", P("string", "yyyy-MM-dd.")),
                    ("assignees", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "User ids." })), false),
            new("work_card_comment", "Comment on a work card", "Adds a comment to a card.",
                "POST", "/api/v1/work/cards/{id}/comments", S(new[] { "id", "text" }, Id("card"), ("text", P("string", "The comment."))), false),
        };

        public static McpTool? Find(string? name) => Tools.FirstOrDefault(t => t.Name == name);

        public static JsonObject Describe(McpTool t) => new()
        {
            ["name"] = t.Name,
            ["title"] = t.Title,
            ["description"] = t.Description,
            ["inputSchema"] = t.Schema.DeepClone(),
            ["annotations"] = new JsonObject
            {
                ["title"] = t.Title,
                ["readOnlyHint"] = t.ReadOnly,
                ["destructiveHint"] = t.Destructive,
                ["idempotentHint"] = t.ReadOnly,
                ["openWorldHint"] = t.OpenWorld,
            },
        };

        /// <summary>The HTTP call for a tool: the path with its {names} filled in, query for reads, JSON body for the rest.</summary>
        public static (string Method, string PathAndQuery, string? Body, string? Error) Build(McpTool t, JsonObject? args)
        {
            var a = (JsonObject?)args?.DeepClone() ?? new JsonObject();
            var path = t.Path;
            foreach (var name in System.Text.RegularExpressions.Regex.Matches(t.Path, @"\{(\w+)\}").Select(m => m.Groups[1].Value))
            {
                var v = a[name]?.ToString();
                if (string.IsNullOrWhiteSpace(v)) return (t.Method, "", null, $"{name} is required.");
                path = path.Replace("{" + name + "}", Uri.EscapeDataString(v.Trim()));
                a.Remove(name);
            }
            if (t.Method == "GET" || (t.Method == "POST" && t.Name == "whatsapp_suggest_reply"))
            {
                var q = a.Where(kv => kv.Value != null).Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(Scalar(kv.Value!))}").ToList();
                return (t.Method, path + (q.Count > 0 ? "?" + string.Join("&", q) : ""), t.Method == "GET" ? null : "{}", null);
            }
            var body = t.Body?.Invoke(a) ?? a;
            return (t.Method, path, body.ToJsonString(), null);
        }

        private static string Scalar(JsonNode n) => n is JsonValue v && v.TryGetValue<bool>(out var b) ? (b ? "true" : "false") : n is JsonValue s && s.TryGetValue<string>(out var str) ? str : n.ToJsonString();
    }

    /// <summary>Calls NexMarket's own API on this server, as the person whose token Claude sent.</summary>
    public sealed class McpLoopback
    {
        public const int MaxText = 60_000;
        private readonly IHttpClientFactory _http;
        private readonly IServer _server;
        private readonly IConfiguration _config;
        private string? _base;

        public McpLoopback(IHttpClientFactory http, IServer server, IConfiguration config) { _http = http; _server = server; _config = config; }

        /// <summary>The address Kestrel listens on, as seen from this machine (Mcp:LoopbackUrl overrides it).</summary>
        public string Base()
        {
            if (_base != null) return _base;
            var set = _config["Mcp:LoopbackUrl"];
            if (!string.IsNullOrWhiteSpace(set)) return _base = set.TrimEnd('/');
            var addresses = _server.Features.Get<IServerAddressesFeature>()?.Addresses ?? Array.Empty<string>();
            var pick = addresses.FirstOrDefault(a => a.StartsWith("http://")) ?? addresses.FirstOrDefault() ?? "http://127.0.0.1:8080";
            pick = pick.Replace("://+", "://127.0.0.1").Replace("://*", "://127.0.0.1").Replace("://0.0.0.0", "://127.0.0.1").Replace("://[::]", "://127.0.0.1");
            return _base = pick.TrimEnd('/');
        }

        public async Task<(bool Ok, string Text)> CallAsync(McpTool tool, JsonObject? args, string bearer, CancellationToken ct)
        {
            var (method, pathAndQuery, body, error) = McpCatalog.Build(tool, args);
            if (error != null) return (false, error);
            using var req = new HttpRequestMessage(new HttpMethod(method), Base() + pathAndQuery);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
            HttpResponseMessage res;
            try
            {
                var client = _http.CreateClient("mcp-loopback");
                res = await client.SendAsync(req, ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                return (false, "NexMarket didn't answer: " + ex.Message);
            }
            using (res)
            {
                var text = await res.Content.ReadAsStringAsync(ct);
                if (!res.IsSuccessStatusCode) return (false, ErrorText((int)res.StatusCode, text));
                return (true, Shorten(Pretty(text)));
            }
        }

        private static string Pretty(string text)
        {
            try { return JsonNode.Parse(text)?.ToJsonString(new JsonSerializerOptions { WriteIndented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) ?? text; }
            catch (JsonException) { return text; }
        }

        public static string Shorten(string text) =>
            text.Length <= MaxText ? text : text[..MaxText] + $"\n…(cut: {text.Length - MaxText:N0} more characters. Narrow the request: a filter, a search, fewer days or the next page.)";

        public static string ErrorText(int status, string body)
        {
            string? msg = null;
            try { msg = JsonNode.Parse(body)?["message"]?.ToString(); } catch (JsonException) { }
            var why = status switch
            {
                401 => "The NexMarket sign-in has ended. Reconnect NexMarket in Claude's connector settings.",
                403 => "This person's NexMarket role isn't allowed to do this.",
                404 => "Not found in NexMarket.",
                409 => "NexMarket wants a confirmation first.",
                // 422 carries the per-row problems: hand them back so they can be fixed.
                422 => "Nothing was saved. " + (body.Length < MaxText ? body : body[..MaxText]),
                _ => $"NexMarket said {status}.",
            };
            return msg != null ? $"{msg} ({why})" : why + (body.Length is > 0 and < 500 ? " " + body : "");
        }
    }
}
