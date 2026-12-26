using System;
using System.Collections.Generic;

namespace SeemanchalOutreach.Domain.Entities
{
    public class FieldAgent
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string AgentId { get; set; } = string.Empty;
        public string Phone { get; set; } = string.Empty;
        public string? Email { get; set; }
        public string Name { get; set; } = string.Empty;
        public string District { get; set; } = string.Empty;
        public string Block { get; set; } = string.Empty;
        public string Role { get; set; } = "field_rep";
        public string PasswordHash { get; set; } = string.Empty;
        public bool IsActive { get; set; } = true;

        // True for the seeded default admin and every onboarded agent (both start
        // on a system-issued password) — cleared once they successfully change it.
        public bool MustChangePassword { get; set; } = false;

        public string? PhotoUrl { get; set; }
        public string? Education { get; set; } // "Education Qualification"
        public string? PersonalDetails { get; set; } // free-text "about me" bio, distinct from the structured fields below
        public bool ProfileCompleted { get; set; } = false;

        // Structured identity/profile fields (admin-collected at onboarding, editable later
        // by the agent or an admin). Name stays the source of truth for display/JWT — kept in
        // sync from First/Middle/Last whenever they're set.
        public string? FirstName { get; set; }
        public string? MiddleName { get; set; }
        public string? LastName { get; set; }
        public DateTime? DateOfBirth { get; set; } // Age is derived from this, not stored
        public string? Gender { get; set; }
        public string? Address { get; set; }
        public string? Pincode { get; set; }
        public string? WorkExperience { get; set; } // "Prior Work Experience"
        public string? EmergencyContactName { get; set; }
        public string? EmergencyContactPhone { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        // When this person last had the CRM or the app open, and on what ("web" or "android") —
        // for "last seen" in chat. Written at most once a minute by the presence heartbeat.
        public DateTime? LastActiveAt { get; set; }
        public string? LastActiveOn { get; set; }
        /// <summary>The authenticator-app key, encrypted (null = no sign-in code).</summary>
        public string? MfaSecret { get; set; }
        /// <summary>When the sign-in code was turned on (null while it is only being set up).</summary>
        public DateTime? MfaEnabledAt { get; set; }
        /// <summary>Hashes of the unused backup codes, separated by commas.</summary>
        public string? MfaBackupHashes { get; set; }
        /// <summary>The language this person reads the app in: en, hi or bn.</summary>
        public string? Language { get; set; }
    }

    // One row per (AgentId, DeviceId) — lets an agent stay logged in on more than
    // one device at once. Token is stored hashed and rotated on every refresh, so
    // a stolen DB row alone can't be replayed as a live session token. A password
    // change deletes every row for the agent, revoking all devices at once.
    public class AgentRefreshToken
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string AgentId { get; set; } = string.Empty;
        public string DeviceId { get; set; } = string.Empty;
        public string TokenHash { get; set; } = string.Empty;
        public DateTime ExpiresAt { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        /// <summary>desktop | tablet | phone — a user can be signed in on one of each at a time.</summary>
        public string? DeviceType { get; set; }
        public string? UserAgent { get; set; }
        public string? Ip { get; set; }
        public DateTime? LastSeenAt { get; set; }
        /// <summary>Set when the session was ended by a newer sign-in on the same kind of device.</summary>
        public DateTime? RevokedAt { get; set; }
        public string? RevokedReason { get; set; }
    }

