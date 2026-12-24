using System;

namespace SeemanchalOutreach.Domain.Entities
{
    /// <summary>
    /// A QR health game people play on their phone without signing in (/g/&lt;slug&gt;). The questions are edited as a
    /// draft; the doctor's check copies them to <see cref="Published"/>, which is what players see.
    /// </summary>
    public class Game
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        /// <summary>The link: /g/&lt;slug&gt; (lower-case letters, digits, dashes).</summary>
        public string Slug { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        /// <summary>penalty (for now; myth and spin later)</summary>
        public string Template { get; set; } = "penalty";
        public string Specialty { get; set; } = "Urology";
        public string Language { get; set; } = "hi";
        /// <summary>Shown at the end: name, then one line each for degree, place and timings.</summary>
        public string DoctorName { get; set; } = string.Empty;
        public string DoctorLines { get; set; } = string.Empty;
        /// <summary>WhatsApp number for appointments, digits with the country code (919234606330).</summary>
        public string WhatsApp { get; set; } = string.Empty;
        public string WhatsAppText { get; set; } = string.Empty;
        public bool AskVillage { get; set; } = true;
        /// <summary>The draft questions as JSON: [{q, options[], answer, explain, scene}].</summary>
        public string Questions { get; set; } = "[]";
        /// <summary>What players see: a JSON copy of the game made when the doctor approved it. Null = never approved.</summary>
        public string? Published { get; set; }
        /// <summary>draft | review | live | paused</summary>
        public string Status { get; set; } = "draft";
        public string? ReviewedByName { get; set; }
        public DateTime? ReviewedAt { get; set; }
        public string? ReviewNote { get; set; }
        public string CreatedByName { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string UpdatedByName { get; set; } = string.Empty;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>One place a game's QR code goes (a banner, a standee, a camp, a WhatsApp share): /g/&lt;slug&gt;?p=&lt;code&gt;.</summary>
    public class GamePlace
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid GameId { get; set; }
        public string Code { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>One person playing a game once. No names or phone numbers; the village only if they chose to give it.</summary>
    public class GamePlay
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid GameId { get; set; }
        public string? Place { get; set; }
        public DateOnly Day { get; set; }
        public DateTime StartedAt { get; set; } = DateTime.UtcNow;
        public DateTime LastAt { get; set; } = DateTime.UtcNow;
        /// <summary>The option picked for each question so far, as JSON: [0, 2, 1]; -1 = not answered.</summary>
        public string Answers { get; set; } = "[]";
        public int Answered { get; set; }
        public int Score { get; set; }
        public int QuestionCount { get; set; }
        public bool Finished { get; set; }
        public bool WhatsApp { get; set; }
        /// <summary>Tapped "send to friends and family" at the end.</summary>
        public bool Shared { get; set; }
        public string? Village { get; set; }
    }
}
