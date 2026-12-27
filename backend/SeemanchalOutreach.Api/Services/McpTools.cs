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
        bool ReadOnly, bool Destructive = false, bool OpenWorld = false, Func<JsonObject, JsonNode?>? Body = null,
        Func<JsonObject, (string Method, string Path)?>? PathFrom = null);

    /// <summary>Markdown (the little the team plans use) to the board editor's document (Tiptap / ProseMirror JSON).</summary>
    public static class Markdown
    {
        private static JsonArray Inline(string text)
        {
            var arr = new JsonArray();
            var parts = System.Text.RegularExpressions.Regex.Split(text, @"(\*\*[^*]+\*\*)");
            foreach (var part in parts)
            {
                if (part.Length == 0) continue;
                if (part.StartsWith("**") && part.EndsWith("**") && part.Length > 4)
                    arr.Add(new JsonObject { ["type"] = "text", ["text"] = part[2..^2], ["marks"] = new JsonArray(new JsonObject { ["type"] = "bold" }) });
                else arr.Add(new JsonObject { ["type"] = "text", ["text"] = part });
            }
            return arr;
        }

        private static JsonObject Para(string text)
        {
            var p = new JsonObject { ["type"] = "paragraph" };
            if (text.Trim().Length > 0) p["content"] = Inline(text.Trim());
            return p;
        }

        public static JsonObject ToDoc(string md)
        {
            var content = new JsonArray();
            var lines = (md ?? "").Replace("\r", "").Split('\n');
            JsonObject? list = null; string? listType = null;
            var para = new List<string>();
            void FlushPara() { if (para.Count > 0) { content.Add(Para(string.Join(" ", para))); para.Clear(); } }
            void EndList() { list = null; listType = null; }
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].TrimEnd();
                var t = line.TrimStart();
                var h = System.Text.RegularExpressions.Regex.Match(t, @"^(#{1,4})\s+(.*)$");
                var task = System.Text.RegularExpressions.Regex.Match(t, @"^[-*]\s+\[( |x|X)\]\s+(.*)$");
                var bullet = System.Text.RegularExpressions.Regex.Match(t, @"^[-*]\s+(.*)$");
                var num = System.Text.RegularExpressions.Regex.Match(t, @"^\d+[.)]\s+(.*)$");
                if (t.Length == 0) { FlushPara(); EndList(); continue; }
                if (h.Success) { FlushPara(); EndList(); content.Add(new JsonObject { ["type"] = "heading", ["attrs"] = new JsonObject { ["level"] = Math.Min(3, h.Groups[1].Value.Length) }, ["content"] = Inline(h.Groups[2].Value.Trim()) }); continue; }
                if (t.StartsWith("|"))
                {
                    FlushPara(); EndList();
                    var rows = new List<string[]>();
                    while (i < lines.Length && lines[i].TrimStart().StartsWith("|"))
                    {
                        var cells = lines[i].Trim().Trim('|').Split('|').Select(c => c.Trim()).ToArray();
                        if (!cells.All(c => System.Text.RegularExpressions.Regex.IsMatch(c, @"^:?-{2,}:?$"))) rows.Add(cells);
                        i++;
                    }
                    i--;
                    var table = new JsonObject { ["type"] = "table", ["content"] = new JsonArray() };
                    for (var r = 0; r < rows.Count; r++)
                    {
                        var row = new JsonObject { ["type"] = "tableRow", ["content"] = new JsonArray() };
                        foreach (var c in rows[r]) ((JsonArray)row["content"]!).Add(new JsonObject { ["type"] = r == 0 ? "tableHeader" : "tableCell", ["content"] = new JsonArray(Para(c)) });
                        ((JsonArray)table["content"]!).Add(row);
                    }
                    if (rows.Count > 0) content.Add(table);
                    continue;
                }
                string? kind = task.Success ? "taskList" : bullet.Success ? "bulletList" : num.Success ? "orderedList" : null;
                if (kind != null)
                {
                    FlushPara();
                    if (list == null || listType != kind) { list = new JsonObject { ["type"] = kind, ["content"] = new JsonArray() }; listType = kind; content.Add(list); }
                    var item = kind == "taskList"
                        ? new JsonObject { ["type"] = "taskItem", ["attrs"] = new JsonObject { ["checked"] = task.Groups[1].Value.Trim().Length > 0 }, ["content"] = new JsonArray(Para(task.Groups[2].Value)) }
                        : new JsonObject { ["type"] = "listItem", ["content"] = new JsonArray(Para(kind == "bulletList" ? bullet.Groups[1].Value : num.Groups[1].Value)) };
                    ((JsonArray)list["content"]!).Add(item);
                    continue;
                }
                EndList();
                para.Add(t);
            }
            FlushPara();
            if (content.Count == 0) content.Add(new JsonObject { ["type"] = "paragraph" });
            return new JsonObject { ["type"] = "doc", ["content"] = content };
        }
    }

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

            // ── Leads ──
            new("leads_list", "List leads", "Leads inbox: people who may become patients, newest first, with status, source and owner.",
                "GET", "/api/v1/leads", S(None,
                    ("status", P("string", "Only this status.", "new", "contacted", "appointment", "arrived", "admitted", "lost")),
                    ("source", P("string", "Only this source, e.g. whatsapp, web, google_listing, google_ads, meta_ads, camp, partner.")),
                    ("q", P("string", "Search name, phone or message.")),
                    ("period", P("string", "Only leads that came in during this period: today, yesterday, week, month, 7, 30, 90 or custom.", "today", "yesterday", "week", "month", "7", "30", "90", "custom")),
                    ("from", P("string", "Custom: first day, yyyy-MM-dd.")), ("to", P("string", "Custom: last day, yyyy-MM-dd.")),
                    ("mine", P("boolean", "Only leads owned by me.")),
                    ("unassigned", P("boolean", "Only leads with no owner.")),
                    Page, ("pageSize", P("integer", "Up to 100. Default 30."))), true),
            new("leads_summary", "Leads summary", "Counts by status and source for a period (this month unless asked), and reply times.",
                "GET", "/api/v1/leads/summary", S(None, ("period", P("string", "today, yesterday, week (this week), month (this month), 7, 30, 90 or custom (with from and to).", "today", "yesterday", "week", "month", "7", "30", "90", "custom")), ("from", P("string", "Custom: first day, yyyy-MM-dd.")), ("to", P("string", "Custom: last day, yyyy-MM-dd."))), true),
            new("leads_progress", "How the leads work is going", "For a period (today, yesterday, this week, this month, the last 7/30/90 days or two dates): leads that came in and how far they got, how fast the team replied (median and within target), status moves made, WhatsApp messages in and replies sent (team and automatic), calls and notes, what each team member did (replies, calls, notes, moves, booked, came, open and late now), sources and a day-by-day line. Use it for daily and weekly progress reports.",
                "GET", "/api/v1/leads/progress", S(None, ("period", P("string", "today, yesterday, week (this week), month (this month), 7, 30, 90 or custom (with from and to).", "today", "yesterday", "week", "month", "7", "30", "90", "custom")), ("from", P("string", "Custom: first day, yyyy-MM-dd.")), ("to", P("string", "Custom: last day, yyyy-MM-dd."))), true),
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
            new("whatsapp_conversations", "WhatsApp conversations", "Conversations on the hospital's WhatsApp number, newest first, each with its labels, notes and any open call back. filter needs_reply lists only the chats that need an answer now, longest waiting first: the person wrote last (the instant greeting doesn't count), the free-reply window is open, no one on the desk wrote in the last 20 minutes, the booking bot isn't mid-way, it isn't a lone ok or thanks, and it isn't the doctor, a partner without a lead, or someone who said stop.",
                "GET", "/api/v1/whatsapp/conversations", S(None,
                    ("filter", P("string", "Default open.", "needs_reply", "open", "unread", "mine", "unassigned", "leads", "partners", "done", "all")),
                    ("label", P("string", "Only chats with this label, e.g. waiting-day.")),
                    ("q", P("string", "Search name, number or message.")), Page, ("pageSize", P("integer", "Up to 100."))), true),
            new("whatsapp_conversation", "Open a WhatsApp conversation", "All messages with one number, and whether a free reply is still possible (24-hour window).",
                "GET", "/api/v1/whatsapp/conversations/{phone}", S(new[] { "phone" }, ("phone", P("string", "The number as listed, e.g. 919876543210."))), true),
            new("whatsapp_claude_desk", "Claude replies on WhatsApp", "Whether Claude answers WhatsApp chats by itself (off, draft or on), its limits, replies sent today and its last 50 runs: who, what it did (replied, drafted, handed to the team, no reply, skipped and why) and what it sent.",
                "GET", "/api/v1/whatsapp/claude-desk", S(None), true),
            new("whatsapp_suggest_reply", "Suggest a WhatsApp reply", "NexMarket's own suggested reply for a conversation, as a starting point.",
                "POST", "/api/v1/whatsapp/conversations/{phone}/suggest", S(new[] { "phone" }, ("phone", P("string", "The number."))), true),
            new("whatsapp_send_text", "Send a WhatsApp reply", "Sends a text from the hospital's number. Only within 24 hours of the person's last message; otherwise use a template. Show the text to the user first.",
                "POST", "/api/v1/whatsapp/conversations/{phone}/text", S(new[] { "phone", "text" }, ("phone", P("string", "The number.")), ("text", P("string", "The message.")),
                    ("bookButton", P("boolean", "true adds the \"📅 Appointment lein\" button under the message; tapping it starts the WhatsApp booking chat. Use when inviting them to book."))),
                false, OpenWorld: true),
            new("whatsapp_reports", "Reports sent on WhatsApp", "Photos and documents patients sent (reports, prescriptions, scans): all, one person's, or only those nobody has read yet (pending), with what was read from each.",
                "GET", "/api/v1/whatsapp/reports", S(None, ("phone", P("string", "Only this number.")), ("pending", P("boolean", "Only reports not read yet.")),
                    ("days", P("integer", "How far back, 1 to 30 days. Default 7."))), true),
            new("whatsapp_report_open", "Open a report sent on WhatsApp", "The photo or PDF itself, to read. Comes back as a picture or a file.",
                "GET", "/api/v1/whatsapp/reports/{id}/content", S(new[] { "id" }, Id("report (message)")), true),
            new("whatsapp_report_save", "Save what a report says", "Saves the values read from a report (tests and results, dates, names, impressions as written) and a short observation for the desk, shown beside the chat. The observation explains in plain words what the report is about and what to bring up with the doctor; it is never a diagnosis.",
                "PUT", "/api/v1/whatsapp/reports/{id}", S(new[] { "id" }, Id("report (message)"),
                    ("data", P("string", "The values in the report, one per line, as written (up to 4,000 characters).")),
                    ("note", P("string", "The observation for the desk in simple Hinglish, as points: one per line, each starting with a short label and a colon (e.g. Report: CT, 26 Oct | Pathri: baayi kidney mein 15 mm | Dhyan dein: ...); the key label is shown in bold (up to 1,000 characters)."))), false),
            new("whatsapp_alert_doctor", "Alert the doctor about a patient", "Sends the doctor, on his own WhatsApp, a short alert in points (simple Hinglish): what it is about, the patient's name, number, problem, key points from the reports and a link to the chat, then the reports they sent in the last 7 days. NexMarket holds back repeats: a new patient once in 12 hours; booked, complaint and update once per kind in 12 hours (force lets one more through); urgent always; at most 4 a day per patient (urgent 6). A held-back alert answers with why; don't retry it.",
                "POST", "/api/v1/whatsapp/conversations/{phone}/alert-doctor", S(new[] { "phone" }, ("phone", P("string", "The patient's number.")),
                    ("kind", P("string", "What it is about: new (a new patient, default), booked (a visit was booked), urgent (a red flag), complaint (unhappy, nobody called), update (a new question or newer report from a patient he already knows).", "new", "booked", "urgent", "complaint", "update")),
                    ("problem", P("string", "The patient's problem in a few simple Hinglish words, one line (e.g. Peshab ki dhaar patli, ilaaj chahiye).")),
                    ("points", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "Up to 6 short Hinglish points the doctor must see at a glance: key report findings with numbers, anything urgent, what the patient asked. One line each." }),
                    ("summary", P("string", "Older one-paragraph form; leave out when problem and points are given.")),
                    ("force", P("boolean", "Send even though this patient was sent in the last 12 hours."))), false, OpenWorld: true),
            new("whatsapp_doctor_alert", "Doctor alert settings", "Where doctor alerts go, the template used, and reports waiting for the doctor to reply.",
                "GET", "/api/v1/whatsapp/doctor-alert", S(None), true),
            new("whatsapp_doctor_alert_set", "Set doctor alerts", "Admins only. The doctor's WhatsApp number for patient alerts, and the approved template (default nx_patient_alert, values: name, number, summary, reports, link).",
                "PUT", "/api/v1/whatsapp/doctor-alert", S(None, ("phone", P("string", "The doctor's WhatsApp number; empty to turn alerts off.")),
                    ("template", P("string", "Template name.")), ("language", P("string", "Template language, e.g. en."))), false),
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
            new("whatsapp_chat_note", "Label or note a WhatsApp chat", "Adds or removes labels on a chat and adds a dated line to its note, under your name. The desk and Claude's replies both read them. Suggested labels: intro-sent, waiting-day, booked, missed, discreet, complaint, red-flag, shop, referrer, not-urology, kishanganj, team-only (Claude then leaves the chat to the team). Keep note lines short and factual; never write a test result or condition.",
                "PATCH", "/api/v1/whatsapp/conversations/{phone}", S(new[] { "phone" }, ("phone", P("string", "The number.")),
                    ("addLabels", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "Labels to add." }),
                    ("removeLabels", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "Labels to take off." }),
                    ("addNote", P("string", "One line to add to the note."))), false),
            new("whatsapp_doctor_alerts_sent", "Alerts the doctor got about a patient", "The alerts sent to the doctor about one patient in the last two days (time and kind), and for each kind whether another may go now or why not.",
                "GET", "/api/v1/whatsapp/conversations/{phone}/alerts", S(new[] { "phone" }, ("phone", P("string", "The patient's number."))), true),
            new("book_visit", "Book a patient's visit in one go", "After the person confirmed the summary (name, age, male or female, day): makes the lead if needed, books the Purnia OPD in 1HMS (or keeps the day in NexMarket for Kishanganj, Fridays only, or when 1HMS can't take it), sends the confirmation on WhatsApp with the map pin while the reply window is open, labels the chat booked and tells the doctor (kind booked). A second call for the same person and day doesn't book twice. Answers each step's result; outcome needs_confirm means the doctor isn't sitting that day by 1HMS: nothing was sent, ask the user. Show the user the confirmation text first when you write it yourself.",
                "POST", "/api/v1/visits/book", S(new[] { "phone", "name", "date" },
                    ("phone", P("string", "The WhatsApp number, e.g. 919876543210.")), ("leadId", P("string", "The lead's id, if known.")),
                    ("name", P("string", "The patient's name as they wrote it.")), ("age", P("integer", "Age in years.")), ("sex", P("string", "M, F or O.", "M", "F", "O")),
                    ("date", P("string", "yyyy-MM-dd.")), ("time", P("string", "HH:mm, optional (Kishanganj defaults to 14:00).")),
                    ("place", P("string", "purnia (default) or kishanganj.", "purnia", "kishanganj")),
                    ("reason", P("string", "The problem in plain words, no medicines or tests.")),
                    ("message", P("string", "The confirmation in the person's own language and script; leave out for the standard Hinglish one with the address and Maps link.")),
                    ("confirm", P("boolean", "false to send no WhatsApp confirmation.")), ("alertDoctor", P("boolean", "false to not tell the doctor.")),
                    ("points", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "Extra short Hinglish points for the doctor." }),
                    ("force", P("boolean", "Book in 1HMS even though the doctor isn't sitting that day; only when the user says so."))), false),
            new("callbacks", "People to call back", "Call backs: people the team promised to phone, with why, by when, who has it and whether it is late. status open (default, soonest first), late, today (done today), done or all; phone for one number.",
                "GET", "/api/v1/callbacks", S(None, ("status", P("string", "Default open.", "open", "late", "today", "done", "all")),
                    ("phone", P("string", "Only this number.")), Page, ("pageSize", P("integer", "Up to 100."))), true),
            new("callback_create", "Add a call back", "Puts someone on the team's call-back list, e.g. after telling them on WhatsApp that the team will call. One open call back per number: a second one adds its reason to the open one. Leave dueAt out for two hours from now in calling hours (9 am to 7 pm), or 10 am next morning.",
                "POST", "/api/v1/callbacks", S(new[] { "phone", "reason" }, ("phone", P("string", "The number, e.g. 919876543210.")),
                    ("reason", P("string", "Why to call, in one line (what they want). Never a test result or condition.")),
                    ("name", P("string", "Their name, if the chat name isn't right.")),
                    ("dueAt", P("string", "Call by, ISO date-time with +05:30. Optional.")),
                    ("assignedTo", P("string", "User id of who should call. Optional."))), false),
            new("contact_lists", "Uploaded contact lists", "The lists uploaded in All contacts (e.g. Radiology patients), with how many people each has and how many agreed to WhatsApp messages. A broadcast can go to one list (group uploaded).",
                "GET", "/api/v1/contact-book/lists", S(None), true),
            new("contacts_upload", "Upload contacts to a list", "Adds names and numbers to an uploaded list in All contacts. text is CSV with a first row of column names: a Phone (or Mobile/Contact) column is needed; Name, Referred by and Last visit are used when there. Up to 20,000 rows; send big files in parts to the same list (numbers already on it are refreshed, not doubled). consent true only when the user says these people agreed to WhatsApp messages. dryRun true checks and counts without saving.",
                "POST", "/api/v1/contact-book/upload", S(new[] { "list", "text" }, ("list", P("string", "The list's name, e.g. Radiology patients.")),
                    ("text", P("string", "The CSV text.")), ("consent", P("boolean", "Everyone in it agreed to WhatsApp messages from the hospital.")),
                    ("dryRun", P("boolean", "Only check and count."))), false),
            new("callback_done", "Mark a call back done", "After the team called: what happened, in a line. Only when the user says the call was made.",
                "POST", "/api/v1/callbacks/{id}/done", S(new[] { "id" }, Id("call back"), ("outcome", P("string", "What happened on the call."))), false),
            new("whatsapp_greetings_set", "Set WhatsApp greetings", "Admins only. Changes the instant auto-reply, its welcome picture, the message a QR scan pre-fills, or the hospital name filled into templates. Leave out what stays the same. Show the user the new text first.",
                "PUT", "/api/v1/settings/whatsapp", S(None,
                    ("autoReply", P("string", "Instant reply to a new message (up to 1000 characters).")),
                    ("qrGreeting", P("string", "Message pre-filled when someone scans the WhatsApp QR code (up to 300 characters).")),
                    ("hospitalName", P("string", "Name filled into templates as {{2}} where they name the hospital.")),
                    ("autoReplyImage", P("string", "A public https link to a JPG or PNG sent on top of the instant reply (e.g. the assistant's welcome picture). Empty string to turn it off."))),
                false, OpenWorld: true,
                Body: a =>
                {
                    var f = new JsonObject();
                    foreach (var k in new[] { "autoReply", "qrGreeting", "hospitalName", "autoReplyImage" })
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
            new("website_indexing", "Website indexing", "Whether Google has indexed each live page (Search Console URL Inspection, checked daily): indexed or not, Google's reason in plain words with what to do, last crawl, the canonical Google chose, and whether the page is in the sitemap. Pages that must stay out of Google (/preview, /lander) are flagged if they are in it.",
                "GET", "/api/v1/website/indexing", S(None), true),
            new("website_indexing_check", "Check indexing now", "Checks pages with Search Console again now: give up to 50 paths (e.g. a page published yesterday), or none to check every page (at most every 30 minutes). Only a person can press Request indexing in Search Console.",
                "POST", "/api/v1/website/indexing/check", S(None,
                    ("paths", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "Page paths such as /areas/urologist-for-madhepura. Leave out to check every page." })), false),
            new("seo_today", "SEO today", "The doctor's SEO score out of 100 with its parts, one to-do list in priority order (each with why, who acts and the card), alerts on drops, and 12 weeks of Google visits, calls and directions. Start every SEO task here.",
                "GET", "/api/v1/seo/today", S(None), true),
            new("seo_pages", "SEO page health", "Every page of the website as last checked: status, title, description, headings, canonical, noindex, structured data, images without alt text, words, links in and out, broken links, towns named, sitemap, index state, Google figures and issues in plain words.",
                "GET", "/api/v1/seo/pages", S(None), true),
            new("seo_ranks", "SEO ranks", "Target searches by town, week by week from Search Console: showings, clicks and average place, with the actual searches behind each.",
                "GET", "/api/v1/seo/ranks", S(None, ("weeks", P("integer", "How many weeks, 4 to 52. Default 12."))), true),
            new("seo_questions", "Question searches", "The long, question-style searches people type to reach the website (5 words or more, or with a question word: what, how, kya, kaise, kyu, क्या, कैसे, কি…), in English, Hindi, Hinglish and Bengali, from Search Console over 28 days against the 28 before: showings, clicks, place, topic, the page Google shows for each, whether a heading or FAQ on that page answers it (status answered, answered-low, not-answered, competing, no-page) and what to do. Also the share of showings Google hides (searches made by very few people).",
                "GET", "/api/v1/seo/questions", S(None), true),
            new("improve_scorecard", "Daily improvement scorecard", "How the marketing did, measured on patients who came: leads by source, how many got a reply, booked, came and were admitted; median minutes to first reply and the share answered within 15 minutes; booked visits that didn't come; open and late call backs by person; WhatsApp chats waiting for an answer; Google Ads and Meta spend and cost per patient from ads. Each figure for the last N days (default 7, ending yesterday, India time) against the N days before, and a list of leaks, biggest first. Start every improvement round here.",
                "GET", "/api/v1/improve/scorecard", S(None, ("days", P("integer", "Days to look back, 1 to 90 (default 7)."))), true),
            new("improve_history", "Improvement trend", "Saved daily figures (oldest first): leads, replied, booked, came, admitted, median first reply, late call backs and chats waiting that night, Google Ads and Meta spend, leads and patients from ads. Use it to see whether a change moved a figure.",
                "GET", "/api/v1/improve/history", S(None, ("days", P("integer", "Days to look back, 7 to 400 (default 60)."))), true),
            new("playbooks", "Playbooks", "The written instructions NexMarket's automated jobs follow (how to answer on WhatsApp, how to reply to reviews, SEO rules, call-back rules…), with the version in use and any proposal waiting for approval. The whatsapp-replies playbook is what the WhatsApp assistant answers with: once approved it is written into the desk's rules. drifted=true means someone edited the desk rules directly since.",
                "GET", "/api/v1/improve/playbooks", S(None), true),
            new("playbook_get", "Read a playbook", "One playbook with the text in use, the waiting proposal and every earlier version. Read the active text at the start of any job that follows it.",
                "GET", "/api/v1/improve/playbooks/{key}", S(new[] { "key" }, ("key", P("string", "The playbook's key, e.g. whatsapp-replies."))), true),
            new("playbook_propose", "Propose a playbook change", "Saves a new version of a playbook (or a new playbook) as a proposal, with the evidence behind it. It does not go live: an admin or the marketing manager approves it in NexMarket. Change one thing at a time, so its effect can be measured, and add a ledger entry (improve_ledger_add, kind change) naming the figure it should move.",
                "POST", "/api/v1/improve/playbooks", S(new[] { "key", "text", "why" },
                    ("key", P("string", "Short key: letters, digits and dashes, e.g. whatsapp-replies.")),
                    ("title", P("string", "Title (needed for a new playbook).")),
                    ("area", P("string", "whatsapp, callbacks, ads, seo, reviews, content or system.")),
                    ("text", P("string", "The whole playbook text as it should read, in Markdown.")),
                    ("why", P("string", "The evidence: what the scorecard, chats or results showed, with figures."))), false),
            new("improve_ledger", "Improvement ledger", "Lessons learnt and changes made, each change with the figure it should move, its value before and the day to check it. Use due=true for changes whose check day has come.",
                "GET", "/api/v1/improve/ledger", S(None,
                    ("area", P("string", "Filter: whatsapp, callbacks, ads, seo, reviews, content or system.")),
                    ("status", P("string", "Filter: open, kept, reverted or noted.")),
                    ("due", P("boolean", "Only open changes whose check day has come."))), true),
            new("improve_ledger_add", "Add to the improvement ledger", "Records a lesson (something learnt from a chat, a staff correction or a result) or a change/experiment (with the metric it should move, its value before and the day to check, 14 days by default).",
                "POST", "/api/v1/improve/ledger", S(new[] { "area", "kind", "title" },
                    ("area", P("string", "whatsapp, callbacks, ads, seo, reviews, content or system.")),
                    ("kind", P("string", "lesson, change or experiment.")),
                    ("title", P("string", "One line.")),
                    ("detail", P("string", "What happened or what was changed.")),
                    ("source", P("string", "Where it came from: a chat, a correction by staff, a report, the scorecard.")),
                    ("metric", P("string", "For a change: the figure it should move, e.g. median first reply (minutes).")),
                    ("before", P("string", "Its value now.")),
                    ("checkOn", P("string", "yyyy-MM-dd to look again."))), false),
            new("improve_ledger_result", "Record a change's result", "After the check day: the figure's value now, and whether the change is kept or reverted (revert a playbook by proposing the earlier text; a person approves).",
                "POST", "/api/v1/improve/ledger/{id}/result", S(new[] { "id" }, Id("ledger entry"),
                    ("after", P("string", "The figure's value now.")),
                    ("status", P("string", "kept, reverted, open or noted.")),
                    ("result", P("string", "One or two lines on what happened."))), false),
            new("seo_crawl", "Check the website now", "Fetches every page of the website again (at most every 15 minutes) and refreshes the page health and to-do list.",
                "POST", "/api/v1/seo/crawl", S(None), false),
            new("seo_todo_done", "Mark an SEO to-do done", "Hides a to-do item for 7 days after its fix; it comes back if the problem is still there.",
                "POST", "/api/v1/seo/todo/done", S(new[] { "key" }, ("key", P("string", "The item's key from seo_today."))), false),
            new("seo_listing", "The doctor's Google listing", "His Business Profile item by item (name, categories, description, hours, service area, services, photos, posts, review link), what to fix and who fixes it, review figures, and people who came for a visit with whether they were asked for a review.",
                "GET", "/api/v1/seo/listing", S(None), true),
            new("seo_listing_propose", "Propose a change to the doctor's Google listing", "Proposes one change (field description, website, phone, hours, services or holidays). Nothing changes on Google until the doctor or an admin presses Apply on the Google listing tab. Description 100–750 letters, no links, no superlatives or promises (NMC); website a full https address with ?utm_source=google&utm_medium=organic&utm_campaign=gbp; phone: the main number in text and up to two others in otherPhones (10-digit Indian numbers; a number change can make Google ask to verify the listing again); hours: days MONDAY…SUNDAY with open and close HH:mm; services: names and short plain descriptions, added to the ones already there; holidays: holiday hours for the days in dates (yyyy-MM-dd), open from open to close (default 10:00–16:00; medical services stay open on national holidays) or closed true for a day the OPD is really shut, kept alongside holiday hours already set for other days. A newer proposal for the same field replaces the open one.",
                "POST", "/api/v1/seo/listing/edits", S(new[] { "field", "why" },
                    ("field", P("string", "description | website | phone | hours | services | holidays")), ("text", P("string", "New description, website address, or main phone number.")),
                    ("otherPhones", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "For phone: up to two other numbers to show; empty removes them." }),
                    ("days", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "For hours: MONDAY … SUNDAY." }),
                    ("open", P("string", "For hours or holidays: opening time HH:mm, e.g. 10:00.")), ("close", P("string", "For hours or holidays: closing time HH:mm, e.g. 16:00.")),
                    ("dates", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "For holidays: the days, yyyy-MM-dd (up to 15)." }),
                    ("closed", P("boolean", "For holidays: true only for a day the OPD is really closed.")),
                    ("services", new JsonObject { ["type"] = "array", ["description"] = "For services: [{name, description}].", ["items"] = new JsonObject { ["type"] = "object",
                        ["properties"] = new JsonObject { ["name"] = new JsonObject { ["type"] = "string" }, ["description"] = new JsonObject { ["type"] = "string" } } } }),
                    ("why", P("string", "Why it helps, in one line (the data behind it)."))), false),
            new("seo_listing_refresh", "Read the Google listing now", "Reads the Business Profile from Google again (at most every 10 minutes); it is also read every morning.",
                "POST", "/api/v1/seo/listing/refresh", S(None), false),
            new("seo_speed", "Page speed on phones", "How fast the doctor's main pages load on a phone (Google PageSpeed Insights): score out of 100, largest content time, layout shift, real visitors' figures when Google has them, and the biggest fixes. Checked every Monday.",
                "GET", "/api/v1/seo/speed", S(None), true),
            new("seo_speed_check", "Check page speed now", "Starts a speed check of up to 15 pages (at most every 2 hours); it takes a few minutes, then read seo_speed.",
                "POST", "/api/v1/seo/speed/check", S(None), false),
            new("seo_authority", "The doctor on other sites", "The six directories (Justdial, Practo, Sulekha, Lybrate, Credihealth, Bajaj Finserv Health) with their status (correct, wrong, missing, unchecked), the pages found naming or linking to the doctor, the authority score, and the reference facts every entry must match (from the Google listing).",
                "GET", "/api/v1/seo/authority", S(None), true),
            new("seo_directory_save", "Save a directory check", "Records what the doctor's entry on one directory shows. Status correct only when name, address, phone and hours match the reference word for word; wrong needs a note saying what differs; missing when no entry was found.",
                "PUT", "/api/v1/seo/authority/directory", S(new[] { "site", "status" },
                    ("site", P("string", "Directory name exactly as listed by seo_authority.")), ("status", P("string", "correct | wrong | missing | unchecked | unavailable (site does not take listings from India yet)")),
                    ("url", P("string", "Address of the entry, https://…")), ("name", P("string", "Name shown")), ("address", P("string", "Address shown")),
                    ("phone", P("string", "Phone shown")), ("hours", P("string", "Hours shown")), ("specialty", P("string", "Specialty shown")),
                    ("note", P("string", "What is wrong or missing, in plain words."))), false),
            new("seo_mention_add", "Save a page that names the doctor", "Adds a page elsewhere (news, camp coverage, IMA, partner clinic, college, directory, social) that names the doctor or the hospital; updates it if the address is already saved.",
                "POST", "/api/v1/seo/authority/mention", S(new[] { "url", "title" },
                    ("url", P("string", "Full address, https://…")), ("title", P("string", "The page's title")),
                    ("kind", P("string", "news | directory | social | partner | college | association | other")),
                    ("links", P("boolean", "The page links to the hospital's website.")), ("namesDoctor", P("boolean", "The page names the doctor himself or herself.")),
                    ("note", P("string", "Anything worth knowing, e.g. a wrong phone number on the page."))), false),
            new("seo_ai_answers", "AI answers about the doctor", "The set questions (with ids; where is search for AI search tools or maps for the Google listing's Ask Maps) and what AI tools answered over the last 6 months: whether the doctor or the hospital was named, who was named first, wrong facts and the sources cited. Also Google's own AI Overviews and AI Mode figures from Search Console (clicks, impressions, share of all impressions, pages; no search terms) and the saved Bing Copilot citation months.",
                "GET", "/api/v1/seo/ai", S(None), true),
            new("seo_ai_answer_save", "Save an AI answer", "Records one answer to one set question for this month (one per question and tool; saving again replaces it). Summarise in your own words; do not paste the answer.",
                "POST", "/api/v1/seo/ai/answer", S(new[] { "questionId", "engine", "summary", "namesDoctor" },
                    ("questionId", P("string", "The question's id from seo_ai_answers.")), ("engine", P("string", "Which tool answered: Claude (web search), Google AI Overview, Google AI Mode, Ask Maps (Google listing), Bing Copilot, ChatGPT, Gemini or Perplexity.")),
                    ("month", P("string", "yyyy-MM; this month if left out.")), ("namesDoctor", P("boolean", "The answer names the doctor (Departments & doctors → Names).")),
                    ("namesHospital", P("boolean", "The answer names the hospital.")), ("firstNamed", P("string", "Who it named first, if not the doctor.")),
                    ("summary", P("string", "Two or three sentences on what the answer said.")), ("wrong", P("string", "A wrong fact about the doctor in the answer, if any.")),
                    ("sources", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "Addresses of the sources the answer cited." })), false),
            new("seo_bing_ai_save", "Save Bing Copilot citations", "Saves one month of Bing's AI Performance report (Bing Webmaster Tools): how often Copilot cited the website, how many pages, the searches it answered with it and the pages cited most. Bing gives these only on its own pages, so they come from the report or its download; saving a month again replaces it.",
                "PUT", "/api/v1/seo/ai/bing", S(new[] { "citations", "citedPages" },
                    ("month", P("string", "yyyy-MM; this month if left out.")), ("citations", P("integer", "Total citations in the month.")), ("citedPages", P("integer", "How many different pages were cited.")),
                    ("queries", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "Grounding queries, most cited first (up to 20)." }),
                    ("pages", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "Pages cited most (up to 20)." }),
                    ("note", P("string", "Anything worth knowing about the month."))), false),
            new("seo_compliance", "Rules check on pages, posts and review requests", "Sentences on the website (working copies), in posts of the last 90 days and in WhatsApp templates that break a rule: NMC advertising rules (best, promises, prices as offers, patient stories, comparisons), the hospital's rules (no medicine names or doses, no fees), Google's review rules for the review request (no rewards, no asking only happy patients) and words that make Google limit an ad landing on a service page. Level fix, check or note. It only points; changes go through the usual approval.",
                "GET", "/api/v1/seo/compliance", S(None), true),
            new("seo_report", "Monthly SEO report", "The month's SEO report for the doctor: score at the start and end, search and listing figures against the month before, reviews, website enquiries, ranks that moved, listing items to fix, directories, mentions, AI answers, slow pages.",
                "GET", "/api/v1/seo/report", S(None, ("month", P("string", "yyyy-MM; this month (so far) if left out."))), true),
            new("seo_map_ranks", "Map position by town and competitors", "Where the doctor's listing shows on the map when the tracked searches are made from each town, the listings shown above it (rating, reviews, category), drops since the last check, and links to the website. Paid data: empty until an admin turns a provider on.",
                "GET", "/api/v1/seo/maps", S(None), true),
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

            // ── Google ads ──
            new("google_ads_campaigns", "Google Ads campaigns", "Google Search campaigns: spend, clicks, calls, CRM leads (WhatsApp code, website form, lead form), patients who came, cost per patient, daily budget, on/off/ended; drafts waiting for approval.",
                "GET", "/api/v1/google/ads/campaigns", S(None, From, To), true),
            new("google_ads_campaign", "Open a Google Ads campaign", "One campaign day by day, its keywords and the searches that showed it, the leads it brought and its change history.",
                "GET", "/api/v1/google/ads/campaigns/{id}", S(new[] { "id" }, ("id", P("string", "Google Ads campaign id.")), ("days", P("integer", "How many days, default 14."))), true),
            new("google_ads_switch", "Switch a Google Ads campaign on or off", "Pauses or starts a campaign on Google straight away. Switching on spends money: ask the user first.",
                "POST", "/api/v1/google/ads/campaigns/{id}/status", S(new[] { "id", "on" }, ("id", P("string", "Google Ads campaign id.")), ("on", P("boolean", "true to run, false to pause."))),
                false, Destructive: true, OpenWorld: true),
            new("google_ads_budget", "Change a Google Ads daily budget", "Sets the daily budget in rupees. A raise of more than half needs confirm=true after the user agrees.",
                "PUT", "/api/v1/google/ads/campaigns/{id}/budget", S(new[] { "id", "daily" }, ("id", P("string", "Google Ads campaign id.")),
                    ("daily", P("number", "New daily budget in rupees.")), ("confirm", P("boolean", "The user agreed to a big raise."))),
                false, Destructive: true, OpenWorld: true),
            new("google_ads_block_search", "Block a search on a Google campaign", "Stops the campaign showing for a search (adds it as a phrase negative keyword). Use for searches that waste money: jobs, free, home remedies.",
                "POST", "/api/v1/google/ads/campaigns/{id}/block", S(new[] { "id", "text" }, ("id", P("string", "Google Ads campaign id.")), ("text", P("string", "The words to block."))),
                false, OpenWorld: true),

            // ── 1HMS: OPD appointments ──
            new("hms_doctors", "Doctors in 1HMS", "Doctors listed in 1HMS, the hospital's own system, with their 1HMS doctor id. Bookings go to the doctor picked in 1HMS setup unless another id is given.",
                "GET", "/api/v1/hms/doctors", S(None, ("q", P("string", "Part of the doctor's name."))), true, OpenWorld: true),
            new("hms_availability", "Doctor's OPD on a day", "Whether the doctor sits in OPD on a day, and the shift times, from his schedule in 1HMS.",
                "GET", "/api/v1/hms/availability", S(new[] { "date" }, ("date", P("string", "yyyy-MM-dd.")), ("doctorId", P("string", "1HMS doctor id; default the setup doctor."))), true, OpenWorld: true),
            new("hms_book_appointment", "Book an OPD appointment in 1HMS", "Books an OPD appointment request in 1HMS for a person who wants to come, from their lead or phone. 1HMS sends the patient its confirmation SMS and WhatsApp and the desk confirms the slot. The lead moves to Appointment. Confirm the name, day and time with the user first; never quote fees. If it answers needsConfirm (doctor not sitting that day, or already booked that day), tell the user and call again with force=true only if they agree.",
                "POST", "/api/v1/hms/bookings", S(new[] { "date" },
                    ("leadId", P("string", "The lead's id (from leads_list or lead_get).")), ("phone", P("string", "Patient's mobile, if there is no lead.")),
                    ("name", P("string", "Patient's full name as it should be in 1HMS. Default the lead's name.")),
                    ("age", P("integer", "Age in years, if known.")), ("sex", P("string", "M, F or O, if known.", "M", "F", "O")),
                    ("city", P("string", "Town or village, if known.")), ("date", P("string", "yyyy-MM-dd, today up to 60 days ahead.")),
                    ("time", P("string", "Preferred time HH:mm (24-hour), optional.")),
                    ("reason", P("string", "Short reason in plain words, e.g. 'Kidney stone consultation'. No medicines or tests.")),
                    ("language", P("string", "Language of 1HMS's confirmation.", "hi", "hinglish", "en")),
                    ("doctorId", P("string", "1HMS doctor id; default the setup doctor.")),
                    ("force", P("boolean", "Book even though 1HMS says the doctor isn't sitting or the person is already booked that day."))),
                false, OpenWorld: true),
            new("leads_visits", "Who is coming to the hospital", "Leads with a visit day: coming today, tomorrow and in the next week, and those whose day passed without coming (missed), with whether the evening-before and morning WhatsApp reminders went out.",
                "GET", "/api/v1/leads/visits", S(None), true),
            new("lead_visit_set", "Set the day a lead will come", "Sets the day (and time) a lead said they'll come, or clears it with an empty date. The lead moves to Appointment; WhatsApp reminders go out the evening before (6–9 pm) and that morning (7:30–11 am). 1HMS bookings set this by themselves.",
                "PUT", "/api/v1/leads/{id}/visit", S(new[] { "id" }, ("id", P("string", "The lead's id.")), ("date", P("string", "yyyy-MM-dd; empty to clear.")), ("time", P("string", "HH:mm, optional."))), false),
            new("hms_appointments", "1HMS appointments booked from NexMarket", "Appointments booked in 1HMS from NexMarket: for one lead, one phone, or a day range (default the next 30 days), with their 1HMS state.",
                "GET", "/api/v1/hms/bookings", S(None, ("leadId", P("string", "Only this lead.")), ("phone", P("string", "Only this mobile.")), From, To,
                    ("all", P("boolean", "Include bookings 1HMS refused."))), true),
            new("hms_cancel_appointment", "Cancel a 1HMS appointment", "Cancels an appointment booked from NexMarket in 1HMS. Ask the user first.",
                "POST", "/api/v1/hms/bookings/{id}/cancel", S(new[] { "id" }, ("id", P("string", "Booking id from hms_appointments.")), ("reason", P("string", "Why, in a few words."))),
                false, Destructive: true, OpenWorld: true),
            new("hms_reschedule_appointment", "Move a 1HMS appointment", "Moves an appointment booked from NexMarket to another day (and time) in 1HMS. Confirm the new day with the user first.",
                "POST", "/api/v1/hms/bookings/{id}/move", S(new[] { "id", "date" }, ("id", P("string", "Booking id from hms_appointments.")),
                    ("date", P("string", "New day, yyyy-MM-dd.")), ("time", P("string", "New time HH:mm, optional."))),
                false, OpenWorld: true),

            // ── 1HMS link (the key a 1HMS admin made, with the permissions 1HMS allows) ──
            // ── Content tracker (on Today): every post, video, broadcast, Google post and hand task of the week, by platform ──
            new("content_week", "The week's content by platform", "Every piece of a week (Brand Studio posts, the doctor's videos, WhatsApp broadcasts, Google posts and hand tasks such as shoots) with each platform's state: posted (with link and who: a person, NexMarket or Claude), scheduled, due today, late, ready, being written. Also the counts and what is late in plain words. Read it before saying what is left to post.",
                "GET", "/api/v1/content/week", S(None, ("start", P("string", "Any day of the week, yyyy-MM-dd; default this week."))), true),
            new("content_mark", "Mark a platform posted", "Marks one platform of a piece posted, with the post's link, after Claude (or the user, who told you) posted it; the tracker then shows it as done by Claude. Only for what was really posted. Use remove=true to take a wrong mark off. Broadcasts and Google posts mark themselves.",
                "POST", "/api/v1/content/mark", S(new[] { "source", "id", "platform" },
                    ("source", P("string", "post, script or task, from content_week.", "post", "script", "task")), ("id", P("string", "The piece's id from content_week.")),
                    ("platform", P("string", "Platform key: instagram, facebook, youtube, x, linkedin, gbp, wachannel, wastatus, snapchat, sharechat, substack, quora, reddit, practo, justdial.")),
                    ("url", P("string", "The post's full link, if there is one.")), ("remove", P("boolean", "Take the mark off.")), ("note", P("string", "A short note, optional."))),
                false),
            new("content_task_add", "Add a hand task to the tracker", "Adds work no other screen makes by itself: a shoot with the doctor, a camp post, a print, a reel made on a phone. Its owner is reminded at 7 pm the day before and while it is late. Confirm the day, owner and platforms with the user first.",
                "POST", "/api/v1/content/tasks", S(new[] { "kind", "title", "due" },
                    ("kind", P("string", "What kind.", "shoot", "post", "reel", "camp", "print", "other")), ("title", P("string", "What needs doing, in a few words.")),
                    ("due", P("string", "India date and time, yyyy-MM-ddTHH:mm.")), ("owner", P("string", "agentId of who does it (from content_week people), or claude.")),
                    ("platforms", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "Platform keys it must reach; empty for a shoot." }),
                    ("note", P("string", "Anything the owner should know.")), ("repeatWeekly", P("boolean", "Comes back every week.")), ("remind", P("boolean", "Remind the owner (default yes)."))),
                false),
            new("content_task_update", "Change or finish a hand task", "Changes a hand task (day, owner, platforms, title), marks it done, or takes it off the tracker. Ask the user before taking a task off.",
                "PUT", "/api/v1/content/tasks/{id}", S(new[] { "id" }, ("id", P("string", "Task id from content_week.")),
                    ("kind", P("string", "What kind.", "shoot", "post", "reel", "camp", "print", "other")), ("title", P("string", "New title.")),
                    ("due", P("string", "India date and time, yyyy-MM-ddTHH:mm.")), ("owner", P("string", "agentId or claude.")),
                    ("platforms", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "Platform keys it must reach." }),
                    ("note", P("string", "Note.")), ("repeatWeekly", P("boolean", "Comes back every week.")), ("remind", P("boolean", "Remind the owner."))),
                false),
            new("content_task_done", "Mark a hand task done", "Marks a hand task done (a shoot that happened, a print that went out), or not done again with undo.",
                "POST", "/api/v1/content/tasks/{id}/done", S(new[] { "id" }, ("id", P("string", "Task id from content_week.")), ("undo", P("boolean", "Not done after all."))), false),

            new("hms_link_status", "1HMS link: what it may do", "Whether 1HMS is connected with a link key, what 1HMS allows (book OPD, request admissions, prescriptions, discharge letters, OPD and IPD records), its doctors, the last sync and how many visits and admissions were brought in.",
                "GET", "/api/v1/hms-link", S(None), true, OpenWorld: true),
            new("hms_documents", "A patient's 1HMS record and documents", "For a phone: OPD visits and admissions brought in from 1HMS, admission requests, and the prescriptions and discharge letters 1HMS has (each with an id for hms_document_send). Never write a diagnosis or result from it into a public reply.",
                "GET", "/api/v1/hms-link/patient/{phone}", S(new[] { "phone" }, ("phone", P("string", "The patient's mobile, e.g. 919876543210."))), true, OpenWorld: true),
            new("hms_document_send", "Send a prescription or discharge letter on WhatsApp", "Sends one document from 1HMS to the patient on WhatsApp: as a PDF inside the 24-hour window, otherwise with the share template. Only to the patient's own 1HMS number; to another number only when the user confirmed it is the patient's or family's (checked=true). Ask the user before sending.",
                "POST", "/api/v1/hms-link/documents/send", S(new[] { "phone", "documentId" },
                    ("phone", P("string", "The patient's mobile in 1HMS.")), ("documentId", P("string", "Id from hms_documents.")),
                    ("to", P("string", "Another number to send to (family), optional.")), ("checked", P("boolean", "The user confirmed the other number is the patient's or family's.")),
                    ("patientName", P("string", "Name for the template greeting, optional."))),
                false, OpenWorld: true),
            new("hms_admission_request", "Ask 1HMS for an admission", "Sends an admission request to 1HMS for a patient already registered there (book an OPD visit first if not). The 1HMS desk confirms the date and bed; the answer comes back with the 15-minute sync. Confirm the doctor, day and reason with the user first.",
                "POST", "/api/v1/hms-link/admission-requests", S(new[] { "reason" },
                    ("leadId", P("string", "The lead's id.")), ("phone", P("string", "Mobile, if there is no lead.")), ("name", P("string", "Patient's name.")),
                    ("doctorId", P("string", "1HMS doctor id from hms_link_status; default the setup doctor.")), ("plannedDate", P("string", "yyyy-MM-dd, optional.")),
                    ("reason", P("string", "Why, in plain words, e.g. 'Kidney stone operation'. No medicines or tests.")), ("notes", P("string", "Anything the desk should know, optional."))),
                false, OpenWorld: true),
            new("hms_data_summary", "Hospital data for marketing", "OPD and IPD brought in from 1HMS for a date range (default the last 6 months): by month, area, doctor, problem and source, leads → OPD → IPD by source, and partners whose patients came. Needs the Hospital data permission.",
                "GET", "/api/v1/hms-link/report", S(None, ("from", P("string", "yyyy-MM-dd.")), ("to", P("string", "yyyy-MM-dd."))), true),

            // ── All contacts: Scratch report ──
            new("scratch_runs", "Scratch report searches", "Searches the team asked for on All contacts → Find more contacts: districts, kinds of places (doctor, nursing_home, pharmacy, lab, rmp, ambulance, shop, other) and where to look. open=true gives only those waiting or running. Run them by searching public listings and adding what you find with scratch_add.",
                "GET", "/api/v1/contact-book/scratch/runs", S(None, ("open", P("boolean", "Only searches waiting or running."))), true),
            new("scratch_run_update", "Update a Scratch report search", "Marks a search running, done or cancelled, and records progress per district and kind (\"Purnia|pharmacy\": number found, -1 while searching).",
                "PATCH", "/api/v1/contact-book/scratch/runs/{id}", S(new[] { "id" }, ("id", P("string", "The search's id.")), ("status", P("string", "running, done or cancelled.", "running", "done", "cancelled")),
                    ("progress", new JsonObject { ["type"] = "object", ["description"] = "\"District|kind\" → how many found.", ["additionalProperties"] = new JsonObject { ["type"] = "integer" } }),
                    ("note", P("string", "A short note for the team (what was searched, what was hard to find)."))), false),
            new("scratch_add", "Add contacts to the Scratch report", "Adds publicly listed contacts of clinics, nursing homes, medical stores, labs, RMP clinics, ambulances and shops in Purnia, Kishanganj, Katihar, Araria, Madhepura, Uttar Dinajpur and Malda. ONLY numbers a business lists for the public (directory listings, government facility lists, its own website or signboard), each with where it was found; never personal mobiles from social media, chat groups or people-finder sites, and never Google Maps data. A number already here gets the source added instead of a second record. Rows wait in \"To check\" until the team adds them. Run with dryRun true first.",
                "POST", "/api/v1/contact-book/scratch", S(new[] { "rows" },
                    ("rows", new JsonObject
                    {
                        ["type"] = "array", ["description"] = "Up to 300 rows.",
                        ["items"] = S(new[] { "name", "type", "phone", "district", "source" },
                            ("name", P("string", "The clinic, shop or centre as listed.")), ("person", P("string", "The doctor or proprietor named on the listing, if any.")),
                            ("type", P("string", "Kind of place.", "doctor", "nursing_home", "pharmacy", "lab", "rmp", "ambulance", "shop", "other")),
                            ("phone", P("string", "The listed number.")), ("phone2", P("string", "A second listed number.")),
                            ("address", P("string", "Address as listed.")), ("town", P("string", "Town or block.")), ("district", P("string", "District.")),
                            ("hours", P("string", "Opening hours, if listed.")), ("source", P("string", "Where it is listed: Justdial, IndiaMART, Bihar health facility list, Clinic website…")),
                            ("sourceUrl", P("string", "The page it is listed on."))),
                    }),
                    ("runId", P("string", "The search these came from (scratch_runs).")), ("dryRun", P("boolean", "true to check without saving."))), false),
            new("scratch_uploads", "Signboard photos and lists to read", "Photos of clinic, medical store and lab signboards, and lists (Excel, CSV, PDF, Word, photos of printed lists) the team uploaded on Find more contacts. status=waiting gives those not read yet. Open each with scratch_upload_open, add the businesses it shows with scratch_add (source \"Signboard photo\" or \"List from <who gave it>\"), then mark it with scratch_upload_done.",
                "GET", "/api/v1/contact-book/scratch/uploads", S(None, ("status", P("string", "waiting, read or skipped.", "waiting", "read", "skipped"))), true),
            new("scratch_upload_open", "Open a signboard photo or list", "The photo or file itself, to read. Comes back as a picture or a file.",
                "GET", "/api/v1/contact-book/scratch/uploads/{id}/content", S(new[] { "id" }, ("id", P("string", "The upload's id."))), true),
            new("scratch_upload_done", "Mark a photo or list as read", "After adding what it shows: status read with how many records it gave, or skipped with why (blurred, no number, personal numbers only, not in our districts).",
                "PATCH", "/api/v1/contact-book/scratch/uploads/{id}", S(new[] { "id", "status" }, ("id", P("string", "The upload's id.")),
                    ("status", P("string", "read, skipped, or waiting to put it back.", "read", "skipped", "waiting")), ("records", P("integer", "Records added from it.")),
                    ("note", P("string", "One line for the team: what it showed, or why it was skipped."))), false),
            new("scratch_list", "Scratch report", "Contacts in the Scratch report with their status (new = not called, interested, callback, not_interested, wrong, closed, partner, review = waiting to be checked), counts per district and who handles each.",
                "GET", "/api/v1/contact-book/scratch", S(None, ("q", P("string", "Name, number or town.")), ("district", P("string", "District.")),
                    ("type", P("string", "Kind of place.")), ("status", P("string", "Status.")), Page, ("size", P("integer", "10 to 200. Default 50."))), true),
            new("scratch_update", "Update a Scratch report contact", "Records a call's outcome, a note, who handles it, the next step date or whether they agreed to WhatsApp updates (only when they said yes on the call).",
                "PATCH", "/api/v1/contact-book/scratch/{id}", S(new[] { "id" }, ("id", P("string", "The contact's id.")),
                    ("status", P("string", "Outcome.", "new", "interested", "callback", "not_interested", "wrong", "closed", "partner")), ("note", P("string", "Note.")),
                    ("ownerId", P("string", "Who handles it (agent id), empty for nobody.")), ("nextOn", P("string", "yyyy-MM-dd.")),
                    ("waConsent", P("boolean", "They agreed on a call to get WhatsApp updates."))), false),

            // ── Health camps: disease data ──
            new("camp_disease_options", "Disease data options", "What the disease register accepts: the condition list, age bands, districts with their blocks and panchayats, recent camps (id, title, date, block) and the most rows one save takes.",
                "GET", "/api/v1/camps/disease/options", S(None), true),
            new("camp_disease_rows", "Disease data records", "The disease register as a table, newest first: date, disease, age group, gender, place, count, readings and the camp. No names are kept.",
                "GET", "/api/v1/camps/disease/rows", S(None, From, To,
                    ("block", P("string", "Only this block.")), ("campId", P("string", "Only rows linked to this camp.")),
                    ("disease", P("string", "Only this disease.")), Page, ("pageSize", P("integer", "10 to 200. Default 50."))), true),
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

            // ── Brand Studio: the week's posts, video scripts, broadcasts ──
            new("brand_weekly", "Brand Studio week", "The week's Brand Studio posts (two a week for every platform): the last few weeks and everything ahead, each with its platform texts, status, where it went up and what it brought (views, leads, patients who came), and a summary per week. Read it before writing new posts so nothing repeats.",
                "GET", "/api/v1/brand/weekly", S(None, ("weeks", P("integer", "How many past weeks to include, 1 to 52. Default 8."))), true),
            new("brand_weekly_save", "Write a Brand Studio post", "Creates (no id) or updates (with id) one of the week's posts: day and time (India), topic, the search it answers, the places it names, the card's headline and three short points (the card and 8-second animation are drawn from them), and each platform's own text. Write in simple words people in Seemanchal and north Bengal use; Hindi first, Hinglish, Bengali or Urdu where they fit. NMC rules: no best or top, no promises, no patient stories, no fees, no doctor photo. Saved as a draft unless submit is true, which sends it to the doctor for approval. Show the user the texts first.",
                "POST", "/api/v1/brand/weekly", S(new[] { "topic", "day" },
                    ("id", P("string", "The post's id, to update it. Leave out to create a new one.")),
                    ("day", P("string", "yyyy-MM-dd, India date it goes out.")), ("time", P("string", "HH:mm India time. Default 18:30.")),
                    ("topic", P("string", "What it is about.")), ("search", P("string", "The search it answers, as people type it.")),
                    ("areas", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "Towns and districts it names: Purnia, Kishanganj, Araria, Katihar, Uttar Dinajpur, Siliguri, Malda..." }),
                    ("lang", P("string", "The card's language.", "hi", "hinglish", "en", "bn", "ur")),
                    ("title", P("string", "The card's headline, up to 90 characters.")),
                    ("points", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "Three short points for the card, up to 80 characters each." }),
                    ("style", P("string", "The card's colours.", "light", "blue")),
                    ("pagePath", P("string", "Website page it is about, e.g. /services/kidney-stone-treatment-in-purnia.")),
                    ("channels", new JsonObject
                    {
                        ["type"] = "array",
                        ["description"] = "Each platform's text. Platforms: instagram, facebook, wachannel, wastatus (WhatsApp Status, on the card picture), whatsapp (broadcast), youtube (Short script), yttitle, ytdesc, yttags (YouTube title, description and tags), googleads, snapchat, sharechat, x, linkedin, substack, reddit, quora, practo, justdial, gbp.",
                        ["items"] = S(new[] { "platform", "text" }, ("platform", P("string", "Platform key.")), ("text", P("string", "The text for this platform.")), ("on", P("boolean", "false to keep it but not post it. Default true."))),
                    }),
                    ("submit", P("boolean", "true sends it to the doctor for approval."))),
                false, PathFrom: a => a["id"] is JsonNode id ? ("PUT", "/api/v1/brand/weekly/" + Uri.EscapeDataString(id.ToString())) : null),
            new("brand_weekly_step", "Move a Brand Studio post on", "submit sends a draft to the doctor; reopen takes an approved post back to draft (only before it is scheduled); skip sets it aside; schedule puts an approved post in Social → Publish for its day and time (the card must be on it: the This week tab adds it when someone presses Schedule). Approving is the doctor's: never approve.",
                "POST", "/api/v1/brand/weekly/{id}/{step}", S(new[] { "id", "step" }, Id("post"), ("step", P("string", "What to do.", "submit", "reopen", "skip", "schedule")),
                    ("at", P("string", "For schedule: ISO date and time, if not the post's own day and time."))), false),
            new("brand_weekly_mark", "Mark a Brand Studio post posted", "Marks one platform of an approved post as posted, with its link and the numbers from the app (views, likes, comments, shares). Can be called again later to update the numbers.",
                "POST", "/api/v1/brand/weekly/{id}/mark", S(new[] { "id", "platform" }, Id("post"), ("platform", P("string", "Platform key, e.g. instagram.")),
                    ("url", P("string", "The post's link.")), ("views", P("integer", "Views or reach.")), ("likes", P("integer", "Likes.")),
                    ("comments", P("integer", "Comments.")), ("shares", P("integer", "Shares.")), ("note", P("string", "Anything worth noting.")),
                    ("remove", P("boolean", "true takes the mark off."))), false),
            new("brand_similar", "Check for repeats", "Earlier Brand Studio posts and video scripts about the same thing as this text, so a new topic doesn't repeat one already done.",
                "POST", "/api/v1/brand/similar", S(new[] { "text" }, ("text", P("string", "The new topic and hook."))), true),
            new("brand_scripts", "Doctor video scripts", "Every one-minute video script for the doctor: topic, feeling, hook, script, close, on-screen words, caption, status, how long it runs, where the video went up and its views. Read it before writing so no topic or hook repeats.",
                "GET", "/api/v1/brand/scripts", S(None), true),
            new("brand_script_save", "Write a doctor video script", "Creates (no id) or updates (with id) a one-minute script the doctor speaks to camera: humble, warm, in the words of people in Seemanchal. About 120 to 140 spoken words in all. Hook (first 3 seconds), script, close (one clear next step, e.g. message on WhatsApp), on-screen words and the caption. No best or top, no promises, no patient stories, no fees. Saved as a draft unless submit is true. Show the user the script first.",
                "POST", "/api/v1/brand/scripts", S(new[] { "topic", "day" },
                    ("id", P("string", "The script's id, to update it. Leave out to create a new one.")),
                    ("day", P("string", "yyyy-MM-dd, the week's recording day.")), ("topic", P("string", "What it is about.")),
                    ("theme", P("string", "The feeling it carries.", "trust", "fear", "family", "dignity", "hope", "habit", "myth")),
                    ("lang", P("string", "Spoken language.", "hi", "hinglish", "en", "bn", "ur")),
                    ("hook", P("string", "The first 3 seconds.")), ("script", P("string", "What he says.")), ("close", P("string", "The last line and next step.")),
                    ("screen", P("string", "Words on screen and what to show while he speaks.")), ("caption", P("string", "The post caption.")),
                    ("tags", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "Hashtags without #." }),
                    ("submit", P("boolean", "true sends it to the doctor for approval."))),
                false, PathFrom: a => a["id"] is JsonNode id ? ("PUT", "/api/v1/brand/scripts/" + Uri.EscapeDataString(id.ToString())) : null),
            new("brand_script_step", "Move a video script on", "submit sends a draft to the doctor; reopen takes it back to draft; recorded marks that he has recorded it; skip sets it aside. Approving is the doctor's: never approve.",
                "POST", "/api/v1/brand/scripts/{id}/{step}", S(new[] { "id", "step" }, Id("script"), ("step", P("string", "What to do.", "submit", "reopen", "recorded", "skip"))), false),
            new("brand_script_mark", "Mark a video posted", "Marks the video posted on one platform with its link and numbers (views, likes, comments, shares). Call again later to update the numbers.",
                "POST", "/api/v1/brand/scripts/{id}/mark", S(new[] { "id", "platform" }, Id("script"),
                    ("platform", P("string", "Where it went up.", "instagram", "facebook", "youtube", "snapchat", "sharechat", "wachannel")),
                    ("url", P("string", "The video's link.")), ("views", P("integer", "Views.")), ("likes", P("integer", "Likes.")),
                    ("comments", P("integer", "Comments.")), ("shares", P("integer", "Shares.")), ("note", P("string", "Anything worth noting.")),
                    ("remove", P("boolean", "true takes the mark off."))), false),
            // ── Brand Studio videos (edited by Claude) ──
            new("video_list", "Brand Studio videos", "Clips the team uploaded and where each one is: uploading, written out (ready for an edit plan), rendering, review (versions to look at), waiting for the doctor, approved, scheduled, posted. Shows open change requests.",
                "GET", "/api/v1/brand/videos", S(None, ("status", P("string", "Only this status.", "ready", "review", "sent_back", "waiting", "approved", "scheduled", "posted", "failed"))), true),
            new("video_get", "Open a video", "One video: its sentences with times, the current edit plan, the captions the plan makes, every rendered version (shape, length, link to watch), change requests from the team or the doctor, posting texts and status.",
                "GET", "/api/v1/brand/videos/{id}", S(new[] { "id" }, Id("video")), true),
            new("video_transcript", "What is said in a video", "Every spoken word with its start and end in the raw clip (seconds), the sentences, and the pauses longer than 0.7 s. Read this before writing an edit plan: keep the clean takes, drop retakes, false starts, ums and long pauses.",
                "GET", "/api/v1/brand/videos/{id}/transcript", S(new[] { "id" }, Id("video")), true),
            new("video_plan_save", "Write a video's edit plan", "Saves the edit plan (a new plan version) and, with render true, makes the versions. The plan: keep (parts of the raw clip in playing order, [{from,to}] in seconds; cut ums, pauses over 0.5 s, retakes and false starts, start on a strong line); captions {on, style bold|box|yellow, position bottom|middle, maxWords 3-5, lines [] to write them by hand on the finished clock, fix {spoken: written} to correct spellings}; hook {text, seconds}: a short title for the first 2-3 s in the video's language; nameStrip {name, title, at, seconds}, e.g. \"डॉ. मो. तक़दीस नूरी\" and \"MCh यूरोलॉजिस्ट, पूर्णिया\"; ending {lines, seconds}: hospital name, OPD hours, how to book on WhatsApp; logo true; music {key from video_assets, volume 0.06-0.12} or leave out; shapes [9x16, 16x9, 1x1]; fit {shape: fill|blur}; focusX/focusY to keep the face in a crop; cleanVoice; notes (why you cut). Never add medicine names, doses, fees, 'best', promises or patient details. Keep upright 9x16 under 60 s for Reels and Shorts.",
                "PUT", "/api/v1/brand/videos/{id}/plan", S(new[] { "id", "plan" }, Id("video"),
                    ("plan", new JsonObject { ["type"] = "object", ["description"] = "The edit plan, as described above." }),
                    ("render", P("boolean", "true makes the versions straight after saving."))), false),
            new("video_render", "Make a video's versions", "Renders the current plan again (every shape in it). Takes about as long as the video for each shape; check with video_get.",
                "POST", "/api/v1/brand/videos/{id}/render", S(new[] { "id" }, Id("video")), false),
            new("video_feedback", "Note a change for a video", "Records a change request in plain words (from the team, or what the user asked) against a version, so it is tracked until a new version is made.",
                "POST", "/api/v1/brand/videos/{id}/feedback", S(new[] { "id", "text" }, Id("video"), ("text", P("string", "What to change.")), ("version", P("integer", "The version it is about."))), false),
            new("video_texts_save", "Write a video's posting text", "Each platform's text for when it goes out: youtube (title up to 100, description, tags), youtube_short (title with #Shorts, short description), instagram (caption with a few hashtags), facebook (caption). Hindi first for local reach. No best/top, promises, fees or patient stories; end with how to book on WhatsApp.",
                "PUT", "/api/v1/brand/videos/{id}/texts", S(new[] { "id", "texts" }, Id("video"),
                    ("texts", new JsonObject { ["type"] = "array", ["description"] = "[{platform, title, text, tags}]", ["items"] = new JsonObject { ["type"] = "object",
                        ["properties"] = new JsonObject { ["platform"] = new JsonObject { ["type"] = "string" }, ["title"] = new JsonObject { ["type"] = "string" }, ["text"] = new JsonObject { ["type"] = "string" },
                            ["tags"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } } } } })), false),
            new("video_submit", "Send a video to the doctor", "Sends one version to the doctor for approval (needs posting texts). Approving is the doctor's: never approve. Show the user the version first.",
                "POST", "/api/v1/brand/videos/{id}/submit", S(new[] { "id" }, Id("video"), ("version", P("integer", "The version to send; the newest if left out."))), false),
            new("video_schedule", "Schedule an approved video", "Sets when the approved version goes out and where (youtube, youtube_short, instagram, facebook); NexMarket posts it then. Only after the doctor approved, and only when the user asked for this time.",
                "POST", "/api/v1/brand/videos/{id}/schedule", S(new[] { "id", "platforms" }, Id("video"),
                    ("at", P("string", "When, ISO date-time with +05:30. Leave out for in 5 minutes.")),
                    ("platforms", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "youtube, youtube_short, instagram, facebook" })), false),
            new("video_assets", "Video logo and music", "Whether a logo and the mascot's picture are set, and the music tracks the team uploaded (key, name, mood, licence), to use in edit plans.",
                "GET", "/api/v1/brand/videos/assets", S(None), true),
            new("today", "What needs someone today", "The Today page: what is waiting right now across NexMarket (WhatsApp messages with no reply, patients coming today and tomorrow, new enquiries nobody contacted, videos and answers to check or approve, website pages to check or publish, unreplied Google reviews), most urgent first, with this week's enquiry numbers.",
                "GET", "/api/v1/today", S(None), true),
            new("memo_sample", "A starting mascot video", "Four starting scenes for the weekly mascot video on a topic (question, explain, remember, closing), to rewrite before memo_create.",
                "GET", "/api/v1/brand/videos/memo/sample", S(None, ("topic", P("string", "The week's topic, e.g. पानी, पथरी से बचाव."))), true),
            new("memo_create", "Start a mascot video", "Starts the week's animated mascot video (the hospital's mascot explains one simple health habit). No upload: the scenes are drawn. Plan: {topic, scenes, music {key from video_assets, volume 0.1-0.25}}. Each scene {kind question|explain|remember|closing, label, title, lines, bubble, say, seconds}: question = a short question title (up to 40 characters) with label like \"इस हफ़्ते\" and bubble (the mascot's speech bubble); explain = label and up to 4 short lines that pop in; remember = label \"याद रखिए\", the one-line title to remember and one line under it; closing = title \"अगले हफ़्ते फिर मिलेंगे!\" and the card lines (OPD, doctor, hospital, area, timing and phone; the last line shows highlighted). say = what the mascot says, short sentences shown in the bar at the bottom one after another. Cute, simple, friendly words in the language people use here (Hindi first); general awareness only: never diagnose, never name medicines, tests or doses, no fees, no 'best', no fear. Then video_render, video_texts_save and video_submit for Dr Noori's approval, as for any video.",
                "POST", "/api/v1/brand/videos/memo", S(new[] { "title" }, ("title", P("string", "The week's topic as a short title.")), ("lang", P("string", "hi, hinglish, bn, ur or en. Default hi.")),
                    ("plan", new JsonObject { ["type"] = "object", ["description"] = "The scenes, as described above. Leave out to start from the sample." })), false),
            new("memo_save", "Change a mascot video's scenes", "Saves a mascot video's scenes (the whole plan, as in memo_create) and, with render true, makes the new version (about 20 seconds of work for a 20-second video).",
                "PUT", "/api/v1/brand/videos/{id}/memo", S(new[] { "id", "plan" }, Id("video"),
                    ("plan", new JsonObject { ["type"] = "object", ["description"] = "The whole plan: topic, scenes, music." }),
                    ("render", P("boolean", "true makes the new version straight after saving."))), false),
            new("brand_asked", "What people asked", "What people wrote to the hospital on WhatsApp, Instagram and Messenger in the last days: people and messages per topic (questions and plain statements), against the period before, the words they used for each topic (pathri, pathar, stone...), the towns they named, how many came to the hospital, and the Question Bank's most asked questions. Read it before choosing the week's posts and video so they answer what people here are asking, in their own words.",
                "GET", "/api/v1/brand/asked", S(None, ("days", P("integer", "How many days back, 1 to 90. Default 7."))), true),
            new("brand_broadcasts", "Scheduled WhatsApp broadcasts", "WhatsApp broadcasts waiting to go out, and the ones sent in the last days with delivered, read, replies, leads and patients who came.",
                "GET", "/api/v1/brand/broadcasts", S(None, ("days", P("integer", "Days of sent broadcasts to include. Default 30."))), true),

            new("camp_disease_patterns", "Disease patterns", "The disease register added up: by disease, age group, gender, district, block, panchayat, camp and month. Counts only, never names. Use it with camp_disease_rows to analyse the camps' data.",
                "GET", "/api/v1/camps/disease/patterns", S(None, From, To, ("district", P("string", "Only this district.")), ("block", P("string", "Only this block.")),
                    ("disease", P("string", "Only this disease.")), ("sex", P("string", "M, F or O.")), ("ageBand", P("string", "0-5, 6-14, 15-29, 30-44, 45-59 or 60+.")),
                    ("campId", P("string", "Only this camp."))), true),
            new("camp_disease_reports", "Disease analyses", "The written analyses on Health camps → Disease data → Analysis, with their opportunities and where each stands. Read before writing a new one so it builds on the last.",
                "GET", "/api/v1/camps/disease/reports", S(None, ("archived", P("boolean", "true for put-away ones."))), true),
            new("camp_disease_report_save", "Write a disease analysis", "Creates (no id) or updates (with id) an analysis on Health camps → Disease data → Analysis: title, scope, period, the key figures, a 3–5 sentence summary, the full analysis in Markdown (# headings, - bullets, **bold**, | tables |), the opportunities it points to (each with the evidence from the data, the action, priority and effort) and the limits of the data. Counts and places only, never names or anyone's own case. Medical statements cautious; no diagnoses or promises.",
                "POST", "/api/v1/camps/disease/reports", S(new[] { "title", "summary", "body" },
                    ("id", P("string", "The analysis's id, to update it.")),
                    ("title", P("string", "Title.")), ("scope", P("string", "What it covers, in words.")),
                    ("from", P("string", "yyyy-MM-dd.")), ("to", P("string", "yyyy-MM-dd.")), ("campId", P("string", "The camp, if it is about one.")),
                    ("district", P("string", "The district, if it is about one.")), ("records", P("integer", "Rows it rests on.")), ("people", P("integer", "People it rests on.")),
                    ("summary", P("string", "3–5 sentences: what the data says and what to do first.")),
                    ("figures", new JsonObject { ["type"] = "array", ["description"] = "Up to 12 key figures.", ["items"] = S(new[] { "label", "value" }, ("label", P("string", "e.g. People seen.")), ("value", P("string", "e.g. 161.")), ("note", P("string", "Short note."))) }),
                    ("body", P("string", "The full analysis in Markdown.")),
                    ("opportunities", new JsonObject
                    {
                        ["type"] = "array", ["description"] = "The opportunities, most important first.",
                        ["items"] = S(new[] { "title", "evidence", "action" }, ("title", P("string", "Short name.")),
                            ("kind", P("string", "Kind.", "camp", "service", "screening", "content", "outreach", "partnership", "staffing", "research")),
                            ("evidence", P("string", "What in the data shows it: numbers, places, groups.")), ("action", P("string", "What to do, by whom, and how to know it worked.")),
                            ("priority", P("string", "Priority.", "high", "medium", "low")), ("effort", P("string", "Effort.", "small", "medium", "large")), ("owner", P("string", "Who owns it."))),
                    }),
                    ("limits", P("string", "What the data can't tell, and what to record next time.")),
                    ("status", P("string", "draft or final.", "draft", "final"))),
                false, PathFrom: a => a["id"] is JsonNode id ? ("PUT", "/api/v1/camps/disease/reports/" + Uri.EscapeDataString(id.ToString())) : null),
            new("camp_disease_opportunity", "Move a disease opportunity on", "Sets where one opportunity from an analysis stands (idea, planned, doing, done, dropped) and who owns it.",
                "POST", "/api/v1/camps/disease/reports/{id}/opportunities/{oppId}", S(new[] { "id", "oppId" }, Id("analysis"), ("oppId", P("string", "The opportunity's id.")),
                    ("status", P("string", "Where it stands.", "idea", "planned", "doing", "done", "dropped")), ("owner", P("string", "Who owns it."))), false),

            // ── Team ──
            new("work_board", "Work board", "The team's work board: cards by status, owner and due date. Give sprint to read only one sprint's cards (all of them, done ones too), which keeps the answer short.",
                "GET", "/api/v1/work", S(None, ("sprint", P("string", "current (the running sprint, else the next planned one), backlog, or a sprint's id from work_sprints."))), true),
            new("work_card_create", "Add a work card", "Adds a card to the team's work board: an epic, story, task or subtask, with owner, dates, story points, acceptance criteria, the sprint and the card it sits under. Agile: epics hold stories, stories hold tasks.",
                "POST", "/api/v1/work/cards", S(new[] { "title" }, ("title", P("string", "What needs doing.")), ("description", P("string", "Details.")),
                    ("status", P("string", "Column.", "idea", "todo", "doing", "review", "done")),
                    ("priority", P("string", "Priority.", "low", "normal", "high", "urgent")), ("dueDate", P("string", "yyyy-MM-dd.")), ("startDate", P("string", "yyyy-MM-dd.")),
                    ("assignees", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "User ids (agentId from work_board people), e.g. DMS-1001 for Talha Alam, admin for System Administrator." }),
                    ("type", P("string", "Issue type.", "epic", "feature", "story", "task", "bug", "subtask")),
                    ("parentId", P("string", "The epic, feature or story it sits under (card id).")),
                    ("sprintId", P("string", "The sprint it is in (id from work_sprints), or backlog to take it out of every sprint.")),
                    ("storyPoints", P("integer", "Story points (1, 2, 3, 5, 8, 13).")), ("estimate", P("string", "Time estimate, e.g. 2h, 1d.")),
                    ("acceptance", P("string", "Acceptance criteria: how the team knows it is done.")),
                    ("project", P("string", "Project name, to group cards.")), ("link", P("string", "A link for the card.")),
                    ("repeat", P("string", "Comes back by itself once done.", "none", "daily", "weekdays", "weekly", "monthly")),
                    ("labels", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "Labels." })), false, Body: a => BacklogSprint(a, "sprintId")),
            new("work_card_update", "Change a work card", "Changes a card's fields (only those given). To move it to another column use work_card_move.",
                "PUT", "/api/v1/work/cards/{id}", S(new[] { "id" }, Id("card"), ("title", P("string", "What needs doing.")), ("description", P("string", "Details.")),
                    ("priority", P("string", "Priority.", "low", "normal", "high", "urgent")), ("dueDate", P("string", "yyyy-MM-dd.")), ("startDate", P("string", "yyyy-MM-dd.")),
                    ("assignees", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "User ids (agentId from work_board people), e.g. DMS-1001 for Talha Alam, admin for System Administrator." }),
                    ("type", P("string", "Issue type.", "epic", "feature", "story", "task", "bug", "subtask")),
                    ("parentId", P("string", "The epic, feature or story it sits under (card id).")),
                    ("sprintId", P("string", "The sprint it is in (id from work_sprints), or backlog to take it out of every sprint.")),
                    ("storyPoints", P("integer", "Story points (1, 2, 3, 5, 8, 13).")), ("estimate", P("string", "Time estimate, e.g. 2h, 1d.")),
                    ("acceptance", P("string", "Acceptance criteria: how the team knows it is done.")),
                    ("project", P("string", "Project name, to group cards.")), ("link", P("string", "A link for the card.")),
                    ("repeat", P("string", "Comes back by itself once done.", "none", "daily", "weekdays", "weekly", "monthly")),
                    ("labels", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "Labels." })), false, Body: a => BacklogSprint(a, "sprintId")),
            new("work_card_get", "Read a work card", "One card with its comments, checklist and sub-cards.",
                "GET", "/api/v1/work/cards/{id}", S(new[] { "id" }, Id("card")), true),
            new("work_card_move", "Move a work card", "Moves a card to another column: idea, todo, doing, review (Check) or done.",
                "POST", "/api/v1/work/cards/{id}/move", S(new[] { "id", "status" }, Id("card"), ("status", P("string", "Column.", "idea", "todo", "doing", "review", "done"))), false),
            new("work_card_comment", "Comment on a work card", "Adds a comment to a card (progress notes, blockers, links).",
                "POST", "/api/v1/work/cards/{id}/comments", S(new[] { "id", "text" }, Id("card"), ("text", P("string", "The comment."))), false),
            new("work_sprints", "Sprints", "Every open sprint and the last closed ones, with how far each has got, late (a sprint not started on its day or running past its end), the team's velocity (completed points, average of the last three sprints) and how full each open sprint is against it.",
                "GET", "/api/v1/work/sprints", S(None), true),
            new("work_sprint_create", "Plan a sprint", "Makes a sprint (two weeks after the last one unless dates are given). Put cards in it with work_card_update sprintId, then start it.",
                "POST", "/api/v1/work/sprints", S(None, ("name", P("string", "Name, e.g. Sprint 1: Brand Studio live.")), ("goal", P("string", "The sprint goal in one or two sentences.")),
                    ("startDate", P("string", "yyyy-MM-dd.")), ("endDate", P("string", "yyyy-MM-dd."))), false),
            new("work_sprint_start", "Start a sprint", "Starts a sprint on its start day: only one runs at a time; what is in it now is what the team commits to. The answer carries a warning when it holds clearly more points than the team's velocity.",
                "POST", "/api/v1/work/sprints/{id}/start", S(new[] { "id" }, Id("sprint")), false),
            new("work_sprint_complete", "Complete a sprint", "Closes a sprint at its end: done issues stay in it and count as its completed points (the team's velocity); unfinished ones move to moveTo, another sprint that hasn't started, or back to the backlog. Also closes a sprint nobody started once its start day has passed, so its work still counts. Do it at the sprint review, after showing the user what is done and what moves.",
                "POST", "/api/v1/work/sprints/{id}/complete", S(new[] { "id" }, Id("sprint"),
                    ("moveTo", P("string", "Where unfinished issues go: a planned sprint's id, or backlog (the default)."))), false,
                Body: a => { if (a["moveTo"] is JsonNode n && n.ToString().Trim() is var v && (v == "" || v.Equals("backlog", StringComparison.OrdinalIgnoreCase))) a.Remove("moveTo"); return a; }),
            new("work_sprint_report", "Sprint report", "How a sprint is going or went: committed and done points, what is left, by person.",
                "GET", "/api/v1/work/sprints/{id}/report", S(new[] { "id" }, Id("sprint")), true),
            new("work_docs", "Team plans and documents", "Plans and documents on the Team board (titles, previews, the card each plans).",
                "GET", "/api/v1/work/docs", S(None, ("q", P("string", "Search.")), ("kind", P("string", "plan, doc or notes.")), ("card", P("string", "Only those linked to this card id."))), true),
            new("work_doc", "Read a team plan", "One plan or document with its full content.",
                "GET", "/api/v1/work/docs/{id}", S(new[] { "id" }, Id("document")), true),
            new("work_doc_save", "Write a team plan", "Creates (no id) or replaces (with id and version) a plan or document on the Team board, written in Markdown: # headings, - bullets, 1. numbered, - [ ] tasks, **bold**, | tables |. Every save keeps the version before it.",
                "POST", "/api/v1/work/docs", S(new[] { "title", "markdown" },
                    ("id", P("string", "The document's id, to replace its content.")), ("version", P("integer", "The version you read (from work_doc), so nobody's newer save is overwritten.")),
                    ("title", P("string", "Title.")), ("markdown", P("string", "The content in Markdown.")),
                    ("kind", P("string", "Kind.", "plan", "doc", "notes")), ("project", P("string", "Project name.")), ("cardId", P("string", "The card it plans."))),
                false, Body: a =>
                {
                    var md = a["markdown"]?.ToString() ?? "";
                    a.Remove("markdown");
                    a["content"] = Markdown.ToDoc(md);
                    a["text"] = md;
                    return a;
                }, PathFrom: a => a["id"] is JsonNode id ? ("PUT", "/api/v1/work/docs/" + Uri.EscapeDataString(id.ToString())) : null),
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

        /// <summary>Lets Claude say "backlog" (or leave it empty) for a card's sprint; the API takes the empty id for that.</summary>
        private static JsonNode BacklogSprint(JsonObject a, string field)
        {
            if (a[field] is JsonNode n && n.ToString().Trim() is var v && (v == "" || v.Equals("backlog", StringComparison.OrdinalIgnoreCase)))
                a[field] = Guid.Empty.ToString();
            return a;
        }

        /// <summary>The HTTP call for a tool: the path with its {names} filled in, query for reads, JSON body for the rest.</summary>
        public static (string Method, string PathAndQuery, string? Body, string? Error) Build(McpTool t, JsonObject? args)
        {
            var a = (JsonObject?)args?.DeepClone() ?? new JsonObject();
            var path = t.Path;
            // Save tools create with POST, or update with PUT when given an id.
            if (t.PathFrom?.Invoke(a) is { } alt)
            {
                a.Remove("id");
                return (alt.Method, alt.Path, (t.Body?.Invoke(a) ?? a).ToJsonString(), null);
            }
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
            var (ok, text, _) = await CallWithMediaAsync(tool, args, bearer, ct);
            return (ok, text);
        }

        /// <summary>
        /// Like <see cref="CallAsync"/>, and when the answer carries pictures or files for Claude to read (mcpImages,
        /// mcpFiles: a patient's report), they come back as MCP content blocks instead of being cut off as text.
        /// </summary>
        public async Task<(bool Ok, string Text, JsonArray? Media)> CallWithMediaAsync(McpTool tool, JsonObject? args, string bearer, CancellationToken ct)
        {
            var (method, pathAndQuery, body, error) = McpCatalog.Build(tool, args);
            if (error != null) return (false, error, null);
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
                return (false, "NexMarket didn't answer: " + ex.Message, null);
            }
            using (res)
            {
                var text = await res.Content.ReadAsStringAsync(ct);
                if (!res.IsSuccessStatusCode) return (false, ErrorText((int)res.StatusCode, text), null);
                var media = TakeMedia(ref text);
                return (true, Shorten(Pretty(text)), media);
            }
        }

        /// <summary>Takes mcpImages / mcpFiles out of a JSON answer and turns them into MCP image and resource blocks.</summary>
        private static JsonArray? TakeMedia(ref string text)
        {
            if (!text.Contains("\"mcpImages\"") && !text.Contains("\"mcpFiles\"")) return null;
            JsonObject? o;
            try { o = JsonNode.Parse(text) as JsonObject; } catch (JsonException) { return null; }
            if (o == null) return null;
            var blocks = new JsonArray();
            if (o["mcpImages"] is JsonArray imgs)
                foreach (var i in imgs.OfType<JsonObject>())
                    blocks.Add(new JsonObject { ["type"] = "image", ["data"] = i["data"]?.GetValue<string>(), ["mimeType"] = i["mime"]?.GetValue<string>() ?? "image/jpeg" });
            if (o["mcpFiles"] is JsonArray fls)
                foreach (var f in fls.OfType<JsonObject>())
                    blocks.Add(new JsonObject
                    {
                        ["type"] = "resource",
                        ["resource"] = new JsonObject
                        {
                            ["uri"] = "nexmarket://report/" + Uri.EscapeDataString(f["name"]?.GetValue<string>() ?? "report"),
                            ["mimeType"] = f["mime"]?.GetValue<string>() ?? "application/pdf",
                            ["blob"] = f["data"]?.GetValue<string>(),
                        },
                    });
            o.Remove("mcpImages"); o.Remove("mcpFiles");
            text = o.ToJsonString();
            return blocks.Count > 0 ? blocks : null;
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
