using System.Text.Json.Nodes;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// Brand Studio writing help. Only the question and the public answer go to the AI, never a patient. What comes back is
    /// a draft, labelled as AI help, that the doctor reads and approves before anything goes out in his name.
    /// </summary>
    public partial class ChatAiService
    {
        private const string BrandVoice =
            "You help a urologist in Purnia, Bihar, India answer the questions patients ask, in his own calm, plain voice. The NMC (India) advertising " +
            "guidelines apply: never say best, top, number one, leading or famous; never promise a cure, a result or that something is painless or " +
            "risk-free; never compare with other doctors or hospitals; never mention or invent a patient or a story; no prices or offers; no medicine " +
            "doses; no statistics, studies or numbers unless they are general and widely accepted (like 'stones under about 5 mm often pass'); never " +
            "invent a source. Always say when to see a doctor the same day. Write for a worried patient or family member: short sentences, everyday words.";

        public sealed record BrandDraft(string Title, string Body, Dictionary<string, string> Channels, List<string> Missed);

        private static string ChannelGuide(string c) => c switch
        {
            "linkedin" => "linkedin: English, for other doctors and educated readers, 80 to 150 words, starts with the question patients ask, no hashtags beyond two.",
            "facebook" => "facebook: Hindi (Devanagari) first, then two lines of English, 60 to 120 words in all.",
            "instagram" => "instagram: 4 short cards for a carousel, one per line as 'Card 1: …', each under 12 words, in simple Hinglish.",
            "gbp" => "gbp: a Google Business Profile update in English, under 250 characters, no phone numbers.",
            "quora" => "quora: English, 150 to 300 words, starts 'Urologist here.', answers the question fully and plainly.",
            "reddit" => "reddit: English, 80 to 180 words, starts 'Urologist here.', helpful and modest, no link, no promotion.",
            "substack" => "substack: English, one section of a monthly newsletter, 120 to 220 words, with a short heading line first.",
            "youtube" => "youtube: a 40 to 50 second script in simple spoken Hindi (Devanagari) for him to say to camera, starting with the question.",
            "wachannel" => "wachannel: a post for his WhatsApp Channel in simple Hindi (Devanagari), 60 to 120 words, warm, ends with one line on when to see a doctor.",
            "wastatus" => "wastatus: a WhatsApp Status line in simple Hindi (Devanagari), one or two short lines under 140 characters, that goes on the card picture; no links, no phone numbers.",
            "yttitle" => "yttitle: a YouTube title in Hinglish or Hindi, under 70 characters, the question people search first, then the place (e.g. Purnia); no best, no clickbait.",
            "ytdesc" => "ytdesc: a YouTube description: two short paragraphs in simple Hindi (Devanagari) then two lines of English, what the video explains and when to see a doctor, then the hospital's name and town; no phone numbers, no prices, no promises.",
            "yttags" => "yttags: 8 to 12 YouTube tags, comma separated, the words people type (Hindi, Hinglish and English), including the town.",
            "whatsapp" => "whatsapp: a WhatsApp broadcast message in simple Hindi (Devanagari), under 90 words, starts 'नमस्ते,', no links, no phone numbers.",
            "googleads" => "googleads: a Google search ad in English, written as five lines exactly: 'Headline 1: …', 'Headline 2: …', 'Headline 3: …' (each under 30 characters), " +
                "'Description 1: …', 'Description 2: …' (each under 90 characters). Factual: no best, no promises, no prices.",
            "snapchat" => "snapchat: a Snapchat Story caption in simple Hinglish, one or two short lines, under 200 characters.",
            "sharechat" => "sharechat: a ShareChat post in simple Hindi (Devanagari), 40 to 90 words, friendly.",
            "practo" => "practo: for his Practo profile's health posts and patient questions, in plain English, 100 to 200 words, answers the question directly first, then when to see a doctor.",
            "justdial" => "justdial: an update for the hospital's Justdial listing, two lines of English then the same in simple Hindi (Devanagari), under 500 characters, no phone numbers.",
            "x" => "x: a post for X (Twitter) in English, under 230 characters (a link is added after it), at most one hashtag.",
            _ => $"{c}: a short version for this channel.",
        };

        /// <summary>
        /// A first answer to one question: a title for his website and the answer in 3 to 5 short paragraphs (unless
        /// <paramref name="keep"/> gives the ones already written), then a version for each channel asked for, a few channels
        /// per request so no single answer from the AI is too long. A channel the AI couldn't write is listed in Missed; only
        /// a failed title and answer fails the whole draft.
        /// </summary>
        public async Task<BrandDraft> BrandDraftAsync(string who, string question, IEnumerable<string> otherWordings, string doctor, IReadOnlyList<string> channels,
            string? notes, (string Title, string Body)? keep, CancellationToken ct)
        {
            var red = await RedactorAsync(ct);
            var others = string.Join("\n", otherWordings.Take(5).Select(o => "- " + red.Hide(o)));
            var ask = $"Question: {red.Hide(question)}" + (others.Length > 0 ? $"\nOther ways people asked it:\n{others}" : "") +
                $"\nThe doctor: {doctor}" + (string.IsNullOrWhiteSpace(notes) ? "" : $"\nPoints he wants made: {red.Hide(notes)}");

            string title, body;
            if (keep is { } k) { title = k.Title; body = k.Body; }
            else
            {
                SpendWebsite(who);
                var schema = Schema(Obj(("title", Str()), ("body", Str())), "title", "body");
                var json = await AskJsonAsync(who, BrandVoice, ask + "\n\nWrite:\n- title: for his website, under 70 characters, says what the reader learns.\n" +
                    "- body: the answer in English, 3 to 5 short paragraphs separated by a blank line, 150 to 300 words.", "brand_answer", schema, fast: false, ct, temperature: 0.4);
                title = red.Restore(json["title"]?.ToString()?.Trim() ?? "");
                body = red.Restore(json["body"]?.ToString()?.Trim() ?? "");
                if (body.Length < 40) throw new ChatAiException(502, "The AI's answer came back empty. Try again.");
            }

            var chans = new Dictionary<string, string>();
            var missed = new List<string>();
            ChatAiException? first = null;
            foreach (var batch in channels.Chunk(4))
            {
                try
                {
                    SpendWebsite(who);
                    var props = new JsonObject();
                    foreach (var c in batch) props[c] = Str();
                    var schema = Schema(props, batch);
                    var user = ask + $"\n\nHis answer, which every version must agree with (add no new claims):\n{red.Hide(body)}\n\nWrite a version for each channel:\n" +
                        string.Join("\n", batch.Select(ChannelGuide));
                    var json = await AskJsonAsync(who, BrandVoice, user, "brand_channels", schema, fast: false, ct, temperature: 0.4);
                    foreach (var c in batch)
                    {
                        var t = red.Restore(json[c]?.ToString()?.Trim() ?? "");
                        if (t.Length > 0) chans[c] = t; else missed.Add(c);
                    }
                }
                catch (ChatAiException ex) { first ??= ex; missed.AddRange(batch); }
            }
            // With the answer already written, nothing written at all means the AI is down: say why instead of an empty result.
            if (keep != null && chans.Count == 0 && first != null) throw first;
            return new BrandDraft(title, body, chans, missed);
        }

        public sealed record GPostDraft(string Title, List<string> Points, string Text);

        /// <summary>
        /// A post for the doctor's Google Business Profile: the card's headline and three short points, and the post text,
        /// in Hindi (Devanagari), Hinglish or English. Only the topic and search phrase go to the AI.
        /// </summary>
        public async Task<GPostDraft> GooglePostDraftAsync(string who, string topic, string search, string lang, string doctor, CancellationToken ct)
        {
            SpendWebsite(who);
            var language = lang switch
            {
                "hi" => "simple Hindi in Devanagari script",
                "en" => "simple English",
                _ => "simple Hinglish (Hindi in Roman letters, as people type on WhatsApp)",
            };
            var schema = Schema(Obj(("title", Str()), ("points", Arr(Str(), 3)), ("text", Str())), "title", "points", "text");
            var user = $"Topic: {topic}\nSearch it should answer on Google: {search}\nThe doctor: {doctor}\nLanguage: {language}\n\nWrite a Google Business Profile post:\n" +
                "- title: the card headline, under 45 characters, a question or a plain statement.\n" +
                "- points: exactly 3 short points for the card, each under 40 characters, in the same language.\n" +
                "- text: the post, 350 to 700 characters, in the same language. The first sentence answers the question, because Google shows only the start. " +
                "Use the place name Purnia once, naturally. Say when to see a doctor the same day. No phone numbers, no links, no hashtags, no emoji, " +
                "no medicine names. End with a new line: '– " + doctor.Split(',')[0].Trim() + ", MCh Urologist, Purnia'.";
            var json = await AskJsonAsync(who, BrandVoice, user, "google_post", schema, fast: false, ct, temperature: 0.4);
            var title = json["title"]?.ToString()?.Trim() ?? "";
            var points = (json["points"] as JsonArray)?.Select(x => x?.ToString()?.Trim() ?? "").Where(x => x.Length > 0).Take(3).ToList() ?? new();
            var text = json["text"]?.ToString()?.Trim() ?? "";
            if (title.Length == 0 || text.Length < 80 || points.Count < 2) throw new ChatAiException(502, "The AI's post came back incomplete. Try again.");
            if (title.Length > 70) title = title[..70];
            return new GPostDraft(title, points.Select(x => x.Length > 60 ? x[..60] : x).ToList(), text);
        }

        /// <summary>The answer in Hindi, Bengali or Urdu, keeping its meaning exactly; for the doctor to check.</summary>
        public async Task<string> BrandTranslateAsync(string who, string body, string language, CancellationToken ct)
        {
            SpendWebsite(who);
            var lang = language switch { "bn" => "Bengali (Bangla script)", "ur" => "Urdu (Nastaliq script)", _ => "Hindi (Devanagari script)" };
            var schema = Schema(Obj(("text", Str())), "text");
            var json = await AskJsonAsync(who, $"Translate this doctor's answer for patients into simple, everyday {lang} as spoken in Seemanchal, Bihar, not formal or " +
                "literary language. Keep the meaning exactly: add nothing, leave nothing out, no new medical claims. Keep paragraphs, separated by a blank line. " +
                "Common English medical words people use (stone, ultrasound, operation, urine test) may stay in English, written in the target script.",
                body.Length > 8000 ? body[..8000] : body, "brand_translate", schema, fast: false, ct, temperature: 0.2);
            return json["text"]?.ToString()?.Trim() ?? "";
        }
    }
}
