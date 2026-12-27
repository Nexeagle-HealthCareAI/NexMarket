using System;

namespace SeemanchalOutreach.Domain.Entities
{
    /// <summary>
    /// A piece of content work no other NexMarket screen makes by itself, added by hand to the Content tracker on Today: a
    /// shoot, a camp post, a print, a reel made on a phone. Platforms it must reach and where it went up are kept as JSON.
    /// </summary>
    public class ContentTask
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        /// <summary>shoot | post | reel | camp | print | other</summary>
        public string Kind { get; set; } = "other";
        public string Title { get; set; } = string.Empty;
        public string? Note { get; set; }
        /// <summary>When it is due (UTC).</summary>
        public DateTime DueAt { get; set; }
        /// <summary>agentId of the person who does it; "claude" when Claude does it.</summary>
        public string? Owner { get; set; }
        /// <summary>JSON list of platform keys it must reach (empty for a shoot).</summary>
        public string PlatformsJson { get; set; } = "[]";
        /// <summary>JSON list of marks: platform, link, who, through what (crm, app, claude), when.</summary>
        public string MarksJson { get; set; } = "[]";
        public bool Remind { get; set; } = true;
        public bool RepeatWeekly { get; set; }
        /// <summary>The task this one was repeated from.</summary>
        public Guid? RepeatOf { get; set; }
        public DateTime? DoneAt { get; set; }
        public string? DoneBy { get; set; }
        public string? DoneVia { get; set; }
        public DateTime? SkippedAt { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
