using System.Globalization;
using System.Text;

using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>One scene of a Memo video: what is on screen and what Memo says (shown as captions until he has a voice).</summary>
    public sealed class MemoScene
    {
        /// <summary>question | explain | remember | closing: each has its own colours and layout.</summary>
        public string Kind { get; set; } = "question";
        /// <summary>The small line above the title ("इस हफ़्ते", "याद रखिए").</summary>
        public string? Label { get; set; }
        public string? Title { get; set; }
        /// <summary>Points that appear one after another (explain), the line under the title (remember) or the card's lines (closing).</summary>
        public List<string> Lines { get; set; } = new();
        /// <summary>Memo's speech bubble (question scene).</summary>
        public string? Bubble { get; set; }
        /// <summary>What Memo says, one short sentence each, shown in the bar at the bottom in turn.</summary>
        public List<string> Say { get; set; } = new();
        public double Seconds { get; set; } = 5;
    }

    public sealed class MemoPlan
    {
        public string Topic { get; set; } = "";
        public List<MemoScene> Scenes { get; set; } = new();
        public VideoMusic? Music { get; set; }
        public string? Notes { get; set; }
    }

    /// <summary>
    /// The weekly Memo video: four short scenes (the question, Memo explaining, the one thing to remember, the closing card),
    /// drawn with FFmpeg on brand colours, Memo bouncing gently, words popping in, music underneath. Tall 1080×1920 only.
    /// </summary>
    public static class MemoStudio
    {
        public static readonly string[] Kinds = { "question", "explain", "remember", "closing" };
        public const double Cross = 0.4;
        public const int W = 1080, H = 1920;

        /// <summary>Where each scene starts once the cross-fades overlap them.</summary>
        public static List<double> Starts(MemoPlan p)
        {
            var list = new List<double>(); var t = 0.0;
            foreach (var s in p.Scenes) { list.Add(t); t += s.Seconds - Cross; }
            return list;
        }

        public static double Length(MemoPlan p) => p.Scenes.Count == 0 ? 0 : p.Scenes.Sum(s => s.Seconds) - Cross * (p.Scenes.Count - 1);

        /// <summary>The checks a plan must pass; it is tidied on the way (trimmed text, sensible lengths).</summary>
        public static List<string> Tidy(MemoPlan p)
        {
            var problems = new List<string>();
            p.Topic = (p.Topic ?? "").Trim();
            if (p.Scenes.Count is < 2 or > 8) problems.Add("A mascot video has 2 to 8 scenes.");
            foreach (var (s, i) in p.Scenes.Select((s, i) => (s, i + 1)))
            {
                s.Kind = (s.Kind ?? "").Trim().ToLowerInvariant();
                if (!Kinds.Contains(s.Kind)) problems.Add($"Scene {i}: kind is question, explain, remember or closing.");
                s.Label = Clean(s.Label, 30); s.Title = Clean(s.Title, 40); s.Bubble = Clean(s.Bubble, 18);
                s.Lines = s.Lines.Select(l => Clean(l, 46)).Where(l => l != null).Select(l => l!).ToList();
                s.Say = s.Say.Select(l => Clean(l, 60)).Where(l => l != null).Select(l => l!).ToList();
                var maxLines = s.Kind switch { "explain" => 4, "remember" => 1, "closing" => 6, _ => 0 };
                if (s.Lines.Count > maxLines) problems.Add($"Scene {i} ({s.Kind}) can show up to {maxLines} lines.");
                if (s.Kind is "question" or "remember" && s.Title == null) problems.Add($"Scene {i} ({s.Kind}) needs a title.");
                if (s.Kind == "closing" && s.Lines.Count == 0) problems.Add($"Scene {i}: the closing card needs its lines (doctor, hospital, timing, phone).");
                var need = 2.5 + s.Say.Sum(x => Math.Max(1.6, x.Length * 0.07)) + s.Lines.Count * 0.5;
                if (s.Seconds <= 0) s.Seconds = Math.Round(need, 1);
                s.Seconds = Math.Clamp(s.Seconds, 2.5, 20);
            }
            if (Length(p) > 90) problems.Add("Keep a mascot video under a minute and a half.");
            if (p.Music != null) p.Music.Volume = Math.Clamp(p.Music.Volume, 0.02, 0.6);
            return problems;
        }

        private static string? Clean(string? s, int max)
        {
            s = s?.Replace("\r", "").Replace("\n", " ").Trim();
            if (string.IsNullOrEmpty(s)) return null;
            return s.Length > max ? s[..max].TrimEnd() : s;
        }

        /// <summary>A starting plan for a topic, in the four-scene shape, for Claude or the team to fill in.</summary>
        public static MemoPlan Sample(string topic) => new()
        {
            Topic = topic,
            Scenes = new()
            {
                new() { Kind = "question", Label = "इस हफ़्ते", Title = "पानी कम पीते हैं?", Bubble = "चलो जानें!", Say = new() { "नमस्ते! मैं Memo हूँ।", "आज बात करेंगे पानी की।" }, Seconds = 5 },
                new() { Kind = "explain", Label = "पानी कम पीने से", Lines = new() { "पेशाब गाढ़ा हो सकता है", "थकान जल्दी लगती है" }, Say = new() { "इसलिए दिन भर थोड़ा-थोड़ा पानी पिएँ।" }, Seconds = 6 },
                new() { Kind = "remember", Label = "याद रखिए", Title = "प्यास लगने का इंतज़ार न करें", Lines = new() { "पेशाब का रंग हल्का पीला रहे" }, Say = new() { "तकलीफ़ हो तो डॉक्टर से मिलें।" }, Seconds = 5 },
                new() { Kind = "closing", Title = "अगले हफ़्ते फिर मिलेंगे!", Lines = new() { "यूरोलॉजी OPD", "डॉ. मो. तक़दीस नूरी, MCh यूरोलॉजिस्ट", "ग्लिसन अकबरी सुपर स्पेशलिटी हॉस्पिटल", "लाइन बाज़ार, पूर्णिया", "रोज़ 10 से 4 · 92346 06330" }, Say = new() { "यह जानकारी सिर्फ़ जागरूकता के लिए है।" }, Seconds = 5 },
            },
        };

        // ─── Look ───────────────────────────────────────────────────────────────────────────────────

        private sealed record Look(string Bg, string Ink, string Accent, string Bar, string BarInk);

        private static Look LookOf(string kind) => kind switch
        {
            "explain" => new("0xE9F6F4", "12322F", "1E7F7A", "12322F", "FFFFFF"),
            "remember" => new("0xF07A55", "FFFFFF", "C4532F", "3A1D12", "FFFFFF"),
            "closing" => new("0x12322F", "FFFFFF", "1E7F7A", "12322F", "B9DCD7"),
            _ => new("0xFFF4E6", "3A1D12", "1E7F7A", "3A1D12", "FFFFFF"),
        };

        /// <summary>The line at the top of a question scene: "Memo के साथ सेहत की बात", with this organisation's mascot name.</summary>
        private static string Banner
        {
            get
            {
                var name = PracticeProfile.Current.AssistantName;
                return OrgText.IsFirst ? "Memo के साथ सेहत की बात" : string.IsNullOrWhiteSpace(name) || name == "the assistant" ? "सेहत की बात" : $"{name} के साथ सेहत की बात";
            }
        }

        /// <summary>Where Memo stands in a scene: width, left, top (before the bounce).</summary>
        public static (int Width, int X, int Y) MemoPlace(string kind) => kind switch
        {
            "explain" => (780, 250, 620),
            "remember" => (600, 500, 980),
            "closing" => (460, 310, 90),
            _ => (780, 150, 640),
        };

        /// <summary>ASS colour from RRGGBB.</summary>
        private static string C(string rgb, int alpha = 0) => $"&H{alpha:X2}{rgb[4..6]}{rgb[2..4]}{rgb[0..2]}&";

        private static string Ts(double s)
        {
            if (s < 0) s = 0;
            var cs = (long)Math.Round(s * 100);
            return $"{cs / 360000}:{cs / 6000 % 60:00}:{cs / 100 % 60:00}.{cs % 100:00}";
        }

        private static string Esc(string t) => t.Replace("\\", "/").Replace("{", "(").Replace("}", ")");
        private static string F(double d) => d.ToString("0.##", CultureInfo.InvariantCulture);

        private static string Rect(int x, int y, int w, int h, int r)
        {
            int x2 = x + w, y2 = y + h; double k = r * 0.45;
            string P(double v) => ((int)Math.Round(v)).ToString(CultureInfo.InvariantCulture);
            return $"m {x + r} {y} l {x2 - r} {y} b {P(x2 - k)} {y} {x2} {P(y + k)} {x2} {y + r} l {x2} {y2 - r} b {x2} {P(y2 - k)} {P(x2 - k)} {y2} {x2 - r} {y2} "
                 + $"l {x + r} {y2} b {P(x + k)} {y2} {x} {P(y2 - k)} {x} {y2 - r} l {x} {y + r} b {x} {P(y + k)} {P(x + k)} {y} {x + r} {y}";
        }

        private static string Circle(int cx, int cy, int r)
        {
            var k = (int)(r * 0.5523);
            return $"m {cx} {cy - r} b {cx + k} {cy - r} {cx + r} {cy - k} {cx + r} {cy} b {cx + r} {cy + k} {cx + k} {cy + r} {cx} {cy + r} "
                 + $"b {cx - k} {cy + r} {cx - r} {cy + k} {cx - r} {cy} b {cx - r} {cy - k} {cx - k} {cy - r} {cx} {cy - r}";
        }

        /// <summary>Every shape and word of the whole video, timed scene by scene. Layer 0 sits under Memo, layer 1 over him.</summary>
        public static (string Under, string Over) Ass(MemoPlan p, string lang)
        {
            var font = VideoStudio.Font(lang);
            string Head() =>
                "[Script Info]\nScriptType: v4.00+\nPlayResX: 1080\nPlayResY: 1920\nWrapStyle: 0\nScaledBorderAndShadow: yes\n\n[V4+ Styles]\n"
                + "Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding\n"
                + $"Style: Draw,{font},20,&H00FFFFFF,&H00FFFFFF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,0,0,7,0,0,0,1\n"
                + $"Style: T,{font},60,&H00FFFFFF,&H00FFFFFF,&H00000000,&H00000000,-1,0,0,0,100,100,0,0,1,0,0,7,0,0,0,1\n\n"
                + "[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n";
            var under = new StringBuilder(Head());
            var over = new StringBuilder(Head());
            var starts = Starts(p);
            const string pop = "\\fscx70\\fscy70\\t(0,260,\\fscx100\\fscy100)";

            void Shape(StringBuilder sb, double a, double b, string colour, string path, int fadeIn = 250, int alpha = 0) =>
                sb.AppendLine($"Dialogue: 0,{Ts(a)},{Ts(b)},Draw,,0,0,0,,{{\\an7\\pos(0,0)\\bord0\\shad0\\1c{C(colour)}\\1a&H{alpha:X2}&\\fad({fadeIn},150)\\p1}}{path}{{\\p0}}");
            void Text(StringBuilder sb, double a, double b, int x, int y, int an, int size, string colour, string text, int wrapW = 0, bool popIn = false)
            {
                // Wrapping follows the margins: the text box is wrapW wide, placed where \pos puts the text.
                int left = 0, right = 0;
                if (wrapW > 0)
                {
                    left = an is 1 or 4 or 7 ? x : an is 3 or 6 or 9 ? x - wrapW : x - wrapW / 2;
                    left = Math.Clamp(left, 0, W - 10);
                    right = Math.Max(0, W - left - wrapW);
                }
                sb.AppendLine($"Dialogue: 1,{Ts(a)},{Ts(b)},T,,{left},{right},0,,{{\\an{an}\\pos({x},{y})\\fs{size}\\1c{C(colour)}\\fad(220,150){(popIn ? pop : "")}}}{Esc(text)}");
            }

            for (var i = 0; i < p.Scenes.Count; i++)
            {
                var s = p.Scenes[i];
                var look = LookOf(s.Kind);
                double a = starts[i], b = starts[i] + s.Seconds;
                switch (s.Kind)
                {
                    case "question":
                        Shape(under, a, b, "FFE0CC", Circle(540, 1360, 690), 0);
                        if (s.Label != null)
                        {
                            Shape(over, a, b, "FFFFFF", Rect(60, 70, 830, 100, 50));
                            Shape(over, a, b, "F07A55", Circle(118, 120, 30));
                            Text(over, a, b, 168, 120, 4, 44, look.Ink, Banner);
                            Text(over, a + 0.2, b, 64, 245, 7, 50, look.Accent, s.Label);
                        }
                        Text(over, a + 0.35, b, 64, 310, 7, 118, look.Ink, s.Title ?? "", 950, true);
                        if (s.Bubble != null)
                        {
                            Shape(over, a + 0.9, b, "FFFFFF", Rect(620, 540, 400, 120, 46));
                            Text(over, a + 0.9, b, 820, 600, 5, 54, look.Ink, s.Bubble, 0, true);
                        }
                        break;
                    case "explain":
                    {
                        var n = Math.Max(1, s.Lines.Count);
                        var cardH = 150 + n * 115;
                        Shape(over, a, b, "FFFFFF", Rect(60, 70, 960, cardH, 56));
                        if (s.Label != null) Text(over, a + 0.1, b, 110, 115, 7, 46, look.Accent, s.Label);
                        for (var j = 0; j < s.Lines.Count; j++)
                        {
                            var t0 = a + 0.6 + j * 0.8; var y = 200 + j * 115;
                            Shape(over, t0, b, "FFE0CC", Rect(110, y, 90, 90, 26));
                            Shape(over, t0, b, "F07A55", Circle(155, y + 45, 18));
                            Text(over, t0, b, 230, y + 45, 4, 58, look.Ink, s.Lines[j], 760, true);
                        }
                        break;
                    }
                    case "remember":
                        if (s.Label != null)
                        {
                            Shape(over, a, b, "FFFFFF", Rect(60, 100, 330, 96, 48));
                            Text(over, a, b, 225, 148, 5, 46, "C4532F", s.Label);
                        }
                        Text(over, a + 0.3, b, 64, 230, 7, 112, look.Ink, s.Title ?? "", 950, true);
                        if (s.Lines.Count > 0)
                        {
                            var titleLines = Math.Max(1, (int)Math.Ceiling((s.Title ?? "").Length * 112 * 0.4 / 950));
                            Text(over, a + 1.0, b, 64, 250 + titleLines * 140 + 30, 7, 56, "FFF4E6", s.Lines[0], 950);
                        }
                        break;
                    case "closing":
                    {
                        Text(over, a + 0.2, b, 540, 640, 5, 70, "FFFFFF", s.Title ?? "", 950, true);
                        var cardH = 120 + s.Lines.Count * 96;
                        Shape(over, a + 0.5, b, "FFFFFF", Rect(54, 760, 972, cardH, 60));
                        for (var j = 0; j < s.Lines.Count; j++)
                        {
                            var first = j == 0; var last = j == s.Lines.Count - 1;
                            var colour = first ? "1E7F7A" : "12322F";
                            if (last) Shape(over, a + 0.7, b, "F07A55", Rect(110, 820 + j * 96 - 6, 860, 86, 30));
                            Text(over, a + 0.7 + j * 0.15, b, 540, 860 + j * 96, 5, first ? 42 : last ? 50 : 44, last ? "FFFFFF" : colour, s.Lines[j], 920);
                        }
                        break;
                    }
                }

                // What Memo says, in turn, in the bar at the bottom.
                if (s.Say.Count > 0)
                {
                    var from = a + 0.5; var span = Math.Max(1.2, (b - 0.2 - from) / s.Say.Count);
                    Shape(over, from, b, look.Bar, Rect(54, 1660, 972, 170, 44), 200);
                    for (var j = 0; j < s.Say.Count; j++)
                    {
                        var t0 = from + j * span; var t1 = j == s.Say.Count - 1 ? b : from + (j + 1) * span;
                        Text(over, t0, t1, 540, 1745, 5, s.Say[j].Length > 34 ? 50 : 58, look.BarInk, s.Say[j], 900);
                    }
                }
            }
            return (under.ToString(), over.ToString());
        }

        /// <summary>The ffmpeg arguments for the whole video.</summary>
        public static List<string> RenderArgs(MemoPlan p, string memoPng, string underAss, string overAss, string? logoPath, string? musicPath, string output)
        {
            var len = Length(p);
            var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-loop", "1", "-framerate", "30", "-i", memoPng };
            var next = 1;
            int logoIn = -1, musicIn;
            if (logoPath != null) { args.AddRange(new[] { "-i", logoPath }); logoIn = next++; }
            if (musicPath != null) args.AddRange(new[] { "-stream_loop", "-1", "-i", musicPath });
            else args.AddRange(new[] { "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo" });
            musicIn = next++;

            var f = new StringBuilder();
            var n = p.Scenes.Count;
            f.Append($"[0:v]format=rgba,split={n}");
            for (var i = 0; i < n; i++) f.Append($"[m{i}]");
            f.Append(';');
            string Ass(string path) => path.Replace("\\", "/").Replace(":", "\\:").Replace("'", "\\'");
            var starts = Starts(p);
            for (var i = 0; i < n; i++)
            {
                var s = p.Scenes[i];
                var look = LookOf(s.Kind);
                var (mw, mx, my) = MemoPlace(s.Kind);
                var d = s.Seconds;
                // Under-layer shapes are timed for the whole video; shift this scene's slice to its own clock.
                f.Append($"color=c={look.Bg}:s={W}x{H}:r=30:d={F(d)},setpts=PTS+{F(starts[i])}/TB,ass='{Ass(underAss)}',setpts=PTS-STARTPTS[bg{i}];");
                f.Append($"[m{i}]scale={mw}:-1,trim=duration={F(d)},setpts=PTS-STARTPTS[mm{i}];");
                // Memo slides up into place, then bounces gently.
                var y = $"{my}+max(0\\,(0.45-t))*500+14*sin(2*PI*t*1.1)";
                var x = $"{mx}+6*sin(2*PI*t*0.55)";
                f.Append($"[bg{i}][mm{i}]overlay=x='{x}':y='{y}':eval=frame:shortest=1,setpts=PTS+{F(starts[i])}/TB,ass='{Ass(overAss)}',setpts=PTS-STARTPTS,format=yuv420p,setsar=1[s{i}];");
            }
            var last = "s0"; var off = 0.0;
            for (var i = 1; i < n; i++)
            {
                off += p.Scenes[i - 1].Seconds - Cross;
                f.Append($"[{last}][s{i}]xfade=transition={(i % 2 == 1 ? "slideleft" : "fade")}:duration={F(Cross)}:offset={F(off)}[x{i}];");
                last = $"x{i}";
            }
            if (logoIn >= 0)
            {
                f.Append($"[{logoIn}:v]scale=170:-1,format=rgba,colorchannelmixer=aa=0.92[lg];");
                f.Append($"[{last}][lg]overlay=W-w-40:{H - 270}:format=auto[vo];");
            }
            else f.Append($"[{last}]null[vo];");
            var vol = p.Music?.Volume ?? 0.18;
            f.Append($"[{musicIn}:a]atrim=0:{F(len)},asetpts=PTS-STARTPTS,volume={F(musicPath == null ? 1 : vol * 2.2)},afade=t=in:d=0.8,afade=t=out:st={F(Math.Max(0, len - 1.5))}:d=1.5,aresample=48000[ao]");

            args.AddRange(new[] { "-filter_complex", f.ToString(), "-map", "[vo]", "-map", "[ao]",
                "-c:v", "libx264", "-preset", "veryfast", "-crf", "20", "-pix_fmt", "yuv420p", "-profile:v", "high", "-r", "30",
                "-c:a", "aac", "-b:a", "160k", "-ar", "48000", "-movflags", "+faststart", "-t", F(len), output });
            return args;
        }
    }
}