    public class Panchayat
    {
        public string PanchayatId { get; set; } = string.Empty; // UUID string — matches LocalPanchayat.id on the client
        public string LgdCode { get; set; } = string.Empty;
        public string Block { get; set; } = string.Empty;
        public string District { get; set; } = string.Empty;
        public string State { get; set; } = "Bihar";
        public string Name { get; set; } = string.Empty;
        public double? CentroidLat { get; set; }
        public double? CentroidLng { get; set; }
        // Where the centroid came from: villages (census villages matched to this panchayat),
        // hq-village (the census village carrying the panchayat's name) or block (block centre only).
        public string LocationSource { get; set; } = "block";
        // A pin an admin placed by hand — wins over everything else. Kept separate from the
        // centroid because the seeder rewrites the centroid on every start-up.
        public double? ManualLat { get; set; }
        public double? ManualLng { get; set; }
        public DateTime? ManualSetAt { get; set; }
        public string? ManualSetBy { get; set; }
        // Defaults true so every already-seeded/assigned panchayat keeps
        // working exactly as before — this only matters once an admin
        // deliberately curates a block's panchayats via "Manage Panchayat".
        public bool IsActiveForMarketing { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string CreatedBy { get; set; } = string.Empty;
    }

    public class FieldShift
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string ClientId { get; set; } = string.Empty;
        public string DeviceId { get; set; } = string.Empty;
        public string AgentId { get; set; } = string.Empty;
        public DateTime StartTime { get; set; }
        public DateTime? EndTime { get; set; }
        public double StartLat { get; set; }
        public double StartLng { get; set; }
        public double? EndLat { get; set; }
        public double? EndLng { get; set; }
        public DateTime ServerReceivedAt { get; set; } = DateTime.UtcNow;
    }

