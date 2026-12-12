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

        public sealed record BrandDraft(string Title, string Body, Dictionary<string, string> Channels);

        /// <summary>
        /// A first answer to one question: a title for his website, the answer in 3 to 5 short paragraphs, and a version for
        /// each channel asked for (LinkedIn for doctors, Facebook in Hindi and English, Instagram as 4 short cards, and so on).
        /// </summary>
        public async Task<BrandDraft> BrandDraftAsync(string who, string question, IEnumerable<string> otherWordings, string doctor, IReadOnlyList<string> channels, string? notes, CancellationToken ct)
        {
            SpendWebsite(who);
            var red = await RedactorAsync(ct);
            var chanProps = new JsonObject();
            foreach (var c in channels) chanProps[c] = Str();
            var schema = Schema(Obj(("title", Str()), ("body", Str()), ("channels", Schema(chanProps, channels.ToArray()))), "title", "body", "channels");
            var guide = string.Join("\n", channels.Select(c => c switch
            {
                "linkedin" => "linkedin: English, for other doctors and educated readers, 80 to 150 words, starts with the question patients ask, no hashtags beyond two.",
                "facebook" => "facebook: Hindi (Devanagari) first, then two lines of English, 60 to 120 words in all.",
                "instagram" => "instagram: 4 short cards for a carousel, one per line as 'Card 1: …', each under 12 words, in simple Hinglish.",
                "gbp" => "gbp: a Google Business Profile update in English, under 250 characters, no phone numbers.",
                "quora" => "quora: English, 150 to 300 words, starts 'Urologist here.', answers the question fully and plainly.",
                "reddit" => "reddit: English, 80 to 180 words, starts 'Urologist here.', helpful and modest, no link, no promotion.",
                "substack" => "substack: English, one section of a monthly newsletter, 120 to 220 words, with a short heading line first.",
                "youtube" => "youtube: a 40 to 50 second script in simple spoken Hindi (Devanagari) for him to say to camera, starting with the question.",
                _ => $"{c}: a short version for this channel.",
            }));
            var others = string.Join("\n", otherWordings.Take(5).Select(o => "- " + red.Hide(o)));
            var user = $"Question: {red.Hide(question)}" + (others.Length > 0 ? $"\nOther ways people asked it:\n{others}" : "") +
                $"\nThe doctor: {doctor}" + (string.IsNullOrWhiteSpace(notes) ? "" : $"\nPoints he wants made: {red.Hide(notes)}") +
                $"\n\nWrite:\n- title: for his website, under 70 characters, says what the reader learns.\n- body: the answer in English, 3 to 5 short paragraphs separated by a blank line, 150 to 300 words.\n- channels:\n{guide}";
            var json = await AskJsonAsync(who, BrandVoice, user, "brand_answer", schema, fast: false, ct, temperature: 0.4);
            var chans = new Dictionary<string, string>();
            if (json["channels"] is JsonObject co)
                foreach (var c in channels) chans[c] = red.Restore(co[c]?.ToString()?.Trim() ?? "");
            return new BrandDraft(red.Restore(json["title"]?.ToString()?.Trim() ?? ""), red.Restore(json["body"]?.ToString()?.Trim() ?? ""), chans);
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
