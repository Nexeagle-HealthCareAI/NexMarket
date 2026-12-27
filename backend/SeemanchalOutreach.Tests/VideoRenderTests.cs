using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SeemanchalOutreach.Api.Services;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>Rendering a doctor video: the sound always comes out as plain stereo, whatever the phone recorded.</summary>
    public class VideoRenderTests
    {
        private static VideoPlan Plan() => new()
        {
            Keep = new() { new VideoCut { From = 0, To = 2.5 }, new VideoCut { From = 3, To = 5.5 } },
            Captions = new VideoCaptions { On = false },
            Hook = new VideoHook { Text = "किडनी की पथरी", Seconds = 1.5 },
            Ending = new VideoEnding { Lines = new() { "ग्लिसन अकबरी हॉस्पिटल", "OPD 10–4" }, Seconds = 2 },
            Logo = false,
            Shapes = new() { "9x16" },
            CleanVoice = true,
        };

        [Fact]
        public void The_sound_is_forced_to_plain_stereo_and_can_come_from_a_separate_file()
        {
            var args = VideoStudio.RenderArgs(Plan(), "in.mov", (720, 1280), "9x16", "s.ass", null, null, "out.mp4", "aud.wav");
            var graph = args[args.IndexOf("-filter_complex") + 1];
            Assert.Contains("aud.wav", args);
            Assert.Contains("[1:a]atrim", graph);
            Assert.DoesNotContain("[0:a]", graph);
            Assert.Contains("channel_layouts=stereo", graph);
            Assert.Equal("2", args[args.IndexOf("-ac") + 1]);

            var own = VideoStudio.RenderArgs(Plan(), "in.mov", (720, 1280), "9x16", "s.ass", null, null, "out.mp4");
            Assert.Contains("[0:a]atrim", own[own.IndexOf("-filter_complex") + 1]);
        }

        [Fact]
        public void A_clip_without_sound_gets_silence()
        {
            var a = VideoStudio.PlainAudioArgs("in.mov", false, 10, "a.wav");
            Assert.Contains(a, x => x.StartsWith("anullsrc"));
            var b = VideoStudio.PlainAudioArgs("in.mov", true, 10, "a.wav");
            Assert.Equal(new[] { "-ac", "2", "-ar", "48000" }, b.SkipWhile(x => x != "-ac").Take(4));
        }

        // Runs the real ffmpeg (skipped where it isn't installed) on a clip whose sound changes from stereo to mono
        // half-way, and on one with four channels and no layout, as iPhone and editing-app files can.
        [Theory]
        [InlineData("change")]
        [InlineData("unknown4")]
        [InlineData("silent")]
        public async Task Awkward_sound_still_renders(string kind)
        {
            if (!await Has("ffmpeg")) return;
            var dir = Path.Combine(Path.GetTempPath(), "vr-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var src = Path.Combine(dir, kind == "change" ? "src.ts" : "src.mov");
                await Make(kind, dir, src);
                var ass = Path.Combine(dir, "s.ass");
                var plan = Plan();
                await File.WriteAllTextAsync(ass, VideoStudio.Ass(plan, new List<VideoLine>(), "9x16", "hi"));
                var wav = Path.Combine(dir, "a.wav");
                var probe = await VideoStudio.ProbeAsync(src, CancellationToken.None);
                var (c1, e1) = await VideoStudio.RunAsync("ffmpeg", VideoStudio.PlainAudioArgs(src, probe?.HasAudio ?? true, 6, wav), TimeSpan.FromMinutes(2), CancellationToken.None);
                Assert.True(c1 == 0, e1);
                var outPath = Path.Combine(dir, "out.mp4");
                var (c2, e2) = await VideoStudio.RunAsync("ffmpeg", VideoStudio.RenderArgs(plan, src, (320, 640), "9x16", ass, null, null, outPath, wav), TimeSpan.FromMinutes(3), CancellationToken.None);
                Assert.True(c2 == 0, e2);
                var outProbe = await VideoStudio.ProbeAsync(outPath, CancellationToken.None);
                Assert.True(outProbe?.HasAudio);
                Assert.InRange(outProbe!.Value.Seconds, 4.5, 6);
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        }

        private static async Task Make(string kind, string dir, string src)
        {
            async Task Ff(params string[] a) { var (c, e) = await VideoStudio.RunAsync("ffmpeg", new[] { "-y", "-loglevel", "error" }.Concat(a), TimeSpan.FromMinutes(2), CancellationToken.None); Assert.True(c == 0, e); }
            switch (kind)
            {
                case "change":
                    var p1 = Path.Combine(dir, "p1.ts"); var p2 = Path.Combine(dir, "p2.ts");
                    await Ff("-f", "lavfi", "-i", "testsrc=s=320x640:d=3", "-f", "lavfi", "-i", "sine=f=300:d=3", "-ac", "2", "-ar", "48000", "-c:v", "libx264", "-c:a", "aac", "-f", "mpegts", p1);
                    await Ff("-f", "lavfi", "-i", "testsrc=s=320x640:d=3", "-f", "lavfi", "-i", "sine=f=500:d=3", "-ac", "1", "-ar", "44100", "-c:v", "libx264", "-c:a", "aac", "-f", "mpegts", p2);
                    await File.WriteAllBytesAsync(src, (await File.ReadAllBytesAsync(p1)).Concat(await File.ReadAllBytesAsync(p2)).ToArray());
                    break;
                case "unknown4":
                    var raw = Path.Combine(dir, "a.pcm");
                    await Ff("-f", "lavfi", "-i", "sine=f=300:d=6", "-ac", "4", "-f", "s16le", raw);
                    await Ff("-f", "lavfi", "-i", "testsrc=s=320x640:d=6", "-f", "s16le", "-ar", "44100", "-ac", "4", "-guess_layout_max", "0", "-i", raw, "-map", "0:v", "-map", "1:a", "-c:v", "libx264", "-c:a", "pcm_s16le", src);
                    break;
                default:
                    await Ff("-f", "lavfi", "-i", "testsrc=s=320x640:d=6", "-c:v", "libx264", src);
                    break;
            }
        }

        private static async Task<bool> Has(string exe)
        {
            try { var (c, _) = await VideoStudio.RunAsync(exe, new[] { "-version" }, TimeSpan.FromSeconds(20), CancellationToken.None); return c == 0; }
            catch (Exception) { return false; }
        }
    }
}
