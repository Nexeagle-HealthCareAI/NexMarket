using System;

namespace SeemanchalOutreach.Domain.Entities
{
    /// <summary>
    /// All contacts → Scratch report: a clinic, nursing home, medical store, lab, RMP, ambulance or shop whose number is
    /// listed publicly, with where it was found. Only business numbers offered to the public, never personal mobiles. The
    /// field team calls or visits; nobody here gets WhatsApp until WaConsent is set on the call.
    /// Status: review (found by Claude, not added yet) | new | interested | callback | not_interested | wrong | closed | partner
    /// </summary>
    public class ScratchContact
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = string.Empty;
        /// <summary>The person named on the listing (the doctor, the proprietor), when it names one.</summary>
        public string? Person { get; set; }
        /// <summary>doctor | nursing_home | pharmacy | lab | rmp | ambulance | shop | other</summary>
        public string Type { get; set; } = "other";
        /// <summary>91XXXXXXXXXX for a mobile, 0 and the STD code for a landline.</summary>
        public string Phone { get; set; } = string.Empty;
        public string? Phone2 { get; set; }
        public string? Address { get; set; }
        /// <summary>Town or block.</summary>
        public string? Town { get; set; }
        public string District { get; set; } = string.Empty;
        public string? State { get; set; }
        public string? Hours { get; set; }
        /// <summary>Where it was first found: "Justdial", "Bihar health facility list", "Clinic website", "Signboard photo"…</summary>
        public string Source { get; set; } = string.Empty;
        public string? SourceUrl { get; set; }
        /// <summary>Every place the same number was found, as JSON [{label,url,at}].</summary>
        public string? SourcesJson { get; set; }
        public string Status { get; set; } = "new";
        /// <summary>Agreed on a call to get WhatsApp updates from the hospital.</summary>
        public bool WaConsent { get; set; }
        public string? Note { get; set; }
        public string? OwnerId { get; set; }
        public DateOnly? NextOn { get; set; }
        public DateTime? CalledAt { get; set; }
        public Guid? RunId { get; set; }
        /// <summary>What happened, as JSON [{at,by,text}].</summary>
        public string? HistoryJson { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>A search the team asked for (Find more contacts): which districts, kinds of places and sources. Claude runs it.</summary>
    public class ScratchRun
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        /// <summary>Comma-separated.</summary>
        public string Districts { get; set; } = string.Empty;
        public string Kinds { get; set; } = string.Empty;
        public string Sources { get; set; } = string.Empty;
        /// <summary>requested | running | done | cancelled</summary>
        public string Status { get; set; } = "requested";
        public int Searched { get; set; }
        public int Total { get; set; }
        public int Found { get; set; }
        public int Added { get; set; }
        /// <summary>Per district and kind: JSON {"Purnia|pharmacy": 118, …}; -1 while searching.</summary>
        public string? ProgressJson { get; set; }
        public string? Note { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
