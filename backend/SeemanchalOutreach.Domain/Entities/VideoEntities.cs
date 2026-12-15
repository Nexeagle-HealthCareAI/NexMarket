using System;

namespace SeemanchalOutreach.Domain.Entities
{
    /// <summary>
    /// Brand Studio → Videos: a clip the team shot on a phone, edited by Claude through the connector and approved by the
    /// doctor before it goes out. The raw clip, its written-out sound (with timings), the edit plan and every rendered
    /// version are kept, so a change request makes a new version without losing the old one.
    /// Status: uploading | uploaded | transcribing | ready (written out, waiting for an edit plan) | rendering |
    /// review (versions to look at) | waiting (sent to the doctor) | sent_back | approved | scheduled | posted | failed.
    /// </summary>
    public class BrandVideo
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Title { get; set; } = string.Empty;
        /// <summary>The Brand Studio video script it was shot from, when there is one.</summary>
        public Guid? ScriptId { get; set; }
        /// <summary>hi | hinglish | en | bn | ur: what is spoken, for the written-out sound and the captions.</summary>
        public string Lang { get; set; } = "hi";
        /// <summary>doctor (shot on camera) | memo (the animated ambassador)</summary>
        public string Kind { get; set; } = "doctor";
        public string Status { get; set; } = "uploading";

        /// <summary>The raw clip in private storage, and its name and size as uploaded.</summary>
        public string? SourceKey { get; set; }
        public string SourceName { get; set; } = string.Empty;
        public long SourceBytes { get; set; }
        /// <summary>Chunks received so far while uploading.</summary>
        public int ChunksIn { get; set; }
        public double Seconds { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        /// <summary>Degrees the phone recorded the clip at (0, 90, 180, 270).</summary>
        public int Rotation { get; set; }

        /// <summary>Whisper's answer as JSON: text, segments and words with start and end seconds.</summary>
        public string? TranscriptJson { get; set; }
        /// <summary>The edit plan as JSON (VideoPlan): kept parts, captions, titles, name strip, ending, music, shapes.</summary>
        public string? PlanJson { get; set; }
        public int PlanVersion { get; set; }
        /// <summary>The rendered versions as JSON: each with number, plan version, shape, storage key, seconds and size.</summary>
        public string? VersionsJson { get; set; }
        /// <summary>What the team or the doctor asked to change, newest last, as JSON (who, when, text, done).</summary>
        public string? FeedbackJson { get; set; }
        /// <summary>Each platform's caption, title and tags as JSON, used when it is posted.</summary>
        public string? PostTextJson { get; set; }

        /// <summary>The version the doctor approved and the platforms and time it goes out at.</summary>
        public int? ApprovedVersion { get; set; }
        public string? ApprovedBy { get; set; }
        public DateTime? ApprovedAt { get; set; }
        public DateTime? ScheduledAt { get; set; }
        /// <summary>Platforms it goes to: youtube, youtube_short, instagram, facebook (comma separated).</summary>
        public string? Platforms { get; set; }
        /// <summary>Where it went up, as JSON (platform, link, id, when, error).</summary>
        public string? PostedJson { get; set; }
        /// <summary>Random 32-character key in the rendered files' public address, which the browser player, Instagram and Facebook fetch them from.</summary>
        public string ShareToken { get; set; } = Guid.NewGuid().ToString("N");

        public string? Note { get; set; }
        public string? Error { get; set; }
        /// <summary>When the worker last started on it, so a crash mid-way is picked up again.</summary>
        public DateTime? WorkStartedAt { get; set; }
        public int Attempts { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public string? CreatedByName { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
