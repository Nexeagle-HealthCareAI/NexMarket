using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    // ───────────────────────────── The edit plan ─────────────────────────────

    /// <summary>A part of the raw clip to keep, in seconds from its start.</summary>
    public sealed class VideoCut
    {
        public double From { get; set; }
        public double To { get; set; }
    }

    /// <summary>One caption, on the finished video's own clock.</summary>
    public sealed class VideoLine
    {
        public double From { get; set; }
        public double To { get; set; }
        public string Text { get; set; } = "";
    }

    public sealed class VideoCaptions
    {
        public bool On { get; set; } = true;
        /// <summary>bold (white, thick black edge) | box (white on a dark band) | yellow</summary>
        public string Style { get; set; } = "bold";
        /// <summary>bottom | middle</summary>
        public string Position { get; set; } = "bottom";
        /// <summary>Words per caption when they are made from the spoken words (2–7).</summary>
        public int MaxWords { get; set; } = 4;
        /// <summary>Captions written out by hand, on the finished video's clock. Empty: made from the spoken words.</summary>
        public List<VideoLine> Lines { get; set; } = new();
        /// <summary>Spoken words to write differently in the captions ("pathri" → "पथरी"), applied to the made captions.</summary>
        public Dictionary<string, string> Fix { get; set; } = new();
    }

    public sealed class VideoHook
    {
        public string Text { get; set; } = "";
        public double Seconds { get; set; } = 3;
    }

    public sealed class VideoNameStrip
    {
        public string Name { get; set; } = "";
        public string Title { get; set; } = "";
        public double At { get; set; } = 1.5;
        public double Seconds { get; set; } = 4;
    }

    public sealed class VideoEnding
    {
        public List<string> Lines { get; set; } = new();
        public double Seconds { get; set; } = 3.5;
    }

    public sealed class VideoMusic
    {
        /// <summary>A music file from Brand Studio's music list (its storage key). Null: no music.</summary>
        public string? Key { get; set; }
        /// <summary>Music loudness under the voice, 0.02–0.4.</summary>
        public double Volume { get; set; } = 0.10;
    }

    /// <summary>
    /// How to turn the raw clip into the finished video: which parts to keep and in what order, the captions, a title in
    /// the first seconds, the doctor's name strip, the closing card, the logo, music, and the shapes to make. Claude
    /// writes it through the connector from the written-out words; a person can change it in Brand Studio.
    /// </summary>
    public sealed class VideoPlan
    {
        public List<VideoCut> Keep { get; set; } = new();
        public VideoCaptions Captions { get; set; } = new();
        public VideoHook? Hook { get; set; }
        public VideoNameStrip? NameStrip { get; set; }
        public VideoEnding? Ending { get; set; }
        public bool Logo { get; set; } = true;
        public VideoMusic? Music { get; set; }
        /// <summary>9x16 (Reels, Shorts, Status), 16x9 (YouTube), 1x1 (Facebook feed).</summary>
        public List<string> Shapes { get; set; } = new() { "9x16", "16x9" };
        /// <summary>Per shape: fill (crop to fill the frame) or blur (whole picture on a blurred copy of itself).</summary>
        public Dictionary<string, string> Fit { get; set; } = new();
        /// <summary>Where to keep in the frame when cropping sideways: 0 left, 0.5 middle, 1 right.</summary>
        public double FocusX { get; set; } = 0.5;
        /// <summary>Where to keep in the frame when cropping up and down: 0 top, 0.5 middle, 1 bottom.</summary>
        public double FocusY { get; set; } = 0.4;
        /// <summary>Sound: make the voice clearer (cut low rumble, gentle noise reduction).</summary>
        public bool CleanVoice { get; set; } = true;
        /// <summary>Why the cuts were made, for the team (not shown in the video).</summary>
        public string? Notes { get; set; }
    }

    /// <summary>One finished file: a shape of one render.</summary>
    public sealed class VideoVersion
    {
        public int N { get; set; }
        public int PlanVersion { get; set; }
        public string Shape { get; set; } = "";
        public string Key { get; set; } = "";
        public string? PosterKey { get; set; }
        public double Seconds { get; set; }
        public long Bytes { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public DateTime At { get; set; } = DateTime.UtcNow;
    }

    public sealed class VideoFeedback
    {
        public string By { get; set; } = "";
        public string? ByName { get; set; }
        public DateTime At { get; set; } = DateTime.UtcNow;
        public string Text { get; set; } = "";
        /// <summary>The version it was about.</summary>
        public int? Version { get; set; }
        public bool Done { get; set; }
    }

    /// <summary>A spoken word with its time in the raw clip.</summary>
    public sealed record SpokenWord(string Text, double From, double To);

    public static class VideoStudio
    {
        public const long MaxBytes = 1_500L * 1024 * 1024;
        public const int ChunkBytes = 4 * 1024 * 1024;
        public const double MaxSeconds = 20 * 60;
        public static readonly string[] VideoExt = { ".mp4", ".mov", ".m4v", ".3gp", ".mkv", ".webm" };
        public static readonly string[] AllShapes = { "9x16", "16x9", "1x1" };
        public static readonly string[] Langs = { "hi", "hinglish", "en", "bn", "ur" };

        public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };

        public static (int W, int H) Size(string shape) => shape switch
        {
            "16x9" => (1920, 1080),
            "1x1" => (1080, 1080),
            _ => (1080, 1920),
        };

        public static string ShapeLabel(string shape) => shape switch
        {
            "16x9" => "YouTube (wide)",
            "1x1" => "Square (Facebook feed)",
            _ => "Upright (Reels, Shorts, Status)",
        };

        public static List<VideoVersion> Versions(BrandVideo v) =>
            string.IsNullOrEmpty(v.VersionsJson) ? new() : JsonSerializer.Deserialize<List<VideoVersion>>(v.VersionsJson, Json) ?? new();

        public static List<VideoFeedback> Feedback(BrandVideo v) =>
            string.IsNullOrEmpty(v.FeedbackJson) ? new() : JsonSerializer.Deserialize<List<VideoFeedback>>(v.FeedbackJson, Json) ?? new();

        public static VideoPlan? Plan(BrandVideo v) =>
            v.Kind == "memo" || string.IsNullOrEmpty(v.PlanJson) ? null : JsonSerializer.Deserialize<VideoPlan>(v.PlanJson, Json);

        /// <summary>The scenes of a Memo video (Kind "memo"); null for a filmed clip.</summary>
        public static MemoPlan? Memo(BrandVideo v) =>
            v.Kind != "memo" || string.IsNullOrEmpty(v.PlanJson) ? null : JsonSerializer.Deserialize<MemoPlan>(v.PlanJson, Json);

        /// <summary>The spoken words with their times, from Whisper's answer; sentences when it gave no words.</summary>
        public static List<SpokenWord> Words(string? transcriptJson)
        {
            var list = new List<SpokenWord>();
            if (string.IsNullOrWhiteSpace(transcriptJson)) return list;
            JsonNode? root;
            try { root = JsonNode.Parse(transcriptJson); } catch (JsonException) { return list; }
            if (root?["words"] is JsonArray words && words.Count > 0)
            {
                foreach (var w in words)
                {
                    var t = w?["word"]?.GetValue<string>()?.Trim();
                    if (string.IsNullOrEmpty(t)) continue;
                    list.Add(new SpokenWord(t, D(w!["start"]), D(w!["end"])));
                }
                return list;
            }
            if (root?["segments"] is JsonArray segs)
                foreach (var s in segs)
                {
                    var text = s?["text"]?.GetValue<string>()?.Trim() ?? "";
                    var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 0) continue;
                    double a = D(s!["start"]), b = D(s!["end"]), step = (b - a) / parts.Length;
                    for (var i = 0; i < parts.Length; i++) list.Add(new SpokenWord(parts[i], a + i * step, a + (i + 1) * step));
                }
            return list;
        }

        private static double D(JsonNode? n) => n == null ? 0 : n.GetValueKind() == JsonValueKind.Number ? n.GetValue<double>() : 0;

        /// <summary>The sentences with their times, for reading the clip and choosing cuts.</summary>
        public static List<VideoLine> Sentences(string? transcriptJson)
        {
            var list = new List<VideoLine>();
            if (string.IsNullOrWhiteSpace(transcriptJson)) return list;
            try
            {
                if (JsonNode.Parse(transcriptJson)?["segments"] is JsonArray segs)
                    foreach (var s in segs)
                    {
                        var text = s?["text"]?.GetValue<string>()?.Trim() ?? "";
                        if (text.Length > 0) list.Add(new VideoLine { From = Math.Round(D(s!["start"]), 2), To = Math.Round(D(s!["end"]), 2), Text = text });
                    }
            }
            catch (JsonException) { }
            return list;
        }

        /// <summary>
        /// Checks and tidies a plan against the clip: cuts inside the clip, in order of playing, at least 0.3 s each;
        /// shapes known; numbers within sense. Returns the problems a person would need to fix, if any.
        /// </summary>
        public static List<string> Tidy(VideoPlan p, double clipSeconds)
        {
            var problems = new List<string>();
            var keep = new List<VideoCut>();
            foreach (var c in p.Keep)
            {
                var a = Math.Max(0, Math.Round(c.From, 3));
                var b = Math.Min(clipSeconds > 0 ? clipSeconds : double.MaxValue, Math.Round(c.To, 3));
                if (b - a < 0.3) { problems.Add($"The part {c.From:0.0}–{c.To:0.0} s is too short or outside the clip."); continue; }
                keep.Add(new VideoCut { From = a, To = b });
            }
            if (p.Keep.Count == 0 && clipSeconds > 0) keep.Add(new VideoCut { From = 0, To = Math.Round(clipSeconds, 3) });
            p.Keep = keep;
            if (keep.Count == 0) problems.Add("Keep at least one part of the clip.");
            if (keep.Count > 60) problems.Add("Keep at most 60 parts.");
            var total = keep.Sum(k => k.To - k.From);
            if (total > 15 * 60) problems.Add("The finished video would be over 15 minutes.");

            p.Shapes = p.Shapes.Select(s => s.Trim().ToLowerInvariant().Replace(':', 'x')).Where(s => AllShapes.Contains(s)).Distinct().ToList();
            if (p.Shapes.Count == 0) p.Shapes = new() { "9x16" };
            p.Captions.MaxWords = Math.Clamp(p.Captions.MaxWords, 2, 7);
            if (p.Captions.Style is not ("bold" or "box" or "yellow")) p.Captions.Style = "bold";
            if (p.Captions.Position is not ("bottom" or "middle")) p.Captions.Position = "bottom";
            p.Captions.Lines = p.Captions.Lines.Where(l => l.To > l.From && !string.IsNullOrWhiteSpace(l.Text)).OrderBy(l => l.From).ToList();
            if (p.Hook != null) { p.Hook.Text = p.Hook.Text.Trim(); p.Hook.Seconds = Math.Clamp(p.Hook.Seconds, 1, 8); if (p.Hook.Text.Length == 0) p.Hook = null; else if (p.Hook.Text.Length > 90) problems.Add("Keep the opening title under 90 letters."); }
            if (p.NameStrip != null) { p.NameStrip.Seconds = Math.Clamp(p.NameStrip.Seconds, 1, 10); p.NameStrip.At = Math.Max(0, p.NameStrip.At); if (p.NameStrip.Name.Trim().Length == 0) p.NameStrip = null; }
            if (p.Ending != null) { p.Ending.Lines = p.Ending.Lines.Select(l => l.Trim()).Where(l => l.Length > 0).Take(4).ToList(); p.Ending.Seconds = Math.Clamp(p.Ending.Seconds, 2, 8); if (p.Ending.Lines.Count == 0) p.Ending = null; }
            if (p.Music != null) { p.Music.Volume = Math.Clamp(p.Music.Volume, 0.02, 0.4); if (string.IsNullOrWhiteSpace(p.Music.Key)) p.Music = null; }
            p.FocusX = Math.Clamp(p.FocusX, 0, 1);
            p.FocusY = Math.Clamp(p.FocusY, 0, 1);
            var fit = new Dictionary<string, string>();
            foreach (var (k, val) in p.Fit) if (AllShapes.Contains(k) && val is "fill" or "blur") fit[k] = val;
            p.Fit = fit;
            return problems;
        }

        /// <summary>Length of the finished video for a plan.</summary>
        public static double Length(VideoPlan p) => p.Keep.Sum(k => k.To - k.From);

        /// <summary>Moves a time on the raw clip to the finished video's clock; null when that moment is cut.</summary>
        public static double? ToFinished(VideoPlan p, double t)
        {
            double offset = 0;
            foreach (var k in p.Keep)
            {
                if (t >= k.From && t <= k.To) return offset + (t - k.From);
                offset += k.To - k.From;
            }
            return null;
        }

        /// <summary>
        /// The captions: the ones written by hand, or made from the spoken words that are kept, a few words at a time,
        /// breaking at pauses and at the end of a sentence.
        /// </summary>
        public static List<VideoLine> Captions(VideoPlan p, IReadOnlyList<SpokenWord> words)
        {
            if (!p.Captions.On) return new();
            if (p.Captions.Lines.Count > 0) return p.Captions.Lines;
            var placed = new List<(string Text, double From, double To)>();
            foreach (var w in words)
            {
                var mid = (w.From + w.To) / 2;
                var a = ToFinished(p, Math.Max(w.From, mid - 0.01));
                var b = ToFinished(p, Math.Min(w.To, mid + 0.01));
                if (a == null && b == null) continue;
                var from = ToFinished(p, w.From) ?? a ?? b!.Value;
                var to = ToFinished(p, w.To) ?? b ?? a!.Value;
                var text = w.Text;
                foreach (var (k, val) in p.Captions.Fix)
                    if (string.Equals(text.Trim(',', '.', '?', '!', '।'), k, StringComparison.OrdinalIgnoreCase)) text = val;
                placed.Add((text, from, Math.Max(to, from + 0.08)));
            }
            var lines = new List<VideoLine>();
            var cur = new List<(string Text, double From, double To)>();
            void Flush()
            {
                if (cur.Count == 0) return;
                lines.Add(new VideoLine { From = cur[0].From, To = cur[^1].To + 0.12, Text = string.Join(' ', cur.Select(c => c.Text)) });
                cur.Clear();
            }
            for (var i = 0; i < placed.Count; i++)
            {
                if (cur.Count > 0 && (placed[i].From - cur[^1].To > 0.6 || cur.Count >= p.Captions.MaxWords)) Flush();
                cur.Add(placed[i]);
                var t = placed[i].Text;
                if (t.EndsWith('.') || t.EndsWith('?') || t.EndsWith('!') || t.EndsWith('।')) Flush();
            }
            Flush();
            for (var i = 0; i + 1 < lines.Count; i++) if (lines[i].To > lines[i + 1].From) lines[i].To = lines[i + 1].From;
            return lines;
        }

        // ───────────────────────────── Subtitles (ASS) ─────────────────────────────

        private static string Ts(double s)
        {
            if (s < 0) s = 0;
            var cs = (long)Math.Round(s * 100);
            return $"{cs / 360000}:{cs / 6000 % 60:00}:{cs / 100 % 60:00}.{cs % 100:00}";
        }

        private static string Esc(string t) => t.Replace("\\", "/").Replace("{", "(").Replace("}", ")").Replace("\r", "").Replace("\n", "\\N");

        public static string Font(string lang) => lang switch
        {
            "bn" => "Noto Sans Bengali",
            "ur" => "Noto Nastaliq Urdu",
            _ => "Noto Sans Devanagari",
        };

        /// <summary>
        /// Every word on screen for one shape as an ASS subtitle file: captions, the opening title, the name strip and the
        /// closing card (a dark panel with the lines on it).
        /// </summary>
        public static string Ass(VideoPlan p, IReadOnlyList<VideoLine> captions, string shape, string lang)
        {
            var (w, h) = Size(shape);
            var tall = h > w;
            var font = Font(lang);
            var unit = Math.Min(w, h);
            int capSize = (int)(unit * (tall ? 0.088 : 0.062));
            int hookSize = (int)(unit * (tall ? 0.082 : 0.064));
            int nameSize = (int)(unit * (tall ? 0.058 : 0.05));
            int titleSize = (int)(unit * (tall ? 0.04 : 0.034));
            int endSize = (int)(unit * (tall ? 0.07 : 0.058));
            int side = (int)(w * 0.08);
            int capMargin = p.Captions.Position == "middle" ? (int)(h * 0.40) : (int)(h * (tall ? 0.20 : 0.09));
            var (capColour, capBorder, capOutline, capBack) = p.Captions.Style switch
            {
                "box" => ("&H00FFFFFF", 3, 14, "&H66000000"),
                "yellow" => ("&H0000E5FF", 1, (int)(unit * 0.006), "&H00000000"),
                _ => ("&H00FFFFFF", 1, (int)(unit * 0.006), "&H00000000"),
            };
            var sb = new StringBuilder();
            sb.AppendLine("[Script Info]");
            sb.AppendLine("ScriptType: v4.00+");
            sb.AppendLine($"PlayResX: {w}");
            sb.AppendLine($"PlayResY: {h}");
            sb.AppendLine("WrapStyle: 0");
            sb.AppendLine("ScaledBorderAndShadow: yes");
            sb.AppendLine();
            sb.AppendLine("[V4+ Styles]");
            sb.AppendLine("Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding");
            sb.AppendLine($"Style: Cap,{font},{capSize},{capColour},&H00FFFFFF,&H00000000,{capBack},-1,0,0,0,100,100,0,0,{capBorder},{capOutline},0,2,{side},{side},{capMargin},1");
            sb.AppendLine($"Style: Hook,{font},{hookSize},&H00FFFFFF,&H00FFFFFF,&H00376B1F,&H00376B1F,-1,0,0,0,100,100,0,0,3,{(int)(unit * 0.018)},0,8,{side},{side},{(int)(h * (tall ? 0.11 : 0.08))},1");
            sb.AppendLine($"Style: Name,{font},{nameSize},&H00FFFFFF,&H00FFFFFF,&H00376B1F,&H00376B1F,-1,0,0,0,100,100,0,0,3,{(int)(unit * 0.012)},0,1,{(int)(w * 0.06)},{side},{(int)(h * (tall ? 0.30 : 0.20))},1");
            sb.AppendLine($"Style: Title,{font},{titleSize},&H00222222,&H00FFFFFF,&H00FFFFFF,&H00FFFFFF,0,0,0,0,100,100,0,0,3,{(int)(unit * 0.010)},0,1,{(int)(w * 0.06)},{side},{(int)(h * (tall ? 0.30 : 0.20)) - (int)(nameSize * 1.25)},1");
            sb.AppendLine($"Style: Panel,{font},20,&H18163D2B,&H00FFFFFF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,0,0,7,0,0,0,1");
            sb.AppendLine($"Style: End,{font},{endSize},&H00FFFFFF,&H00FFFFFF,&H00000000,&H00000000,-1,0,0,0,100,100,0,0,1,0,0,5,{side},{side},0,1");
            sb.AppendLine();
            sb.AppendLine("[Events]");
            sb.AppendLine("Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text");
            var len = Length(p);
            var endFrom = p.Ending != null ? Math.Max(0, len - p.Ending.Seconds) : len;
            foreach (var c in captions)
            {
                var to = Math.Min(c.To, endFrom);
                if (to <= c.From) continue;
                sb.AppendLine($"Dialogue: 1,{Ts(c.From)},{Ts(to)},Cap,,0,0,0,,{{\\fad(60,60)}}{Esc(c.Text)}");
            }
            if (p.Hook != null)
                sb.AppendLine($"Dialogue: 2,{Ts(0)},{Ts(Math.Min(p.Hook.Seconds, len))},Hook,,0,0,0,,{{\\fad(150,200)}}{Esc(p.Hook.Text)}");
            if (p.NameStrip != null && p.NameStrip.At < len)
            {
                var a = p.NameStrip.At; var b = Math.Min(len, a + p.NameStrip.Seconds);
                sb.AppendLine($"Dialogue: 2,{Ts(a)},{Ts(b)},Name,,0,0,0,,{{\\fad(200,250)}}{Esc(p.NameStrip.Name)}");
                if (p.NameStrip.Title.Trim().Length > 0)
                    sb.AppendLine($"Dialogue: 2,{Ts(a)},{Ts(b)},Title,,0,0,0,,{{\\fad(200,250)}}{Esc(p.NameStrip.Title.Trim())}");
            }
            if (p.Ending != null)
            {
                sb.AppendLine($"Dialogue: 3,{Ts(endFrom)},{Ts(len + 0.1)},Panel,,0,0,0,,{{\\fad(300,0)\\p1}}m 0 0 l {w} 0 {w} {h} 0 {h}{{\\p0}}");
                sb.AppendLine($"Dialogue: 4,{Ts(endFrom)},{Ts(len + 0.1)},End,,0,0,0,,{{\\fad(400,0)}}{string.Join("\\N\\N", p.Ending.Lines.Select(Esc))}");
            }
            return sb.ToString();
        }

        // ───────────────────────────── FFmpeg ─────────────────────────────

        private static string F(double d) => d.ToString("0.###", CultureInfo.InvariantCulture);

        /// <summary>The ffmpeg arguments that make one shape of the finished video.</summary>
        /// <param name="audioPath">The clip's sound already made plain (48 kHz stereo WAV, see <see cref="PlainAudioArgs"/>):
        /// phone and editing-app files can change channel layout part-way through, which stops ffmpeg's filter graph.
        /// Null uses the clip's own sound.</param>
        public static List<string> RenderArgs(VideoPlan p, string source, (int W, int H) srcSize, string shape, string assPath, string? logoPath, string? musicPath, string output, string? audioPath = null)
        {
            var (w, h) = Size(shape);
            var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-i", source };
            var next = 1;
            int logoIn = -1, musicIn = -1;
            var audioIn = "0:a";
            if (audioPath != null) { args.AddRange(new[] { "-i", audioPath }); audioIn = $"{next++}:a"; }
            if (logoPath != null) { args.AddRange(new[] { "-i", logoPath }); logoIn = next++; }
            if (musicPath != null) { args.AddRange(new[] { "-stream_loop", "-1", "-i", musicPath }); musicIn = next++; }

            var f = new StringBuilder();
            var n = p.Keep.Count;
            for (var i = 0; i < n; i++)
            {
                var k = p.Keep[i];
                var dur = k.To - k.From;
                var fade = Math.Min(0.03, dur / 4);
                f.Append($"[0:v]trim=start={F(k.From)}:end={F(k.To)},setpts=PTS-STARTPTS,fps=30[v{i}];");
                f.Append($"[{audioIn}]atrim=start={F(k.From)}:end={F(k.To)},asetpts=PTS-STARTPTS,afade=t=in:d={F(fade)},afade=t=out:st={F(dur - fade)}:d={F(fade)}[a{i}];");
            }
            for (var i = 0; i < n; i++) f.Append($"[v{i}][a{i}]");
            f.Append($"concat=n={n}:v=1:a=1[vc][ac];");

            // Fit the picture into the shape: crop to fill, or the whole picture on a blurred copy of itself.
            var srcTall = srcSize.H > srcSize.W;
            var dstTall = h > w;
            var fit = p.Fit.TryGetValue(shape, out var chosen) ? chosen : srcTall == dstTall || (!srcTall && dstTall) ? "fill" : "blur";
            if (Math.Abs((double)srcSize.W / Math.Max(1, srcSize.H) - (double)w / h) < 0.03) fit = "fill";
            if (fit == "fill")
            {
                f.Append($"[vc]scale={w}:{h}:force_original_aspect_ratio=increase,crop={w}:{h}:(iw-{w})*{F(p.FocusX)}:(ih-{h})*{F(p.FocusY)},setsar=1[vf];");
            }
            else
            {
                f.Append("[vc]split=2[bg0][fg0];");
                f.Append($"[bg0]scale={w / 4}:{h / 4}:force_original_aspect_ratio=increase,crop={w / 4}:{h / 4},boxblur=12:2,scale={w}:{h},eq=brightness=-0.08[bg];");
                f.Append($"[fg0]scale={w}:{h}:force_original_aspect_ratio=decrease,setsar=1[fg];");
                f.Append("[bg][fg]overlay=(W-w)/2:(H-h)/2,setsar=1[vf];");
            }
            var assArg = assPath.Replace("\\", "/").Replace(":", "\\:").Replace("'", "\\'");
            f.Append($"[vf]ass='{assArg}'[vs];");
            if (logoIn >= 0)
            {
                var lw = (int)(Math.Min(w, h) * 0.16);
                f.Append($"[{logoIn}:v]scale={lw}:-1,format=rgba,colorchannelmixer=aa=0.9[lg];");
                f.Append($"[vs][lg]overlay=W-w-{(int)(w * 0.04)}:{(int)(h * 0.035)}:format=auto[vo];");
            }
            else f.Append("[vs]null[vo];");

            // Sound: clearer voice, steady loudness for phones, music low underneath and faded out at the end.
            var len = Length(p);
            var voice = p.CleanVoice ? "highpass=f=80,afftdn=nr=10:nf=-40," : "";
            const string plain = "aformat=sample_fmts=fltp:sample_rates=48000:channel_layouts=stereo";
            f.Append($"[ac]{voice}loudnorm=I=-16:TP=-1.5:LRA=11,aresample=48000,{plain}[vx];");
            if (musicIn >= 0)
            {
                var vol = p.Music!.Volume;
                f.Append($"[{musicIn}:a]atrim=0:{F(len)},asetpts=PTS-STARTPTS,volume={F(vol)},afade=t=in:d=1,afade=t=out:st={F(Math.Max(0, len - 1.5))}:d=1.5,aresample=48000,{plain}[mu];");
                f.Append("[vx][mu]amix=inputs=2:duration=first:dropout_transition=0:normalize=0[ao]");
            }
            else f.Append("[vx]anull[ao]");

            args.AddRange(new[] { "-filter_complex", f.ToString(), "-map", "[vo]", "-map", "[ao]",
                "-c:v", "libx264", "-preset", "veryfast", "-crf", "21", "-pix_fmt", "yuv420p", "-profile:v", "high",
                "-c:a", "aac", "-b:a", "160k", "-ar", "48000", "-ac", "2", "-movflags", "+faststart", "-t", F(len + 0.05), output });
            return args;
        }

        /// <summary>ffmpeg arguments that copy a clip's first sound track out as plain 48 kHz stereo WAV,
        /// or, for a clip without sound, the same length of silence.</summary>
        public static List<string> PlainAudioArgs(string source, bool hasAudio, double seconds, string output) => hasAudio
            ? new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-i", source, "-map", "0:a:0", "-vn", "-ac", "2", "-ar", "48000", "-c:a", "pcm_s16le", output }
            : new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo", "-t", F(Math.Max(1, seconds + 1)), "-c:a", "pcm_s16le", output };

        public static async Task<(int Code, string Err)> RunAsync(string exe, IEnumerable<string> args, TimeSpan timeout, CancellationToken ct)
        {
            var psi = new ProcessStartInfo(exe) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var proc = new Process { StartInfo = psi };
            proc.Start();
            var errTask = proc.StandardError.ReadToEndAsync(ct);
            var outTask = proc.StandardOutput.ReadToEndAsync(ct);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            try { await proc.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* already gone */ }
                return (-1, "It took too long and was stopped.");
            }
            var err = await errTask;
            var o = await outTask;
            return (proc.ExitCode, exe.EndsWith("ffprobe") ? o : err);
        }

        /// <summary>Length, picture size and how the phone held it, from ffprobe.</summary>
        public static async Task<(double Seconds, int W, int H, int Rotation, bool HasAudio)?> ProbeAsync(string path, CancellationToken ct)
        {
            var (code, json) = await RunAsync("ffprobe", new[] { "-v", "error", "-print_format", "json", "-show_format", "-show_streams", path }, TimeSpan.FromMinutes(2), ct);
            if (code != 0) return null;
            var root = JsonNode.Parse(json);
            var streams = root?["streams"] as JsonArray;
            var video = streams?.FirstOrDefault(s => s?["codec_type"]?.GetValue<string>() == "video");
            if (video == null) return null;
            var hasAudio = streams!.Any(s => s?["codec_type"]?.GetValue<string>() == "audio");
            var seconds = double.TryParse(root?["format"]?["duration"]?.GetValue<string>(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
            var w = video["width"]?.GetValue<int>() ?? 0;
            var h = video["height"]?.GetValue<int>() ?? 0;
            var rot = 0;
            if (video["tags"]?["rotate"]?.GetValue<string>() is { } r && int.TryParse(r, out var ri)) rot = ri;
            if (video["side_data_list"] is JsonArray sd)
                foreach (var x in sd) if (x?["rotation"] is JsonNode rn && rn.GetValueKind() == JsonValueKind.Number) rot = (int)rn.GetValue<double>();
            rot = ((rot % 360) + 360) % 360;
            if (rot is 90 or 270) (w, h) = (h, w);
            return (seconds, w, h, rot, hasAudio);
        }

        public static string WorkDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "nm-video");
            Directory.CreateDirectory(dir);
            return dir;
        }

        /// <summary>Clears working files older than a day.</summary>
        public static void Sweep()
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(WorkDir(), "*", SearchOption.AllDirectories))
                    if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1)) File.Delete(f);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Brand Studio's video worker. Writes out each new clip's sound (Groq Whisper, with word timings) and renders the
    /// versions a plan asks for with FFmpeg, one video at a time so the server stays responsive. Files live in private
    /// storage; working copies sit in a temp folder for a day.
    /// </summary>
    public class VideoWorker : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<VideoWorker> _logger;
        private readonly OrgDirectory _orgs;
        private static readonly SemaphoreSlim Wake = new(0);

        public VideoWorker(IServiceScopeFactory scopes, ILogger<VideoWorker> logger, OrgDirectory orgs) { _scopes = scopes; _logger = logger; _orgs = orgs; }

        /// <summary>Starts work now rather than at the next check.</summary>
        public static void Poke() { if (Wake.CurrentCount == 0) Wake.Release(); }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(40), stoppingToken); } catch (OperationCanceledException) { return; }
            var lastSweep = DateTime.MinValue;
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await _orgs.ForEachAsync(async _ =>
                    {
                        using var scope = _scopes.CreateScope();
                        var sp = scope.ServiceProvider;
                        await RunOnceAsync(sp, stoppingToken);
                    });
                    if (lastSweep < DateTime.UtcNow.AddHours(-6)) { VideoStudio.Sweep(); lastSweep = DateTime.UtcNow; }
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { _logger.LogWarning(ex, "Video worker round failed"); }
                try { await Wake.WaitAsync(TimeSpan.FromSeconds(20), stoppingToken); } catch (OperationCanceledException) { return; }
            }
        }

        private async Task RunOnceAsync(IServiceProvider sp, CancellationToken ct)
        {
            var db = sp.GetRequiredService<IMarketingDbContext>();
            var stale = DateTime.UtcNow.AddMinutes(-45);
            var v = await db.BrandVideos
                .Where(x => (x.Status == "uploaded" || x.Status == "transcribing" || x.Status == "rendering")
                            && (x.WorkStartedAt == null || x.WorkStartedAt < stale) && x.Attempts < 4)
                .OrderBy(x => x.UpdatedAt).FirstOrDefaultAsync(ct);
            if (v == null) return;
            v.WorkStartedAt = DateTime.UtcNow;
            v.Attempts++;
            await db.SaveChangesAsync(ct);
            try
            {
                if (v.Status is "uploaded" or "transcribing") await TranscribeAsync(sp, db, v, ct);
                else await RenderAsync(sp, db, v, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Video {Id} failed in {Status}", v.Id, v.Status);
                v.Error = ex is AiUnavailableException ? ex.Message : "Something went wrong while working on this video. It will try again.";
                v.WorkStartedAt = null;
                if (v.Attempts >= 4) { v.Status = v.Status == "rendering" ? "review" : "failed"; v.Error = "It didn't work after several tries: " + ex.Message; }
                v.UpdatedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(CancellationToken.None);
            }
        }

        /// <summary>A local copy of the raw clip, fetched from storage once and reused.</summary>
        public static async Task<string?> SourceFileAsync(IFileStore files, BrandVideo v, CancellationToken ct)
        {
            if (v.SourceKey == null) return null;
            var ext = Path.GetExtension(v.SourceName).ToLowerInvariant();
            if (!VideoStudio.VideoExt.Contains(ext)) ext = ".mp4";
            var path = Path.Combine(VideoStudio.WorkDir(), $"src-{v.Id:N}{ext}");
            if (File.Exists(path) && new FileInfo(path).Length == v.SourceBytes) { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); return path; }
            var f = await files.OpenAsync(v.SourceKey, ct);
            if (f == null) return null;
            var tmp = path + ".part";
            await using (var s = f.Value.Content)
            await using (var o = File.Create(tmp)) await s.CopyToAsync(o, ct);
            File.Move(tmp, path, true);
            return path;
        }

        private async Task TranscribeAsync(IServiceProvider sp, IMarketingDbContext db, BrandVideo v, CancellationToken ct)
        {
            var files = sp.GetRequiredService<IFileStore>();
            var src = await SourceFileAsync(files, v, ct) ?? throw new InvalidOperationException("The uploaded clip is no longer stored.");
            v.Status = "transcribing";
            var probe = await VideoStudio.ProbeAsync(src, ct);
            if (probe == null)
            {
                v.Status = "failed"; v.Error = "This file isn't a video NexMarket can read. Export it again as MP4 from the phone and upload that.";
                v.UpdatedAt = DateTime.UtcNow; await db.SaveChangesAsync(ct); return;
            }
            v.Seconds = Math.Round(probe.Value.Seconds, 3); v.Width = probe.Value.W; v.Height = probe.Value.H; v.Rotation = probe.Value.Rotation;
            if (v.Seconds > VideoStudio.MaxSeconds)
            {
                v.Status = "failed"; v.Error = "Videos can be up to 20 minutes long. Trim it on the phone and upload again.";
                v.UpdatedAt = DateTime.UtcNow; await db.SaveChangesAsync(ct); return;
            }
            await db.SaveChangesAsync(ct);

            var speech = sp.GetRequiredService<SpeechService>();
            if (!probe.Value.HasAudio || !speech.Configured)
            {
                v.Status = "ready"; v.WorkStartedAt = null; v.Attempts = 0;
                v.Error = probe.Value.HasAudio ? "Speech to text isn't switched on (Whisper key), so the words weren't written out. Captions need to be written by hand." : "This clip has no sound, so there is nothing to write out.";
                v.UpdatedAt = DateTime.UtcNow; await db.SaveChangesAsync(ct); return;
            }
            var mp3 = Path.Combine(VideoStudio.WorkDir(), $"aud-{v.Id:N}.mp3");
            var (code, err) = await VideoStudio.RunAsync("ffmpeg", new[] { "-y", "-hide_banner", "-loglevel", "error", "-i", src, "-vn", "-ac", "1", "-ar", "16000", "-b:a", "32k", mp3 }, TimeSpan.FromMinutes(10), ct);
            if (code != 0) throw new InvalidOperationException("Couldn't take the sound out of the clip: " + err.Trim());
            var names = PracticeProfile.Current;
            var hint = !OrgText.IsFirst ? string.Join(", ", new[] { names.Doctor, names.DoctorTitle, names.City, names.HospitalName }.Where(x => !string.IsNullOrWhiteSpace(x))) + "." : v.Lang switch
            {
                "hinglish" => "Dr Taquedis Noori, urologist, Purnia, pathri, kidney stone, prostate, peshab, Glisan Akbari hospital.",
                "en" => "Dr Taquedis Noori, urologist, Purnia, kidney stone, prostate, urine infection, Glisan Akbari hospital.",
                _ => "डॉ. तक़दीस नूरी, यूरोलॉजिस्ट, पूर्णिया, पथरी, किडनी, प्रोस्टेट, पेशाब, ग्लिसन अकबरी अस्पताल।",
            };
            string body;
            await using (var a = File.OpenRead(mp3)) body = await speech.TranscribeTimedAsync(a, "video.mp3", v.Lang == "hinglish" ? "hinglish" : v.Lang, hint, ct);
            try { File.Delete(mp3); } catch (IOException) { }
            v.TranscriptJson = body;
            v.Status = "ready"; v.Error = null; v.WorkStartedAt = null; v.Attempts = 0; v.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            _logger.LogInformation("Video {Id}: written out ({Seconds:0}s)", v.Id, v.Seconds);
        }

        private async Task RenderAsync(IServiceProvider sp, IMarketingDbContext db, BrandVideo v, CancellationToken ct)
        {
            if (v.Kind == "memo") { await RenderMemoAsync(sp, db, v, ct); return; }
            var files = sp.GetRequiredService<IFileStore>();
            var app = sp.GetRequiredService<IAppSettings>();
            var plan = VideoStudio.Plan(v) ?? throw new InvalidOperationException("There is no edit plan to render.");
            VideoStudio.Tidy(plan, v.Seconds);
            var src = await SourceFileAsync(files, v, ct) ?? throw new InvalidOperationException("The uploaded clip is no longer stored.");
            var dir = VideoStudio.WorkDir();
            var words = VideoStudio.Words(v.TranscriptJson);
            var captions = VideoStudio.Captions(plan, words);

            string? logo = null;
            if (plan.Logo && app.Get(VideoAssets.LogoKey) is { Length: > 0 } logoKey)
            {
                logo = Path.Combine(dir, "logo-" + Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(logoKey)))[..12] + ".png");
                if (!File.Exists(logo))
                {
                    var lf = await files.OpenAsync(logoKey, ct);
                    if (lf == null) logo = null;
                    else { await using var s = lf.Value.Content; await using var o = File.Create(logo); await s.CopyToAsync(o, ct); }
                }
            }
            string? music = null;
            if (plan.Music?.Key is { Length: > 0 } mk)
            {
                music = Path.Combine(dir, "music-" + Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(mk)))[..12] + Path.GetExtension(mk));
                if (!File.Exists(music))
                {
                    var mf = await files.OpenAsync(mk, ct);
                    if (mf == null) music = null;
                    else { await using var s = mf.Value.Content; await using var o = File.Create(music); await s.CopyToAsync(o, ct); }
                }
            }

            // The sound as plain stereo first: some phone and app files change channel layout part-way
            // through, which breaks the render's filter graph ("Cannot select channel layout").
            string? plainAudio = Path.Combine(dir, $"aud-{v.Id:N}.wav");
            var probed = await VideoStudio.ProbeAsync(src, ct);
            var (ac, aerr) = await VideoStudio.RunAsync("ffmpeg", VideoStudio.PlainAudioArgs(src, probed?.HasAudio ?? true, v.Seconds, plainAudio), TimeSpan.FromMinutes(10), ct);
            if (ac != 0 || !File.Exists(plainAudio))
            {
                _logger.LogWarning("Video {Id}: plain sound copy failed, using the clip's own sound: {Err}", v.Id, aerr.Length > 300 ? aerr[..300] : aerr);
                plainAudio = null;
            }

            var versions = VideoStudio.Versions(v);
            var n = versions.Count == 0 ? 1 : versions.Max(x => x.N) + 1;
            foreach (var shape in plan.Shapes)
            {
                var ass = Path.Combine(dir, $"sub-{v.Id:N}-{shape}.ass");
                await File.WriteAllTextAsync(ass, VideoStudio.Ass(plan, captions, shape, v.Lang), new UTF8Encoding(false), ct);
                var outPath = Path.Combine(dir, $"out-{v.Id:N}-{n}-{shape}.mp4");
                var args = VideoStudio.RenderArgs(plan, src, (v.Width, v.Height), shape, ass, logo, music, outPath, plainAudio);
                var (code, err) = await VideoStudio.RunAsync("ffmpeg", args, TimeSpan.FromMinutes(40), ct);
                if (code != 0 || !File.Exists(outPath)) throw new InvalidOperationException("The render didn't finish: " + (err.Length > 300 ? err[..300] : err).Trim());
                var poster = Path.Combine(dir, $"out-{v.Id:N}-{n}-{shape}.jpg");
                await VideoStudio.RunAsync("ffmpeg", new[] { "-y", "-hide_banner", "-loglevel", "error", "-ss", VideoStudio.Length(plan) > 4 ? "2" : "0", "-i", outPath, "-frames:v", "1", "-q:v", "4", poster }, TimeSpan.FromMinutes(2), ct);
                var (w, h) = VideoStudio.Size(shape);
                string key;
                await using (var o = File.OpenRead(outPath)) key = await files.SaveAsync("brand-videos/renders", $"{Slug(v.Title)}-v{n}-{shape}.mp4", o, "video/mp4", ct);
                string? posterKey = null;
                if (File.Exists(poster)) { await using var pf = File.OpenRead(poster); posterKey = await files.SaveAsync("brand-videos/renders", $"{Slug(v.Title)}-v{n}-{shape}.jpg", pf, "image/jpeg", ct); }
                var bytes = new FileInfo(outPath).Length;
                // Keep the file here too: the player and posting read it from this copy.
                File.Move(outPath, Path.Combine(dir, VideoFiles.CacheName(key)), true);
                try { File.Delete(ass); if (File.Exists(poster)) File.Delete(poster); } catch (IOException) { }
                versions.Add(new VideoVersion { N = n, PlanVersion = v.PlanVersion, Shape = shape, Key = key, PosterKey = posterKey, Seconds = Math.Round(VideoStudio.Length(plan), 2), Bytes = bytes, Width = w, Height = h });
                v.VersionsJson = JsonSerializer.Serialize(versions, VideoStudio.Json);
                await db.SaveChangesAsync(ct);
            }
            if (plainAudio != null) try { File.Delete(plainAudio); } catch (IOException) { }
            var fb = VideoStudio.Feedback(v);
            if (fb.Any(f => !f.Done)) { foreach (var f in fb) f.Done = true; v.FeedbackJson = JsonSerializer.Serialize(fb, VideoStudio.Json); }
            v.Status = "review"; v.Error = null; v.WorkStartedAt = null; v.Attempts = 0; v.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            _logger.LogInformation("Video {Id}: version {N} rendered ({Shapes})", v.Id, n, string.Join(",", plan.Shapes));
        }

        /// <summary>Copies a stored asset to the work folder once (by its key) and returns the local path.</summary>
        private static async Task<string?> AssetFileAsync(IFileStore files, string key, string prefix, CancellationToken ct)
        {
            var path = Path.Combine(VideoStudio.WorkDir(), prefix + "-" + Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(key)))[..12] + Path.GetExtension(key));
            if (File.Exists(path)) return path;
            var f = await files.OpenAsync(key, ct);
            if (f == null) return null;
            await using (var s = f.Value.Content) await using (var o = File.Create(path)) await s.CopyToAsync(o, ct);
            return path;
        }

        /// <summary>A Memo video: draws the scenes, Memo bouncing on top, music underneath. One tall shape.</summary>
        private async Task RenderMemoAsync(IServiceProvider sp, IMarketingDbContext db, BrandVideo v, CancellationToken ct)
        {
            var files = sp.GetRequiredService<IFileStore>();
            var app = sp.GetRequiredService<IAppSettings>();
            var plan = VideoStudio.Memo(v) ?? throw new InvalidOperationException("There are no scenes to make.");
            var problems = MemoStudio.Tidy(plan);
            if (problems.Count > 0) throw new InvalidOperationException(string.Join(" ", problems));
            if (app.Get(VideoAssets.MemoKey) is not { Length: > 0 } memoKey)
            {
                v.Status = "ready"; v.Error = "Upload the mascot's picture first (Brand Studio → Videos → Logo and music → Mascot)."; v.WorkStartedAt = null; v.Attempts = 0;
                v.UpdatedAt = DateTime.UtcNow; await db.SaveChangesAsync(ct); return;
            }
            var memo = await AssetFileAsync(files, memoKey, "memo", ct) ?? throw new InvalidOperationException("The mascot's picture is no longer stored. Upload it again.");
            string? music = plan.Music?.Key is { Length: > 0 } mk ? await AssetFileAsync(files, mk, "music", ct) : null;
            var dir = VideoStudio.WorkDir();
            var versions = VideoStudio.Versions(v);
            var n = versions.Count == 0 ? 1 : versions.Max(x => x.N) + 1;
            var (under, over) = MemoStudio.Ass(plan, v.Lang);
            var underPath = Path.Combine(dir, $"memo-{v.Id:N}-u.ass"); var overPath = Path.Combine(dir, $"memo-{v.Id:N}-o.ass");
            await File.WriteAllTextAsync(underPath, under, new UTF8Encoding(false), ct);
            await File.WriteAllTextAsync(overPath, over, new UTF8Encoding(false), ct);
            var outPath = Path.Combine(dir, $"out-{v.Id:N}-{n}-9x16.mp4");
            var (code, err) = await VideoStudio.RunAsync("ffmpeg", MemoStudio.RenderArgs(plan, memo, underPath, overPath, null, music, outPath), TimeSpan.FromMinutes(20), ct);
            if (code != 0 || !File.Exists(outPath)) throw new InvalidOperationException("The render didn't finish: " + (err.Length > 300 ? err[..300] : err).Trim());
            var poster = Path.Combine(dir, $"out-{v.Id:N}-{n}-9x16.jpg");
            await VideoStudio.RunAsync("ffmpeg", new[] { "-y", "-hide_banner", "-loglevel", "error", "-ss", "1.8", "-i", outPath, "-frames:v", "1", "-q:v", "4", poster }, TimeSpan.FromMinutes(2), ct);
            string key;
            await using (var o = File.OpenRead(outPath)) key = await files.SaveAsync("brand-videos/renders", $"memo-{Slug(v.Title)}-v{n}.mp4", o, "video/mp4", ct);
            string? posterKey = null;
            if (File.Exists(poster)) { await using var pf = File.OpenRead(poster); posterKey = await files.SaveAsync("brand-videos/renders", $"memo-{Slug(v.Title)}-v{n}.jpg", pf, "image/jpeg", ct); }
            var bytes = new FileInfo(outPath).Length;
            File.Move(outPath, Path.Combine(dir, VideoFiles.CacheName(key)), true);
            try { File.Delete(underPath); File.Delete(overPath); if (File.Exists(poster)) File.Delete(poster); } catch (IOException) { }
            var len = Math.Round(MemoStudio.Length(plan), 2);
            versions.Add(new VideoVersion { N = n, PlanVersion = v.PlanVersion, Shape = "9x16", Key = key, PosterKey = posterKey, Seconds = len, Bytes = bytes, Width = MemoStudio.W, Height = MemoStudio.H });
            v.VersionsJson = JsonSerializer.Serialize(versions, VideoStudio.Json);
            v.Seconds = len; v.Width = MemoStudio.W; v.Height = MemoStudio.H;
            var fb = VideoStudio.Feedback(v);
            if (fb.Any(f => !f.Done)) { foreach (var f in fb) f.Done = true; v.FeedbackJson = JsonSerializer.Serialize(fb, VideoStudio.Json); }
            v.Status = "review"; v.Error = null; v.WorkStartedAt = null; v.Attempts = 0; v.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            _logger.LogInformation("Memo video {Id}: version {N} made ({Seconds:0.0}s)", v.Id, n, len);
        }

        public static string Slug(string title)
        {
            var s = new string((title ?? "video").ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray());
            while (s.Contains("--")) s = s.Replace("--", "-");
            s = s.Trim('-');
            return s.Length == 0 ? "video" : s.Length > 40 ? s[..40].Trim('-') : s;
        }
    }

    /// <summary>Settings keys for Brand Studio's video logo and music list.</summary>
    public static class VideoAssets
    {
        public const string LogoKey = "video.logoKey";
        public const string MusicKey = "video.music";
        /// <summary>Memo, the hospital's mascot, as a PNG with a clear background.</summary>
        public const string MemoKey = "video.memoKey";
    }

    /// <summary>Local copies of rendered files, so the player can seek and the posting worker can upload.</summary>
    public static class VideoFiles
    {
        public static string CacheName(string key) =>
            "cache-" + Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant()[..20] + Path.GetExtension(key);

        public static async Task<string?> LocalAsync(IFileStore files, string key, CancellationToken ct)
        {
            var path = Path.Combine(VideoStudio.WorkDir(), CacheName(key));
            if (File.Exists(path)) { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); return path; }
            var f = await files.OpenAsync(key, ct);
            if (f == null) return null;
            var tmp = path + "." + Guid.NewGuid().ToString("N")[..6] + ".part";
            await using (var s = f.Value.Content)
            await using (var o = File.Create(tmp)) await s.CopyToAsync(o, ct);
            File.Move(tmp, path, true);
            return path;
        }
    }
}