    public class FieldVisit
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string ClientId { get; set; } = string.Empty;
        public string DeviceId { get; set; } = string.Empty;
        public string AgentId { get; set; } = string.Empty;
        public string PanchayatId { get; set; } = string.Empty;
        public DateTime CheckInAt { get; set; }
        public DateTime? CheckOutAt { get; set; }
        public double CheckInLat { get; set; }
        public double CheckInLng { get; set; }
        public double? CheckOutLat { get; set; }
        public double? CheckOutLng { get; set; }
        public DateTime ServerReceivedAt { get; set; } = DateTime.UtcNow;
    }

    public class OutreachContact
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string ClientId { get; set; } = string.Empty;
        public string DeviceId { get; set; } = string.Empty;
        public string AgentId { get; set; } = string.Empty;
        public string PanchayatId { get; set; } = string.Empty;
        public string? ShiftId { get; set; } // ClientId of the shift this contact was added during
        public string Role { get; set; } = string.Empty; // asha_worker, rmp_doctor, ward_member, medicine_shop
        public string? Profession { get; set; } // free-text detail, mainly used when Role == prominent_person
        public string Name { get; set; } = string.Empty;
        public string? Phone { get; set; }
        public bool WhatsappAdded { get; set; }
        public bool CardGiven { get; set; }
        public string? PhotoUrl { get; set; }
        public bool IsImportant { get; set; } = false;

        // Patient-flow champion: the person in this panchayat who most helps patients reach
        // the hospital. Marked by an admin, manager or agent; at most a few per panchayat.
        // very_high | high | normal | low — set by the agent; null = not set (treated as normal).
        public string? Priority { get; set; }

        public bool IsChampion { get; set; }
        public string? ChampionNote { get; set; }
        public DateTime? ChampionSetAt { get; set; }
        public string? ChampionSetBy { get; set; }
        
        public bool AgentEscalated { get; set; } = false;
        public string? AgentEscalationNote { get; set; }
        public bool IsEscalationResolved { get; set; } = false;
        public string? AgentEscalationResolution { get; set; }
        
        public string Status { get; set; } = "Lead"; // Lead, Contacted, FollowUp, Converted, Closed
        public DateTime? FollowUpDate { get; set; }
        public string? Comments { get; set; }

        public double? Latitude { get; set; }
        public double? Longitude { get; set; }

        // Admin CRM engagement tracking (set from the contact profile page, not mobile sync)
        public string? Relation { get; set; } // Unknown, Supporter, Neutral, Opponent, Core Member
        public string? Complaints { get; set; }
        public string? Conflicts { get; set; }

        public DateTime CreatedAt { get; set; }
        public DateTime ServerReceivedAt { get; set; } = DateTime.UtcNow;

        // When Status/FollowUpDate/Comments last actually changed (admin edit or
        // agent sync) — lets a later-arriving sync from a stale queued outbox item
        // detect it's older than what's already on the server and skip clobbering
        // those fields instead of blindly overwriting them.
        public DateTime LastModifiedAt { get; set; } = DateTime.UtcNow;

        // Duplicate resolution properties
        public string? PotentialDuplicateOf { get; set; } // clientId of the contact this one was flagged against
        public bool IsMerged { get; set; } = false;
        public string? MergedIntoClientId { get; set; }
        public DateTime? DuplicateReviewedAt { get; set; } // set when dismissed as "not a duplicate"; left null while merged (IsMerged carries that state)

        // ─── Daily-calls / cycle calling (marketing team) ───
        public DateTime? NextCallAt { get; set; }          // when this partner is next due for a call (null = due now)
        public int CallAttempts { get; set; }              // consecutive missed attempts in the current cycle
        public string? LastCallOutcome { get; set; }       // connected | no_answer | call_later | wrong_number
        public DateTime? LastCalledAt { get; set; }
        public DateTime? LastConnectedAt { get; set; }
        public int? LastCallCycleNumber { get; set; }
        public bool NeedsVisit { get; set; }               // set after 3 missed calls: field agent should visit
        public bool PhoneInvalid { get; set; }             // marked "wrong number" by the call team
        public bool WhatsappOptOut { get; set; }           // replied STOP to a broadcast
        public string? ReferralCode { get; set; }          // on this partner's QR code / WhatsApp link: patients who use it are credited to them
    }

    public class ContactDocument
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string ClientId { get; set; } = string.Empty;
        public string DeviceId { get; set; } = string.Empty;
        public string ContactClientId { get; set; } = string.Empty;
        public string AgentId { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
        public string MimeType { get; set; } = string.Empty;
        public string? Label { get; set; }
        public double? ExifLatitude { get; set; }
        public double? ExifLongitude { get; set; }
        public DateTime? ExifCapturedAt { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime ServerReceivedAt { get; set; } = DateTime.UtcNow;
    }

    // Audit trail for OutreachContact.Status/Comments changes — written on every
    // create/update, from both the admin CRM pipeline and the field agent's mobile
    // sync. Referenced by OutreachContact.ClientId (not Id), matching how the rest
    // of the sync layer identifies contacts.
    public class ContactHistoryEntry
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string ContactClientId { get; set; } = string.Empty;
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;
        public string UpdatedBy { get; set; } = string.Empty;
        public string PreviousStatus { get; set; } = string.Empty;
        public string NewStatus { get; set; } = string.Empty;
        public DateTime? FollowUpDate { get; set; }
        public string? Comments { get; set; }
        public string? Complaints { get; set; }
        public string? Conflicts { get; set; }
    }

    public class PatientReferral
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string ClientId { get; set; } = string.Empty;
        public string DeviceId { get; set; } = string.Empty;
        public string ContactId { get; set; } = string.Empty; // client_id of contact
        public string AgentId { get; set; } = string.Empty;
        public string PatientName { get; set; } = string.Empty;
        public string Department { get; set; } = string.Empty;
        public string? Notes { get; set; }
        public string? ClientPhone { get; set; }
        public DateTime? ReferralDate { get; set; }
        // pending (= referred) | arrived | opd | admitted | procedure | discharged | lost
        // ("converted" is the older name for admitted and is still accepted.)
        public string Status { get; set; } = "pending";
        public int? PatientAge { get; set; }
        public string? PatientSex { get; set; }
        public bool Urgent { get; set; }
        public DateTime? ArrivedAt { get; set; }
        public DateTime? AdmittedAt { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
        public DateTime ServerReceivedAt { get; set; } = DateTime.UtcNow;
        /// <summary>The health camp the patient was referred from (DeviceId "crm-camp", ClientId "camp-{camp patient id}").</summary>
        public Guid? CampId { get; set; }
        /// <summary>The hospital health card the patient came with, when the desk linked one.</summary>
        public Guid? HealthCardId { get; set; }
        /// <summary>"appointment": a field agent booked the patient themself (no partner); null for a partner's referral.</summary>
        public string? Kind { get; set; }
        /// <summary>Where the patient lives (an appointment's panchayat, block and district).</summary>
        public string? PanchayatId { get; set; }
        public string? Block { get; set; }
        public string? District { get; set; }
        /// <summary>What the patient complains of, in their words. The agent can add it later.</summary>
        public string? Complaint { get; set; }
        public DateTime? ComplaintAt { get; set; }
    }

    /// <summary>
    /// Vitals and a sugar test a field agent took for a patient (an appointment or a referral), any number of times.
    /// Linked by the referral's ClientId, so it works before the referral itself reaches the server.
    /// </summary>
    public class PatientReading
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string ClientId { get; set; } = string.Empty;
        public string ReferralClientId { get; set; } = string.Empty;
        public string AgentId { get; set; } = string.Empty;
        public DateTime TakenAt { get; set; }
        public int? BpSystolic { get; set; }
        public int? BpDiastolic { get; set; }
        public int? Pulse { get; set; }
        public decimal? TempF { get; set; }
        public int? Spo2 { get; set; }
        public int? RespRate { get; set; }
        public decimal? WeightKg { get; set; }
        public decimal? HeightCm { get; set; }
        /// <summary>Blood sugar in mg/dL, and how it was taken: random | fasting | pp (after food).</summary>
        public int? Sugar { get; set; }
        public string? SugarKind { get; set; }
        public decimal? Hba1c { get; set; }
        public string? Note { get; set; }
        public DateTime ServerReceivedAt { get; set; } = DateTime.UtcNow;
    }

    public class TrajectoryPoint
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string ClientId { get; set; } = string.Empty;
        public string DeviceId { get; set; } = string.Empty;
        public string AgentId { get; set; } = string.Empty;
        public double Lat { get; set; }
        public double Lng { get; set; }
        public DateTime RecordedAt { get; set; }
        public double? AccuracyM { get; set; }
        public DateTime ServerReceivedAt { get; set; } = DateTime.UtcNow;
    }

    // A block-level task handed to a field agent — "go cover Kasba block". Kept as its own
    // history (rather than just overwriting FieldAgent.District/Block) so admins can see past
    // assignments, not just the current one. Progress (visited vs total panchayats) is derived
    // at read time from FieldVisit + Panchayat, not stored here.
    public class BlockAssignment
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string AgentId { get; set; } = string.Empty;
        public string District { get; set; } = string.Empty;
        public string Block { get; set; } = string.Empty;
        public string Status { get; set; } = "Active"; // Active | Completed | Cancelled
        // JSON array of PanchayatIds when a block is split between agents; null = the whole block.
        public string? PanchayatIdsJson { get; set; }
        public string? AssignedByAgentId { get; set; }
        public string? Notes { get; set; }
        public DateTime AssignedAt { get; set; } = DateTime.UtcNow;
        public DateTime? CompletedAt { get; set; }
    }

    public class SurveyQuestion
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string QuestionId { get; set; } = string.Empty; // e.g. "q1", "q2"
        public string Text { get; set; } = string.Empty; // The question text
        public string Type { get; set; } = "single"; // "single" | "multi" | "text"
        public string? OptionsJson { get; set; } // JSON array of options if Type == "single" or "multi"
        public string Section { get; set; } = string.Empty; // Group/Tab the question belongs to
        public bool IsOptional { get; set; } = false;
        public bool IsActive { get; set; } = true;
        public int Order { get; set; } = 0; // For sorting
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}
