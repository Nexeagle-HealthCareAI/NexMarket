using System;

namespace SeemanchalOutreach.Domain.Entities
{
    /// <summary>
    /// Page-level access for a dashboard role (Marketing manager, Hospital representative).
    /// Admin is never stored here — Admin always has full control.
    /// Level: 0 = no access, 1 = can view, 2 = can edit.
    /// </summary>
    public class RolePermission
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Role { get; set; } = string.Empty;
        public string PageKey { get; set; } = string.Empty;
        public int Level { get; set; }
        public string? UpdatedBy { get; set; }
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>A calling cycle: every partner is called once between StartDate and EndDate.</summary>
    public class CallCycle
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public int Number { get; set; }
        public DateTime StartDate { get; set; }   // UTC instant of the first day's start (IST midnight)
        public DateTime EndDate { get; set; }     // UTC instant of the last day's start (IST midnight)
        public DateTime? ClosedAt { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>One phone call made by the marketing team to a partner.</summary>
    public class CallLog
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string ContactClientId { get; set; } = string.Empty;
        public int CycleNumber { get; set; }
        public string CalledBy { get; set; } = string.Empty;        // AgentId of the caller
        public string Outcome { get; set; } = string.Empty;         // connected | no_answer | call_later | wrong_number
        public string? Responses { get; set; }                      // comma-separated response keys
        public string? Note { get; set; }
        public int Attempt { get; set; }
        public DateTime? CallBackAt { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>An amount the hospital owes a partner (camp support, travel, services).</summary>
    public class PartnerPayment
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string ContactClientId { get; set; } = string.Empty;
        public string Purpose { get; set; } = string.Empty;
        public string? Period { get; set; }
        public decimal Amount { get; set; }
        public string Status { get; set; } = "pending_approval";   // pending_approval | approved | paid | rejected
        public DateTime? DueDate { get; set; }
        public string? Notes { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string? ApprovedBy { get; set; }
        public DateTime? ApprovedAt { get; set; }
        public string? PaidBy { get; set; }
        public DateTime? PaidAt { get; set; }
        public string? PaymentReference { get; set; }
        /// <summary>The referred patient this service was for (travel with them, ambulance…), when it was for one.</summary>
        public string? ReferralClientId { get; set; }

        // Proof of payment, so nobody can dispute it: a UPI/bank screenshot from the office, or, for cash handed over by
        // the field agent, a photo with the person taken in the app (time and place recorded).
        public string? Method { get; set; }              // upi | bank | cash | cheque
        public string? ProofKey { get; set; }            // private file storage key
        public string? ProofMime { get; set; }
        public string? ProofKind { get; set; }           // screenshot | cash_photo | receipt
        public DateTime? ProofAt { get; set; }           // when the photo was taken / the proof added
        public double? ProofLat { get; set; }
        public double? ProofLng { get; set; }
        public string? ProofBy { get; set; }
        /// <summary>The field agent asked to hand this over in cash (they record it with a photo in the app).</summary>
        public string? CashAgentId { get; set; }
        /// <summary>The partner confirmed they got the money (recorded by their agent or the office).</summary>
        public DateTime? ReceivedConfirmedAt { get; set; }
        public string? ReceivedConfirmedBy { get; set; }
    }

    /// <summary>
    /// One amount the hospital billed a referred patient (OPD, admission, procedure, pharmacy, lab…) and what was
    /// collected, entered by the referral desk. Never deleted: a wrong entry is voided with a reason.
    /// </summary>
    public class ReferralBill
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string ReferralClientId { get; set; } = string.Empty;
        public string Kind { get; set; } = "ipd";            // opd | ipd | procedure | pharmacy | lab | other
        public decimal Amount { get; set; }                  // billed
        public decimal Collected { get; set; }               // received so far
        public string Scheme { get; set; } = "cash";         // cash | ayushman | insurance | govt_scheme | other
        public string? BillNumber { get; set; }
        public string? Note { get; set; }
        public DateTime BilledOn { get; set; } = DateTime.UtcNow;
        public string Status { get; set; } = "active";       // active | void
        public string? VoidReason { get; set; }
        public string? VoidedBy { get; set; }
        public DateTime? VoidedAt { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// What a field agent (an employee) earns for a referred patient, e.g. a fixed amount when the patient is admitted.
    /// Waits for an admin's approval, then is marked paid with a reference, like partner payments.
    /// </summary>
    public class AgentIncentive
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string AgentId { get; set; } = string.Empty;
        public string? ReferralClientId { get; set; }
        public decimal Amount { get; set; }
        public string Reason { get; set; } = string.Empty;
        public bool Auto { get; set; }                        // added by the incentive rule, not by hand
        public string Status { get; set; } = "pending_approval"; // pending_approval | approved | paid | rejected
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string? ApprovedBy { get; set; }
        public DateTime? ApprovedAt { get; set; }
        public string? PaidBy { get; set; }
        public DateTime? PaidAt { get; set; }
        public string? PaymentReference { get; set; }
        public string? Notes { get; set; }
    }

    public class Department
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = string.Empty;
        public bool IsActive { get; set; } = true;
        public int Order { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    public class Doctor
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = string.Empty;
        public Guid? DepartmentId { get; set; }
        public string? Qualification { get; set; }
        public string? OpdDays { get; set; }       // e.g. "Mon, Wed, Fri"
        public string? OpdTimings { get; set; }    // e.g. "10 am – 2 pm"
        public bool IsActive { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>Every stage change of a referral (who marked it, when).</summary>
    public class ReferralStatusEntry
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string ReferralClientId { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string? Note { get; set; }
        public string ChangedBy { get; set; } = string.Empty;
        public DateTime ChangedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>A WhatsApp message sent to many contacts at once.</summary>
    public class Broadcast
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Kind { get; set; } = "general_update";  // doctor_availability | schedule_change | camp_invite | general_update
        public string Title { get; set; } = string.Empty;
        public string Language { get; set; } = "hi";
        public string ParamsJson { get; set; } = "{}";
        public string AudienceJson { get; set; } = "{}";
        public string PreviewText { get; set; } = string.Empty;
        public int RecipientCount { get; set; }
        public DateTime? ScheduledAt { get; set; }
        public string Status { get; set; } = "scheduled";   // scheduled | sending | sent | failed | cancelled
        public string? Error { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? SentAt { get; set; }
        public int SentCount { get; set; }
        public int DeliveredCount { get; set; }
        public int ReadCount { get; set; }
        public int ReplyCount { get; set; }
        public int FailedCount { get; set; }
    }

    public class BroadcastRecipient
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid BroadcastId { get; set; }
        public string ContactClientId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Phone { get; set; } = string.Empty;
        public string Status { get; set; } = "queued";      // queued | sent | delivered | read | failed
        public string? ProviderMessageId { get; set; }
        public string? Error { get; set; }
        public DateTime? SentAt { get; set; }
        public DateTime? DeliveredAt { get; set; }
        public DateTime? ReadAt { get; set; }
        public DateTime? RepliedAt { get; set; }
    }

    /// <summary>
    /// A field agent's leave request. Urgent = today/tomorrow, for emergencies; holiday = planned.
    /// Both come out of one yearly allowance (Leave:YearlyAllowance, 24 days by default).
    /// Approved by an Admin or Marketing manager on the CRM.
    /// </summary>
    public class LeaveRequest
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string AgentId { get; set; } = string.Empty;
        public string Type { get; set; } = "holiday";        // urgent | holiday
        public DateOnly FromDate { get; set; }
        public DateOnly ToDate { get; set; }
        public bool HalfDay { get; set; }
        public decimal Days { get; set; }                     // working days, Sundays and holidays excluded
        public string Reason { get; set; } = string.Empty;
        public string Status { get; set; } = "pending";      // pending | approved | rejected | cancelled
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string? DecidedBy { get; set; }
        public DateTime? DecidedAt { get; set; }
        public string? DecisionNote { get; set; }
        public int FollowUpsMoved { get; set; }
    }

    /// <summary>
    /// A day's attendance set by hand on the CRM (by an admin or marketing manager) for anyone on the team. It wins over
    /// what the app or the CRM recorded for that day. Status: present | half | absent | leave | off.
    /// </summary>
    public class AttendanceMark
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string AgentId { get; set; } = string.Empty;
        public DateOnly Date { get; set; }
        public string Status { get; set; } = "present";
        /// <summary>For leave: casual | sick | urgent | holiday | unpaid.</summary>
        public string? LeaveType { get; set; }
        public string? Note { get; set; }
        public string MarkedBy { get; set; } = string.Empty;
        public string MarkedByName { get; set; } = string.Empty;
        public DateTime MarkedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// One row per person per India day they had the CRM or the app open: first and last heartbeat. Office staff who
    /// don't run shifts are counted present from this.
    /// </summary>
    public class ActivityDay
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string AgentId { get; set; } = string.Empty;
        public DateOnly Date { get; set; }
        public DateTime FirstAt { get; set; }
        public DateTime LastAt { get; set; }
        /// <summary>web | android | ios — where they were last.</summary>
        public string? On { get; set; }
    }

    /// <summary>A dated note on a partner, written by an agent in the app (or on the CRM).</summary>
    public class ContactNote
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string ClientId { get; set; } = string.Empty;  // idempotency key from the device
        public string ContactClientId { get; set; } = string.Empty;
        public string AgentId { get; set; } = string.Empty;
        public string Text { get; set; } = string.Empty;
        public string Source { get; set; } = "note";          // note | visit | revisit | call
        public DateTime CreatedAt { get; set; }
        /// <summary>Where the agent was when they wrote it (visits and revisits), from the phone's GPS.</summary>
        public double? Lat { get; set; }
        public double? Lng { get; set; }
        public double? AccuracyM { get; set; }
        public DateTime ServerReceivedAt { get; set; } = DateTime.UtcNow;
        /// <summary>When the agent last changed the comment from the app; the first wording is kept in <see cref="OriginalText"/>.</summary>
        public DateTime? EditedAt { get; set; }
        public string? OriginalText { get; set; }
    }

    /// <summary>One run of the AI analyst: what it was shown, what it said, and how it went.</summary>
    public class AiBriefing
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string CreatedBy { get; set; } = string.Empty;    // AgentId, or "auto" for the daily run
        public string Scope { get; set; } = "business";          // business | surveys
        public DateTime PeriodFrom { get; set; }
        public DateTime PeriodTo { get; set; }
        public string Model { get; set; } = string.Empty;
        public string Status { get; set; } = "running";           // running | ok | failed
        public string? Error { get; set; }
        public string? Health { get; set; }                       // good | watch | bad
        public string? Summary { get; set; }
        public string? ResultJson { get; set; }                   // the analyst's full answer
        public string? DataJson { get; set; }                     // the figures it was given
        public int ToolCalls { get; set; }
        public int TokensUsed { get; set; }
        public DateTime? FinishedAt { get; set; }
    }

    /// <summary>An issue, opportunity or planned action the analyst raised, tracked until someone closes it.</summary>
    public class AiItem
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Key { get; set; } = string.Empty;           // stable slug so the same issue isn't raised twice
        public string Kind { get; set; } = "issue";               // issue | opportunity | plan
        public string Scope { get; set; } = "business";          // business | surveys
        public string Title { get; set; } = string.Empty;
        public string Detail { get; set; } = string.Empty;
        public string? Area { get; set; }                         // e.g. "Thakurganj block", "ASHA workers", "Gynae"
        public string? Metric { get; set; }                       // the number it's watching, as text
        public string Severity { get; set; } = "medium";          // high | medium | low
        public string Status { get; set; } = "open";              // open | in_progress | done | dismissed
        public string? Owner { get; set; }                        // free text: a person or a role
        public DateOnly? DueDate { get; set; }
        public string? Trend { get; set; }                        // the analyst's latest read: better | same | worse | resolved
        public string? TrendNote { get; set; }
        public string? Note { get; set; }                         // the team's own note
        public Guid FirstBriefingId { get; set; }
        public Guid LastBriefingId { get; set; }
        public int TimesRaised { get; set; } = 1;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public string? UpdatedBy { get; set; }
        public DateTime? ClosedAt { get; set; }
    }

    /// <summary>A change an admin made to a survey response (an edit, or the copy kept when one is deleted).</summary>
    public class SurveyEdit
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid ResponseId { get; set; }
        public string Action { get; set; } = "edit";              // edit | delete
        public string ChangedBy { get; set; } = string.Empty;
        public DateTime ChangedAt { get; set; } = DateTime.UtcNow;
        public string BeforeJson { get; set; } = "{}";            // answers before (for delete: the whole response)
        public string? AfterJson { get; set; }
        public string? Summary { get; set; }                      // e.g. "Where patients go today: Purnea → Siliguri"
    }

    /// <summary>
    /// A job given to a field agent from Block assignments ("Visit these 3 panchayats and drop referral kits").
    /// One row per agent; tasks given to several agents at once share a GroupId.
    /// </summary>
    public class AgentTask
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid GroupId { get; set; }
        public string AgentId { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string? Detail { get; set; }
        public string Priority { get; set; } = "normal";          // high | normal | low
        public DateOnly? DueDate { get; set; }
        public string? District { get; set; }
        public string? Block { get; set; }
        public string? PanchayatIdsJson { get; set; }             // ["pid", …] — optional, panchayats in that block
        public string? ContactClientId { get; set; }              // optional partner
        public Guid? AiItemId { get; set; }                       // when made from an AI analyst action
        public string Status { get; set; } = "open";              // open | done | cancelled
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? SeenAt { get; set; }                     // first time the agent's app loaded it
        public DateTime? DoneAt { get; set; }
        public string? DoneNote { get; set; }
    }

    /// <summary>
    /// One change to one record (or a sign-in): who did it, from which device, and what changed.
    /// Written automatically when changes are saved; never edited.
    /// </summary>
    public class AuditLog
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public DateTime At { get; set; } = DateTime.UtcNow;
        public string ActorId { get; set; } = "system";      // agentId of the person, or "system"
        public string? ActorName { get; set; }
        public string? ActorRole { get; set; }
        public string Source { get; set; } = "system";       // crm | app | system
        public string? DeviceId { get; set; }
        public string? DeviceType { get; set; }              // desktop | tablet | phone
        public string? Ip { get; set; }
        public string? Request { get; set; }                 // e.g. "PUT /api/v1/partners/…/priority"
        public string Action { get; set; } = "update";       // create | update | delete | sign_in | sign_out | session_replaced | password_reset
        public string Entity { get; set; } = string.Empty;   // e.g. Partner, Referral, Visit
        public string? EntityId { get; set; }
        public string? Summary { get; set; }                 // a readable name: partner name, patient name, task title…
        public string? ChangesJson { get; set; }             // {"Priority":{"from":"normal","to":"high"}}
    }

    /// <summary>
    /// A chat: one per field agent with the office ("agent"), plus the whole-team group ("team").
    /// </summary>
    public class ChatThread
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Kind { get; set; } = "agent";          // agent | team | direct | merged (an old duplicate, kept but unused)
        public string? AgentId { get; set; }                 // Kind = agent: the agent; Kind = direct: one of the two people
        public string? PeerId { get; set; }                  // Kind = direct: the other person (AgentId < PeerId)
        public string? StartedBy { get; set; }               // Kind = direct: who opened it (an empty chat shows only to them)
        public string Title { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime LastMessageAt { get; set; } = DateTime.UtcNow;
        public string? LastPreview { get; set; }
    }

    /// <summary>One chat message: text, an optional file, and an optional tagged partner. Never edited or removed.</summary>
    public class ChatMessage
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string ClientId { get; set; } = string.Empty;  // idempotency key from the sender's device
        public Guid ThreadId { get; set; }
        public string SenderId { get; set; } = string.Empty;  // agentId of the person
        public string SenderName { get; set; } = string.Empty;
        public bool FromOffice { get; set; }                  // sent from the CRM
        public string? Text { get; set; }
        public string? ContactClientId { get; set; }          // tagged partner
        public string? ContactName { get; set; }
        public string? FileKey { get; set; }                  // private storage key; served only through the API
        public string? FileName { get; set; }
        public string? FileMime { get; set; }
        public long? FileSize { get; set; }
        public double? Lat { get; set; }
        public double? Lng { get; set; }
        public Guid? ReplyToId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>One person's emoji reaction to a chat message (👍, ✅, 🙏…). One row per person and emoji.</summary>
    public class ChatReaction
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid ThreadId { get; set; }
        public Guid MessageId { get; set; }
        public string UserId { get; set; } = string.Empty;
        public string UserName { get; set; } = string.Empty;
        public string Emoji { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>The message pinned at the top of a chat (at most one per chat), e.g. this week's targets.</summary>
    public class ChatPin
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid ThreadId { get; set; }
        public Guid MessageId { get; set; }
        public string PinnedBy { get; set; } = string.Empty;
        public string PinnedByName { get; set; } = string.Empty;
        public DateTime PinnedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// A voice or video call started from a chat (one-to-one, an agent's office chat, or a Field team huddle). The audio and
    /// video go through the hospital's own LiveKit server; only who, when and how long is kept here. Never recorded.
    /// </summary>
    public class CallSession
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid ThreadId { get; set; }
        public string Kind { get; set; } = "call";            // call (rings people) | huddle (Field team, people join)
        public bool Video { get; set; }
        public string Status { get; set; } = "ringing";       // ringing | active | ended | missed | declined
        public string StartedBy { get; set; } = string.Empty;
        public string StartedByName { get; set; } = string.Empty;
        public DateTime StartedAt { get; set; } = DateTime.UtcNow;
        public DateTime? AnsweredAt { get; set; }
        public DateTime? EndedAt { get; set; }
    }

    /// <summary>Someone invited to, or in, a call: when they were rung, joined and left.</summary>
    public class CallParticipant
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid CallId { get; set; }
        public string UserId { get; set; } = string.Empty;
        public string UserName { get; set; } = string.Empty;
        public DateTime InvitedAt { get; set; } = DateTime.UtcNow;
        public DateTime? JoinedAt { get; set; }
        public DateTime? LeftAt { get; set; }
        public bool Declined { get; set; }
    }

    /// <summary>
    /// A meeting planned in a chat: a group call at a set time for everyone in that chat. When the organiser turns
    /// AI notes on, what is said is turned into text as the meeting goes (the sound itself is never kept) and written up
    /// afterwards as minutes on the Team board.
    /// </summary>
    public class Meeting
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid ThreadId { get; set; }
        public string Title { get; set; } = string.Empty;
        public string? Agenda { get; set; }
        public DateTime StartsAt { get; set; }
        public int Minutes { get; set; } = 30;                    // planned length
        public bool Video { get; set; }
        public string Status { get; set; } = "scheduled";         // scheduled | live | done | cancelled | missed
        public Guid? CallId { get; set; }                          // the call it runs in, once someone has joined
        public bool AiNotes { get; set; }                          // being listened to for notes right now
        public string? NotesBy { get; set; }                       // who turned AI notes on
        public string NotesStatus { get; set; } = "none";         // none | listening | writing | ready | failed
        public string? NotesError { get; set; }
        public int NotesTries { get; set; }
        public string? Transcript { get; set; }                    // what was said, as text; office only
        public double AudioSeconds { get; set; }                   // how much has been listened to
        public string? Summary { get; set; }                       // the short version posted in the chat
        public Guid? DocId { get; set; }                           // the minutes in Plans & docs
        public DateTime? RemindedAt { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public string CreatedByName { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? StartedAt { get; set; }
        public DateTime? EndedAt { get; set; }
    }

    /// <summary>How far each person has read a chat (for unread counts and the blue ticks).</summary>
    public class ChatRead
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid ThreadId { get; set; }
        public string UserId { get; set; } = string.Empty;
        public bool IsOffice { get; set; }
        public DateTime LastReadAt { get; set; }
        public DateTime? LastSeenAt { get; set; }            // delivered: their app fetched messages up to here
    }

    /// <summary>
    /// One notification for one person: a chat message, an escalation, a new block, a task… Shown in the
    /// CRM bell and the app's inbox, and pushed to their phone. Never deleted; read when they open it.
    /// </summary>
    public class Notification
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string UserId { get; set; } = string.Empty;   // agentId of the person it is for
        public string Kind { get; set; } = "update";         // chat | team_chat | escalation | assignment | task | leave | referral | note
        public string Title { get; set; } = string.Empty;
        public string Body { get; set; } = string.Empty;
        public string? Link { get; set; }                    // chat:{threadId} | partner:{clientId} | referral:{clientId} | leave | tasks | assignments
        public string? RefId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? ReadAt { get; set; }
    }

    /// <summary>A phone that can receive push notifications (Firebase Cloud Messaging token).</summary>
    public class PushDevice
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string UserId { get; set; } = string.Empty;
        public string Token { get; set; } = string.Empty;
        public string Platform { get; set; } = "android";
        public string? DeviceId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime LastSeenAt { get; set; } = DateTime.UtcNow;
        public bool Enabled { get; set; } = true;
    }

    /// <summary>Which kinds of notification a person has turned off (they still land in the inbox, just without a push or sound).</summary>
    public class NotificationSetting
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string UserId { get; set; } = string.Empty;
        public string MutedKinds { get; set; } = string.Empty; // comma-separated kinds
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>A field job title (Marketing executive, Field officer…) that people can be onboarded with.</summary>
    public class FieldRole
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = string.Empty;
        public string? Description { get; set; }
        public bool IsActive { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string? CreatedBy { get; set; }
    }

    /// <summary>
    /// Someone who might become a patient: a WhatsApp message to the hospital, a scan of a partner's QR code,
    /// a camp sign-up, a phone call to the desk… One lead per phone number; a later enquiry reopens it.
    /// </summary>
    public class Lead
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = string.Empty;
        public string Phone { get; set; } = string.Empty;          // 91XXXXXXXXXX
        public string Source { get; set; } = "whatsapp";           // whatsapp | partner_qr | partner | ad | camp | missed_call | walk_in | desk | agent | web
        public string? SourceRef { get; set; }                     // the ad, camp name or referral code it came from
        public string? PartnerClientId { get; set; }               // the partner who sent them (QR code or a partner's own message)
        public string? Department { get; set; }
        public string Status { get; set; } = "new";                // new | contacted | appointment | arrived | admitted | lost
        public string? LostReason { get; set; }
        public string? OwnerId { get; set; }                       // agentId of the person handling it
        public string? Note { get; set; }                          // first message or what the caller asked for
        public string? LastMessage { get; set; }
        public int Unread { get; set; }
        public bool OptOut { get; set; }                           // asked not to be messaged
        /// <summary>The website page an enquiry was sent from (a path like /blogs/kidney-stones), when it came from the website.</summary>
        public string? LandingPage { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string? CreatedBy { get; set; }
        public DateTime? FirstResponseAt { get; set; }
        public DateTime LastActivityAt { get; set; } = DateTime.UtcNow;
        public DateTime? LastInboundAt { get; set; }               // WhatsApp free replies are allowed for 24h after this
        public DateTime? ClosedAt { get; set; }

        // ── Google Ads: which ad click this lead came from, and what has been sent back to Google ──
        /// <summary>Google's click ID (gclid) from the website address the person landed on, when they came from a Google ad.</summary>
        public string? Gclid { get; set; }
        public DateTime? GclidAt { get; set; }
        /// <summary>When "came to the hospital" (Arrived) and "Admitted" were sent to Google Ads as conversions.</summary>
        public DateTime? AdsArrivedSentAt { get; set; }
        public DateTime? AdsAdmittedSentAt { get; set; }

        // The day the person said they'll come (from 1HMS, the WhatsApp booking chat or the desk), and the reminders sent for it.
        /// <summary>The patient's 14-digit ABHA number (Ayushman Bharat Health Account), digits only, with their yes.</summary>
        public string? AbhaNumber { get; set; }
        /// <summary>The patient's ABHA address, e.g. name@abdm.</summary>
        public string? AbhaAddress { get; set; }
        /// <summary>When the patient agreed to share their ABHA with the hospital.</summary>
        public DateTime? AbhaConsentAt { get; set; }
        public DateOnly? VisitOn { get; set; }
        public string? VisitTime { get; set; }                     // HH:mm, if a time was given
        public string? VisitDoctor { get; set; }
        public DateTime? VisitSetAt { get; set; }
        public DateTime? RemindedEveAt { get; set; }               // the evening before
        public DateTime? RemindedMorningAt { get; set; }           // the morning of the visit

        // When the doctor wants them back ("come back in 2 weeks", "after the scan"), and the recall message sent for it.
        public DateOnly? FollowUpOn { get; set; }
        public string? FollowUpReason { get; set; }                // for the team; never sent to the patient
        public DateTime? FollowUpSetAt { get; set; }
        public DateTime? RecallSentAt { get; set; }

        // Deciding on an operation: advised | estimate | thinking | fixed | done | declined (null = none).
        public string? SurgeryStage { get; set; }
        public string? SurgeryWhat { get; set; }                   // e.g. "Stone removal"; for the team only
        public DateTime? SurgeryStageAt { get; set; }
        /// <summary>Why Google refused this lead's conversion, if it did (shown on Google → Setup).</summary>
        public string? AdsUploadError { get; set; }
    }

    /// <summary>What happened to a lead: status and owner changes, notes, calls. WhatsApp messages are in <see cref="WaMessage"/>.</summary>
    public class LeadActivity
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid LeadId { get; set; }
        public string Kind { get; set; } = "note";                 // created | status | owner | note | call | reopened | source
        public string Text { get; set; } = string.Empty;
        public string? By { get; set; }                            // agentId; null = system
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>One WhatsApp message to or from a person (not broadcasts, which are in BroadcastRecipient).</summary>
    public class WaMessage
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Phone { get; set; } = string.Empty;          // 91XXXXXXXXXX
        public Guid? LeadId { get; set; }
        public string Direction { get; set; } = "in";              // in | out
        public string Type { get; set; } = "text";                 // text | template | image | audio | document | location | button | other
        public string Text { get; set; } = string.Empty;
        public string? WaMessageId { get; set; }
        public string Status { get; set; } = "received";           // received | sent | delivered | read | failed
        public string? Error { get; set; }
        public string? SentBy { get; set; }                        // agentId for outgoing
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        /// <summary>What sent it: in | inbox | lead | auto | rule:{id} | followup | broadcast | test | resend</summary>
        public string Source { get; set; } = "in";
        public string? TemplateName { get; set; }
        public string? TemplateLanguage { get; set; }
        public string? ParamsJson { get; set; }                    // template values, so a failed one can be sent again
        public Guid? BroadcastId { get; set; }
    }

    /// <summary>
    /// One WhatsApp conversation per phone number: patients, partners, anyone who writes to (or gets a message from)
    /// the hospital's number. The WhatsApp inbox in the CRM lists these.
    /// </summary>
    public class WaConversation
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Phone { get; set; } = string.Empty;          // 91XXXXXXXXXX
        public string Name { get; set; } = string.Empty;
        public Guid? LeadId { get; set; }
        public string? PartnerClientId { get; set; }
        public string? AssignedTo { get; set; }                    // agentId
        public string Status { get; set; } = "open";               // open | done
        public int Unread { get; set; }
        public bool OptOut { get; set; }
        public string? LastMessage { get; set; }
        public string? LastDirection { get; set; }                 // in | out
        public DateTime LastMessageAt { get; set; } = DateTime.UtcNow;
        public DateTime? LastInboundAt { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        /// <summary>Short labels the desk and Claude put on the chat, comma separated, e.g. "intro-sent,waiting-day".</summary>
        public string? Labels { get; set; }
        /// <summary>What anyone handling the chat should know, kept short (staff and Claude both read and write it).</summary>
        public string? Notes { get; set; }
        public DateTime? NotesAt { get; set; }
        public string? NotesBy { get; set; }
    }

    /// <summary>
    /// A personal-data breach case (DPDP Rules, Rule 7): what happened, and when each step was done — contained, the
    /// Board told at once, the people affected told, the full report to the Board within 72 hours, closed.
    /// </summary>
    public class BreachCase
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Title { get; set; } = string.Empty;
        /// <summary>When the hospital became aware of it: the 72 hours count from here.</summary>
        public DateTime FoundAt { get; set; } = DateTime.UtcNow;
        public string? FoundBy { get; set; }
        public string? What { get; set; }
        public string? DataInvolved { get; set; }
        public int? PeopleAffected { get; set; }
        public string? LikelyHarm { get; set; }
        public string? Where { get; set; }
        public string? Cause { get; set; }
        public string? Measures { get; set; }
        public string? Responsible { get; set; }
        public string? Prevention { get; set; }
        public string? PeopleToldHow { get; set; }
        public string? Lessons { get; set; }
        public DateTime? ContainedAt { get; set; }
        public DateTime? BoardFirstAt { get; set; }
        public DateTime? PeopleToldAt { get; set; }
        public DateTime? BoardFullAt { get; set; }
        public DateTime? ClosedAt { get; set; }
        public string OpenedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// One consent event for a phone number: a yes or a no to a kind of use (whatsapp = service messages and reminders,
    /// marketing = broadcasts and offers, share = sharing with another centre of the chain), with how and when it was
    /// given. Rows are never changed; the latest row for a number and kind is the current answer (data protection rules).
    /// </summary>
    public class ConsentRecord
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Phone { get; set; } = string.Empty;           // 91XXXXXXXXXX
        public Guid? LeadId { get; set; }
        public string Kind { get; set; } = "whatsapp";              // whatsapp | marketing | share
        public bool Given { get; set; }
        public string Source { get; set; } = "desk";                // wrote_first | stop | desk | call | form | booking | import | erase
        public string? Note { get; set; }                           // what they said, or the notice shown
        public string? By { get; set; }                             // agentId; null = system
        public DateTime At { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// Someone the team has to phone back: made when a patient is told "the team will call", by the desk or by Claude.
    /// Stays on the Today page until someone marks it done; late ones are flagged to the desk.
    /// </summary>
    public class Callback
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Phone { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public Guid? LeadId { get; set; }
        /// <summary>Why to call, in one or two lines.</summary>
        public string Reason { get; set; } = string.Empty;
        public DateTime DueAt { get; set; }
        /// <summary>open | done | cancelled</summary>
        public string Status { get; set; } = "open";
        public string? AssignedTo { get; set; }
        /// <summary>What happened on the call (done) or why it was dropped (cancelled).</summary>
        public string? Outcome { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime? DoneAt { get; set; }
        public string? DoneBy { get; set; }
        /// <summary>When the desk was told this call is late (once).</summary>
        public DateTime? LateAlertAt { get; set; }
    }

    /// <summary>
    /// A person from a list someone uploaded in All contacts (e.g. the radiology register): a name and a number, kept under
    /// the list's name so a broadcast can go to "Radiology patients" alone. One row per number in each list.
    /// </summary>
    public class UploadedContact
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string ListName { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        /// <summary>10 digits.</summary>
        public string Phone { get; set; } = string.Empty;
        /// <summary>Who referred them, or any short note from the file.</summary>
        public string? Note { get; set; }
        public DateTime? LastVisitAt { get; set; }
        /// <summary>The person agreed to WhatsApp messages from the hospital. Without it a broadcast leaves them out unless asked.</summary>
        public bool Consent { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// A setting an admin changes from the CRM (WhatsApp connection, templates, messages…), so each hospital can set
    /// itself up without touching the server. Secrets (access token, app secret) are stored encrypted.
    /// A setting left empty here falls back to the server's configuration.
    /// </summary>
    public class AppSetting
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Key { get; set; } = string.Empty;           // e.g. whatsapp.phoneNumberId
        public string Value { get; set; } = string.Empty;         // "" = not set; secrets are "enc:v1:…"
        public bool IsSecret { get; set; }
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public string? UpdatedBy { get; set; }
    }

    /// <summary>A health camp the hospital runs in a village or town: the plan, who comes, and what was found.</summary>
    public class HealthCamp
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Title { get; set; } = string.Empty;
        /// <summary>Short code people send on WhatsApp ("Camp: KSB12") to book, and that is printed on the QR poster.</summary>
        public string Code { get; set; } = string.Empty;
        public string CampType { get; set; } = "general";      // general | eye | bone_joint | women | diabetes_bp | child | dental | heart | other
        public string? Departments { get; set; }               // comma-separated department names
        public string? Doctors { get; set; }                   // comma-separated doctor names
        public DateOnly Date { get; set; }
        public string StartTime { get; set; } = "09:00";
        public string EndTime { get; set; } = "14:00";
        public string? District { get; set; }
        public string? Block { get; set; }
        public string? PanchayatId { get; set; }
        public string? Venue { get; set; }
        public string? HostPartnerClientId { get; set; }       // the local partner hosting it (mukhiya, ASHA, school…)
        public string Status { get; set; } = "planned";        // planned | confirmed | done | cancelled
        public int Capacity { get; set; } = 150;               // pre-booking slots
        public int TargetRegistrations { get; set; } = 100;
        public int TargetReferrals { get; set; } = 15;
        public decimal Budget { get; set; }
        public decimal Spent { get; set; }
        /// <summary>The Marketing spend project whose money this camp is counted in (one project can hold several camps).</summary>
        public Guid? SpendProjectId { get; set; }
        public string? ChecklistJson { get; set; }             // the marketing plan: [{ "id", "phase", "text", "done", "doneBy", "doneAt" }]
        public string? Notes { get; set; }
        public string? Outcome { get; set; }                   // what went well / what to change, written after the camp
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>One person at a health camp: booked beforehand or walked in, what they came with, and what the doctor found.</summary>
    public class CampPatient
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid CampId { get; set; }
        public int Token { get; set; }                         // queue number on the day
        public string Name { get; set; } = string.Empty;
        public string? Phone { get; set; }                     // 91XXXXXXXXXX
        public int? Age { get; set; }
        public string? Sex { get; set; }                       // M | F | O
        public string? Village { get; set; }
        public string Source { get; set; } = "walk_in";        // prebooked | whatsapp | partner | agent | walk_in
        public string? PartnerClientId { get; set; }           // who brought or booked them
        public string? Slot { get; set; }                      // booked time, e.g. "10:30"
        public string Status { get; set; } = "booked";         // booked | attended | no_show | cancelled
        public DateTime? ArrivedAt { get; set; }
        public string? Complaint { get; set; }                 // in their words
        public string? Symptoms { get; set; }                  // comma-separated codes
        public string? Conditions { get; set; }                // suspected, comma-separated codes
        public int? BpSystolic { get; set; }
        public int? BpDiastolic { get; set; }
        public int? Sugar { get; set; }                        // random blood sugar, mg/dL
        public decimal? WeightKg { get; set; }
        public int? Spo2 { get; set; }
        public string? Advice { get; set; }
        public bool ReferToHospital { get; set; }
        public string? Department { get; set; }
        public bool Urgent { get; set; }
        public Guid? LeadId { get; set; }                      // the follow-up lead in the Leads inbox
        public bool Consent { get; set; }                      // agreed to their details being kept and to be contacted
        /// <summary>The field app's own id for a booking made on the phone, so sending it twice books once.</summary>
        public string? ClientId { get; set; }
        /// <summary>Where they live, when picked from the panchayat list (Village then holds its name).</summary>
        public string? PanchayatId { get; set; }
        public int? Pulse { get; set; }
        public decimal? TempF { get; set; }
        public string? SugarKind { get; set; }                 // random | fasting | pp
        /// <summary>Who last marked them arrived or not come, and from where (app | crm).</summary>
        public string? StatusBy { get; set; }
        public string? StatusVia { get; set; }
        public DateTime? StatusAt { get; set; }
        /// <summary>The token sent to them on WhatsApp by itself when an agent booked them: sent | failed | blocked.</summary>
        public string? WaStatus { get; set; }
        public string? WaError { get; set; }
        public string? CreatedBy { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>A kind of the hospital's own health card: what it costs, how long it lasts, who it covers and what it gives.</summary>
    public class HealthCardPlan
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = string.Empty;
        public decimal Price { get; set; }
        public int ValidMonths { get; set; } = 12;
        /// <summary>People the card covers, the holder included (1 = just the holder).</summary>
        public int MaxMembers { get; set; } = 1;
        public decimal OpdDiscountPct { get; set; }
        public decimal IpdDiscountPct { get; set; }
        public decimal LabDiscountPct { get; set; }
        public decimal PharmacyDiscountPct { get; set; }
        /// <summary>Free OPD visits while the card is valid (for everyone on it together).</summary>
        public int FreeOpdVisits { get; set; }
        /// <summary>Anything else it gives, one per line (e.g. "Free BP and sugar check every visit").</summary>
        public string? Extras { get; set; }
        public string Color { get; set; } = "#0a72d6";
        public bool Active { get; set; } = true;
        public int Order { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>A health card given to a person (and their family, if the plan covers more than one).</summary>
    public class HealthCard
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        /// <summary>Printed on the card, e.g. HC26-00042.</summary>
        public string Number { get; set; } = string.Empty;
        public Guid PlanId { get; set; }
        public string HolderName { get; set; } = string.Empty;
        /// <summary>10-digit mobile.</summary>
        public string? Phone { get; set; }
        public int? Age { get; set; }
        public string? Sex { get; set; }
        public string? Village { get; set; }
        public string? Block { get; set; }
        public string? District { get; set; }
        /// <summary>Family members on the card: [{ "name", "age", "relation" }].</summary>
        public string? MembersJson { get; set; }
        public DateOnly IssuedOn { get; set; }
        public DateOnly ValidTill { get; set; }
        /// <summary>camp | agent | desk | other</summary>
        public string Source { get; set; } = "desk";
        public Guid? CampId { get; set; }
        public Guid? CampPatientId { get; set; }
        /// <summary>The field agent who gave it (their credit).</summary>
        public string? AgentId { get; set; }
        public string? PartnerClientId { get; set; }
        /// <summary>active | cancelled (expired is worked out from ValidTill).</summary>
        public string Status { get; set; } = "active";
        public string? CancelReason { get; set; }
        public int Renewals { get; set; }
        public string? Note { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public string CreatedByName { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>Money received for a card: when it was given, or renewed.</summary>
    public class HealthCardPayment
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid CardId { get; set; }
        /// <summary>issue | renewal</summary>
        public string Kind { get; set; } = "issue";
        public decimal Amount { get; set; }
        public DateOnly On { get; set; }
        /// <summary>cash | upi | bank | free</summary>
        public string? Mode { get; set; }
        public string By { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>A visit made with a card: what was billed, the discount the card gave, and whether it was a free OPD visit.</summary>
    public class HealthCardUse
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid CardId { get; set; }
        public DateOnly On { get; set; }
        /// <summary>opd | ipd | procedure | lab | pharmacy | other</summary>
        public string Kind { get; set; } = "opd";
        /// <summary>Who on the card came (empty = the holder).</summary>
        public string? MemberName { get; set; }
        /// <summary>The bill before the card's discount.</summary>
        public decimal BillAmount { get; set; }
        public decimal Discount { get; set; }
        public bool FreeVisit { get; set; }
        public string? ReferralClientId { get; set; }
        public string? Note { get; set; }
        public string By { get; set; } = string.Empty;
        public string ByName { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public bool Removed { get; set; }
    }

    /// <summary>
    /// One line of the disease register: how many people of one age group and gender, from one place, were seen with one
    /// disease or complaint on one day (at a health camp or elsewhere). No names or phone numbers: it is for spotting patterns.
    /// </summary>
    public class DiseaseRecord
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public DateOnly Date { get; set; }
        public string? ConditionCode { get; set; }             // a CampBook condition code when the disease matches one
        public string Disease { get; set; } = string.Empty;    // as shown: the condition's name, or what was typed
        public string AgeBand { get; set; } = "unknown";       // 0-5 | 6-14 | 15-29 | 30-44 | 45-59 | 60+ | unknown
        public string Sex { get; set; } = "U";                 // M | F | O | U (not recorded)
        public string? District { get; set; }
        public string? Block { get; set; }
        public string? PanchayatId { get; set; }
        public string? Panchayat { get; set; }                 // the name as entered when it didn't match a known panchayat
        public int Count { get; set; } = 1;
        // Readings for one person (only on rows with Count 1), as on the printed camp sheet. All optional.
        public int? BpSystolic { get; set; }                   // mmHg
        public int? BpDiastolic { get; set; }
        public int? Sugar { get; set; }                        // random blood sugar, mg/dL
        public decimal? WeightKg { get; set; }
        public decimal? HeightCm { get; set; }
        public int? Spo2 { get; set; }                         // %
        public int? Pulse { get; set; }                        // beats a minute
        public decimal? TempF { get; set; }                    // °F (°C typed in is turned into °F)
        public Guid? CampId { get; set; }
        public string Source { get; set; } = "grid";           // grid | upload
        public Guid? BatchId { get; set; }                     // rows saved together (one upload or one Save)
        public string Status { get; set; } = "active";         // active | removed
        public string? RemovedBy { get; set; }
        public DateTime? RemovedAt { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// A post the hospital put out: fetched from the Facebook Page and Instagram account (with reach and engagement), or
    /// logged by hand for WhatsApp Status, Channel or groups, which Meta does not let software read.
    /// </summary>
    public class SocialPost
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Channel { get; set; } = "facebook";       // facebook | instagram | whatsapp_status | whatsapp_channel | whatsapp_group | other
        public string? ExternalId { get; set; }                 // Meta's post / media id (null for posts logged by hand)
        public string Source { get; set; } = "synced";          // synced | manual
        public string? Text { get; set; }
        public string? MediaType { get; set; }                  // photo | video | reel | carousel | text | link | story
        public string? Permalink { get; set; }
        public string? ThumbnailUrl { get; set; }
        public DateTime PostedAt { get; set; }
        public int? Reach { get; set; }
        public int? Views { get; set; }
        public int? Likes { get; set; }
        public int? Comments { get; set; }
        public int? Shares { get; set; }
        public int? Saves { get; set; }
        public int? Clicks { get; set; }
        public DateTime? MetricsAt { get; set; }
        public string? Topic { get; set; }                      // a department or theme, for "which topics work"
        public string? Note { get; set; }
        public string Status { get; set; } = "active";         // active | removed
        public string? CreatedBy { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// A Facebook and Instagram ad made in Social → Ads: kept as a draft here, then sent to the ad account as one
    /// campaign, one ad set and one ad. The ad account's own campaigns are read from Meta and not kept here.
    /// </summary>
    public class MetaAd
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = string.Empty;
        /// <summary>whatsapp | form | calls | web</summary>
        public string Goal { get; set; } = "whatsapp";
        /// <summary>[{ "name": "Purnia", "lat": 25.77, "lng": 87.47, "km": 25 }]</summary>
        public string PlacesJson { get; set; } = "[]";
        public int AgeMin { get; set; } = 25;
        /// <summary>65 means 65 and over.</summary>
        public int AgeMax { get; set; } = 65;
        /// <summary>Comma-separated: hi, en.</summary>
        public string Languages { get; set; } = "hi,en";
        public string Text { get; set; } = string.Empty;
        public string? Headline { get; set; }
        /// <summary>The Lead Ads form, for a form goal.</summary>
        public string? FormId { get; set; }
        public string? FormName { get; set; }
        /// <summary>The website page a web ad opens.</summary>
        public string? PagePath { get; set; }
        /// <summary>The number a call ad rings, with country code (+91…).</summary>
        public string? Phone { get; set; }
        public string? MediaKey { get; set; }
        public string? MediaType { get; set; }
        public string? MediaName { get; set; }
        public string? MediaToken { get; set; }
        public string? MediaUrl { get; set; }
        /// <summary>Whole rupees (or the account's currency) per day.</summary>
        public int DailyBudget { get; set; } = 500;
        public DateOnly? StartOn { get; set; }
        public DateOnly? EndOn { get; set; }
        /// <summary>draft | publishing | published | failed</summary>
        public string Status { get; set; } = "draft";
        public string? Error { get; set; }
        public string? CampaignId { get; set; }
        public string? AdSetId { get; set; }
        public string? AdId { get; set; }
        public string? CreativeId { get; set; }
        /// <summary>The tracked code given when it was published.</summary>
        public Guid? LinkId { get; set; }
        /// <summary>The Publish post it was made from.</summary>
        public Guid? HubPostId { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? PublishedAt { get; set; }
        public string? PublishedBy { get; set; }
    }

    /// <summary>
    /// An automatic rule on the ad account, checked each morning against patients in the CRM: pause a campaign that
    /// costs too much per patient, raise the budget of one that costs little, or tell someone when one spends with no leads.
    /// </summary>
    public class MetaAdRule
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        /// <summary>pause | raise | alert</summary>
        public string Kind { get; set; } = "pause";
        public bool IsOn { get; set; } = true;
        /// <summary>One campaign, or null for every running campaign.</summary>
        public string? CampaignId { get; set; }
        public string? CampaignName { get; set; }
        /// <summary>Spent at least this much in the window before the rule looks at it.</summary>
        public int MinSpend { get; set; } = 3000;
        /// <summary>pause: more than this per patient. raise: less than this per patient.</summary>
        public int CostPerPatient { get; set; } = 2500;
        public int WindowDays { get; set; } = 7;
        /// <summary>raise: by this percent.</summary>
        public int RaisePercent { get; set; } = 20;
        /// <summary>raise: never above this per day.</summary>
        public int RaiseCap { get; set; } = 1000;
        public DateTime? LastRunAt { get; set; }
        public string? LastAction { get; set; }
        public DateTime? LastActionAt { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>Something done to a campaign from NexMarket: switched on or off, budget changed, published, or a rule's action.</summary>
    public class MetaAdChange
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string CampaignId { get; set; } = string.Empty;
        public string? CampaignName { get; set; }
        /// <summary>status | budget | publish | rule | alert</summary>
        public string Kind { get; set; } = "status";
        public string Text { get; set; } = string.Empty;
        public string By { get; set; } = string.Empty;
        public Guid? RuleId { get; set; }
        public DateTime At { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// A post written once in Social → Publish and sent to several platforms. Each platform it goes to is a
    /// <see cref="SocialHubTarget"/>, with its own text, tracked link and result.
    /// </summary>
    public class SocialHubPost
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        /// <summary>The main text; a platform's own text, when set, replaces it there.</summary>
        public string Body { get; set; } = string.Empty;
        /// <summary>A department or theme, as in All posts.</summary>
        public string? Topic { get; set; }
        /// <summary>The Keywords topic it is about.</summary>
        public Guid? TopicId { get; set; }
        /// <summary>website | whatsapp | none: what the tracked link at the end of each post opens.</summary>
        public string LinkTo { get; set; } = "website";
        /// <summary>The website page the link opens ("/urology"), or null for the home page.</summary>
        public string? PagePath { get; set; }
        /// <summary>The picture, in private storage.</summary>
        public string? MediaKey { get; set; }
        public string? MediaType { get; set; }
        public string? MediaName { get; set; }
        /// <summary>Random key in the picture's public address, which Instagram, Threads and Google fetch it from.</summary>
        public string? MediaToken { get; set; }
        /// <summary>That public address, saved when the picture is added (the worker has no request to build it from).</summary>
        public string? MediaUrl { get; set; }
        /// <summary>When it goes out; null while it is a draft.</summary>
        public DateTime? ScheduledAt { get; set; }
        /// <summary>draft | scheduled | sending | sent (each platform's result is on its target)</summary>
        public string Status { get; set; } = "draft";
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>One platform a <see cref="SocialHubPost"/> goes to.</summary>
    public class SocialHubTarget
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid PostId { get; set; }
        /// <summary>x | linkedin | threads | telegram | facebook | instagram | gbp | reddit | quora | substack | sharechat</summary>
        public string Platform { get; set; } = string.Empty;
        /// <summary>direct (NexMarket posts it) | assisted (NexMarket prepares it, a person posts it and pastes the link back).</summary>
        public string Mode { get; set; } = "direct";
        /// <summary>This platform's own text; null uses the post's.</summary>
        public string? Text { get; set; }
        /// <summary>Title, for Reddit and Substack.</summary>
        public string? Title { get; set; }
        /// <summary>Where on the platform: a subreddit, a Substack address or a Quora question.</summary>
        public string? Place { get; set; }
        /// <summary>draft | queued | posting | todo (waiting for a person) | posted | failed | skipped</summary>
        public string Status { get; set; } = "draft";
        public string? ExternalId { get; set; }
        public string? Url { get; set; }
        public string? Error { get; set; }
        public int Attempts { get; set; }
        public DateTime? PostedAt { get; set; }
        public string? PostedBy { get; set; }
        /// <summary>The tracked link made for it, so leads from this post are credited to it.</summary>
        public Guid? LinkId { get; set; }
        /// <summary>Its row in All posts.</summary>
        public Guid? SocialPostId { get; set; }
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// One number for one day from one of the hospital's Google accounts, fetched by NexMarket itself: Business Profile
    /// (calls, direction requests, views), Search Console, GA4, YouTube or Google Ads. Totals only, never people.
    /// </summary>
    public class ChannelMetric
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public DateOnly Date { get; set; }
        public string Source { get; set; } = "gbp";              // gbp | gsc | ga4 | youtube | google_ads
        public string Account { get; set; } = "";                // location, property, site, channel or customer id
        public string Dimension { get; set; } = "";              // "" = the day's total; "channel:Organic Search", "campaign:123", "query:…", "keyword:…"
        public string? Label { get; set; }                       // what to show for the dimension (campaign name, …)
        public string Metric { get; set; } = "";                 // calls | directions | website_clicks | views | sessions | clicks | impressions | cost | …
        public decimal Value { get; set; }
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>A review left on the hospital's Google Business Profile, with the hospital's reply (written in Google or from the CRM).</summary>
    public class GoogleReview
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string ReviewName { get; set; } = "";             // accounts/…/locations/…/reviews/… (Google's id)
        public string Location { get; set; } = "";               // locations/…
        public string? ReviewerName { get; set; }
        public int Stars { get; set; }
        public string? Comment { get; set; }
        public DateTime PostedAt { get; set; }
        public DateTime? ReviewUpdatedAt { get; set; }
        public string? ReplyText { get; set; }
        public DateTime? RepliedAt { get; set; }
        public string? RepliedBy { get; set; }                   // CRM user who replied from NexMarket (null = replied in Google)
        public DateTime SyncedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// An occasional field survey: an area drawn on the map in the CRM, given to chosen people (agents, HR, anyone), who walk
    /// or ride it in the app, trace the route (coloured by road type) and mark spots (chowks, crossroads, banner places…),
    /// and answer a separate set of questions.
    /// </summary>
    public class FieldSurvey
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Title { get; set; } = string.Empty;
        public string? Instructions { get; set; }
        public string AreaJson { get; set; } = "[]";              // [[lng,lat], …] ring of the drawn area
        public string SpotTypesJson { get; set; } = "[]";         // ["Chowk", "Crossroad", …]
        public string RoadTypesJson { get; set; } = "[]";         // ["Village main road", …]
        public string QuestionsJson { get; set; } = "[]";         // [{ id, text, type: text|number|yesno|choice|multi, options, required }]
        public string Status { get; set; } = "active";            // draft | active | closed
        public DateOnly? DueDate { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? ClosedAt { get; set; }
        /// <summary>The office's cover plan for the area: next (cover it next) | planned | covered. Null = not planned yet.</summary>
        public string? CoverState { get; set; }
        public DateTime? CoveredAt { get; set; }
        public string? CoveredBy { get; set; }
        /// <summary>When a covered area should be covered again (then it shows as due).</summary>
        public DateOnly? NextCoverOn { get; set; }
        /// <summary>A note about the area written on the map (what is there, what to watch for).</summary>
        public string? PlanNote { get; set; }
    }

    /// <summary>One person given a field survey, their progress, and their answers to its questions.</summary>
    public class FieldSurveyAssignee
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid SurveyId { get; set; }
        public string AgentId { get; set; } = string.Empty;
        public string Status { get; set; } = "assigned";           // assigned | started | submitted
        public DateTime AssignedAt { get; set; } = DateTime.UtcNow;
        public DateTime? StartedAt { get; set; }
        public DateTime? SubmittedAt { get; set; }
        public DateTime? LastSyncAt { get; set; }
        public string? AnswersJson { get; set; }                   // { questionId: answer }
        public DateTime? AnswersAt { get; set; }
        /// <summary>This person's own part of the area ("North zone"), when the area is split between people.</summary>
        public string? ZoneName { get; set; }
        public string? ZoneJson { get; set; }                      // [[lng,lat], …] ring inside the survey's area
    }

    /// <summary>A stretch of route traced in the app on one road type (a new stretch starts when the road type changes or after a pause).</summary>
    public class FieldSurveyTrack
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string ClientId { get; set; } = string.Empty;
        public Guid SurveyId { get; set; }
        public string AgentId { get; set; } = string.Empty;
        public string? RoadType { get; set; }
        public string PointsJson { get; set; } = "[]";            // [[lat,lng,accuracyM,unixMs], …]
        public int PointCount { get; set; }
        public double DistanceM { get; set; }
        public DateTime StartedAt { get; set; }
        public DateTime? EndedAt { get; set; }
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>A place marked on the map during a field survey: a chowk, crossroad, banner place… with its name, road type, note and photo.</summary>
    public class FieldSurveySpot
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string ClientId { get; set; } = string.Empty;
        public Guid SurveyId { get; set; }
        public string AgentId { get; set; } = string.Empty;
        public string Type { get; set; } = "Other";
        public string? Name { get; set; }
        public string? RoadType { get; set; }
        public double Lat { get; set; }
        public double Lng { get; set; }
        public double? AccuracyM { get; set; }
        public string? Note { get; set; }
        public string? PhotoKey { get; set; }
        public string? PhotoMime { get; set; }
        public DateTime TakenAt { get; set; }
        public bool Removed { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        /// <summary>Office check: ok (looked at and fine) | distinct (looked like a duplicate, but isn't).</summary>
        public string? ReviewState { get; set; }
        public string? ReviewedBy { get; set; }
        public DateTime? ReviewedAt { get; set; }
        /// <summary>Set when the office merged this spot into another one (the same place marked twice); hidden from then on.</summary>
        public Guid? MergedIntoId { get; set; }
        /// <summary>The hoarding place or partner made from this spot.</summary>
        public Guid? HoardingId { get; set; }
        public Guid? ContactId { get; set; }
    }

    /// <summary>A card on the team board: a piece of work the office team plans, does and finishes.</summary>
    public class WorkCard
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public int Number { get; set; }                            // #12, easy to say out loud
        public string Title { get; set; } = string.Empty;
        public string? Description { get; set; }
        public string Status { get; set; } = "todo";              // idea | todo | doing | review | done
        public double Order { get; set; }                          // position inside its column
        public string Priority { get; set; } = "normal";          // urgent | high | normal | low
        public DateOnly? DueDate { get; set; }
        public string AssigneesJson { get; set; } = "[]";          // ["agentId", …]
        public string LabelsJson { get; set; } = "[]";             // ["camp", "social", …]
        public string? Project { get; set; }                       // a bigger piece of work the card belongs to
        public string ChecklistJson { get; set; } = "[]";          // [{ id, text, done }]
        public string? Link { get; set; }
        public string Repeat { get; set; } = "none";              // none | daily | weekdays | weekly | monthly
        public Guid? RepeatOf { get; set; }                        // the card this one was made from
        public Guid? ParentId { get; set; }                        // a sub-task's parent card (one level only)
        public int CommentCount { get; set; }
        public bool Archived { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? StartedAt { get; set; }
        public DateTime? DoneAt { get; set; }
        public string? DoneBy { get; set; }
        // ─── Issue tracking (Jira-style) ───
        /// <summary>epic | feature | story | task | bug | subtask. Epic › feature › story/task/bug › sub-task.</summary>
        public string Type { get; set; } = "task";
        public DateOnly? StartDate { get; set; }
        public int? StoryPoints { get; set; }
        /// <summary>Original estimate, and the time logged so far (sum of the work log), in minutes.</summary>
        public int? EstimateMinutes { get; set; }
        public int SpentMinutes { get; set; }
        /// <summary>The sprint it is planned in; null = the backlog.</summary>
        public Guid? SprintId { get; set; }
        /// <summary>Its place in the backlog and sprint lists (the board's columns use Order).</summary>
        public double Rank { get; set; }
        /// <summary>Who reported it (defaults to whoever made it).</summary>
        public string? Reporter { get; set; }
        /// <summary>Bugs: blocker | critical | major | minor | trivial, and how to see it happen.</summary>
        public string? Severity { get; set; }
        public string? Environment { get; set; }
        public string? Steps { get; set; }
        public string? Expected { get; set; }
        public string? Actual { get; set; }
        /// <summary>Stories, features and epics: what "done" means.</summary>
        public string? Acceptance { get; set; }
        public string WatchersJson { get; set; } = "[]";
        /// <summary>When done: done | wont_do | duplicate | cannot_reproduce.</summary>
        public string? Resolution { get; set; }
    }

    /// <summary>A sprint: a fixed stretch of time with the issues the team commits to finish in it.</summary>
    public class WorkSprint
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = string.Empty;
        public string? Goal { get; set; }
        public DateOnly? StartDate { get; set; }
        public DateOnly? EndDate { get; set; }
        public string Status { get; set; } = "planned";           // planned | active | closed
        /// <summary>When it was started: the issues and points committed then (for the burndown and velocity).</summary>
        public int? CommittedPoints { get; set; }
        public int? CompletedPoints { get; set; }
        public int? CompletedIssues { get; set; }
        public DateTime? StartedAt { get; set; }
        public DateTime? ClosedAt { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>Two issues linked: From blocks To, From relates to To, From duplicates To, From clones To.</summary>
    public class WorkCardLink
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid FromId { get; set; }
        public Guid ToId { get; set; }
        public string Kind { get; set; } = "relates";             // blocks | relates | duplicates | clones
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>A document linked to an issue (a document can be linked to many issues).</summary>
    public class WorkCardDoc
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid CardId { get; set; }
        public Guid DocId { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>Time spent on an issue.</summary>
    public class WorkLog
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid CardId { get; set; }
        public string AgentId { get; set; } = string.Empty;
        public int Minutes { get; set; }
        public DateOnly Day { get; set; }
        public string? Note { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>A comment on a team-board card, or a line of its history (moved, assigned, due date changed…).</summary>
    /// <summary>A plan or document written on the Team board (rich text, saved as the editor's JSON).</summary>
    public class WorkDoc
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Title { get; set; } = string.Empty;
        public string Kind { get; set; } = "plan";                // plan | doc | notes | file (an uploaded document)
        public string ContentJson { get; set; } = "{}";           // the editor's document (Tiptap / ProseMirror JSON)
        public string PlainText { get; set; } = string.Empty;     // for search and previews
        public string? Project { get; set; }
        public Guid? CardId { get; set; }                          // the card it plans, if any
        public bool Pinned { get; set; }
        public bool Archived { get; set; }
        public int Version { get; set; } = 1;                      // goes up on every save; stops two people overwriting each other
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string UpdatedBy { get; set; } = string.Empty;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        // In the Bin: hidden everywhere else, can be put back. Only "Delete for ever" removes the row.
        public DateTime? DeletedAt { get; set; }
        public string? DeletedBy { get; set; }
        // An uploaded document (Kind = file): where it is in private storage, and what it was called.
        public string? FileKey { get; set; }
        public string? FileName { get; set; }
        public string? FileMime { get; set; }
        public long? FileSize { get; set; }
        /// <summary>The folder it is in; null = the top level.</summary>
        public Guid? FolderId { get; set; }
        /// <summary>team = everyone who can see its folder; restricted = only its owner (CreatedBy) and the people it is shared with.</summary>
        public string Access { get; set; } = "team";
        /// <summary>Went to the Bin together with this folder (so putting the folder back brings it back too).</summary>
        public Guid? DeletedWith { get; set; }
    }

    /// <summary>A folder of plans and files on the Team board. Folders can sit inside folders.</summary>
    public class WorkDocFolder
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = string.Empty;
        public Guid? ParentId { get; set; }
        public string? Color { get; set; }
        /// <summary>team | restricted (only its owner and the people it is shared with see it and what is in it).</summary>
        public string Access { get; set; } = "team";
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? DeletedAt { get; set; }
        public string? DeletedBy { get; set; }
        public Guid? DeletedWith { get; set; }
    }

    /// <summary>A document or folder shared with one person: view, comment or edit.</summary>
    public class WorkDocShare
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid? DocId { get; set; }
        public Guid? FolderId { get; set; }
        public string AgentId { get; set; } = string.Empty;
        public string Role { get; set; } = "view";              // view | comment | edit
        public string SharedBy { get; set; } = string.Empty;
        public DateTime SharedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>A comment on a document, on a piece of its text (Quote) or on the whole thing. Replies point to the first comment.</summary>
    public class WorkDocComment
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid DocId { get; set; }
        public Guid? ParentId { get; set; }
        /// <summary>The text it is about, and which time that text appears in the document (0 = the first).</summary>
        public string? Quote { get; set; }
        public int QuoteNth { get; set; }
        public string Text { get; set; } = string.Empty;
        public string MentionsJson { get; set; } = "[]";
        public string AgentId { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? EditedAt { get; set; }
        public bool Resolved { get; set; }
        public string? ResolvedBy { get; set; }
        public DateTime? ResolvedAt { get; set; }
        /// <summary>Taken back by its writer: shown as "comment removed"; the words are kept for the record.</summary>
        public DateTime? DeletedAt { get; set; }
    }

    /// <summary>A document someone starred for themselves.</summary>
    public class WorkDocStar
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string AgentId { get; set; } = string.Empty;
        public Guid DocId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>An earlier version of a plan, kept when it is saved again, so nothing written is ever lost.</summary>
    public class WorkDocRevision
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid DocId { get; set; }
        public int Version { get; set; }
        public string Title { get; set; } = string.Empty;
        public string ContentJson { get; set; } = "{}";
        public string SavedBy { get; set; } = string.Empty;
        public DateTime SavedAt { get; set; }
    }

    public class WorkNote
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid CardId { get; set; }
        public string Kind { get; set; } = "comment";             // comment | activity
        public string AgentId { get; set; } = string.Empty;
        public string Text { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>A Facebook Messenger or Instagram Direct conversation with one person, on the hospital's Page or account.</summary>
    public class SocialConversation
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Channel { get; set; } = "messenger";         // messenger | instagram
        public string ExternalId { get; set; } = string.Empty;     // the person's ID for this Page/account (PSID / IGSID)
        public string? PageId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? Username { get; set; }                      // Instagram handle
        public string? Phone { get; set; }                         // 91XXXXXXXXXX, once they share it
        public Guid? LeadId { get; set; }
        public string? AssignedTo { get; set; }                    // agentId
        public string Status { get; set; } = "open";               // open | done
        public int Unread { get; set; }
        public string? LastMessage { get; set; }
        public string? LastDirection { get; set; }                 // in | out
        public DateTime LastMessageAt { get; set; } = DateTime.UtcNow;
        public DateTime? LastInboundAt { get; set; }               // replies are allowed for 24 hours after this
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        // ── What opened the chat, as Meta told us (an ad, an ig.me / m.me link with ?ref=, a post) — the latest one ──
        public string? RefSource { get; set; }                     // ADS | SHORTLINK | CUSTOMER_CHAT_PLUGIN | POST | …
        public string? RefCode { get; set; }                       // the ?ref= value (a tracked link's code)
        public string? RefAdId { get; set; }
        public string? RefPostId { get; set; }
        public string? RefTitle { get; set; }                      // the ad's headline, when Meta sends it
        public DateTime? RefAt { get; set; }
    }

    /// <summary>One message in a <see cref="SocialConversation"/>.</summary>
    public class SocialMessage
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid ConversationId { get; set; }
        public string Direction { get; set; } = "in";              // in | out
        public string Type { get; set; } = "text";                 // text | image | video | audio | file | sticker | story_reply | other
        public string? Text { get; set; }
        public string? ExternalId { get; set; }                    // Meta's message id (mid)
        public string Status { get; set; } = "received";           // received | sent | failed
        public string? Error { get; set; }
        public string? SentBy { get; set; }                        // agentId; null = from Meta's own inbox or automatic
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// Someone who filled a Facebook or Instagram Lead Ads form: the answers as Meta sent them and the ad they came
    /// from (for cost per lead). The person is also a <see cref="Lead"/> when they gave a phone number.
    /// </summary>
    public class AdLead
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string LeadgenId { get; set; } = string.Empty;
        public string Platform { get; set; } = "fb";               // fb | ig
        public string? PageId { get; set; }
        public string? FormId { get; set; }
        public string? FormName { get; set; }
        public string? AdId { get; set; }
        public string? AdName { get; set; }
        public string? AdsetName { get; set; }
        public string? CampaignId { get; set; }
        public string? CampaignName { get; set; }
        public bool IsOrganic { get; set; }
        public string? FieldsJson { get; set; }                    // [{ "name": "full_name", "values": ["…"] }, …]
        public string? Name { get; set; }
        public string? Phone { get; set; }
        public Guid? LeadId { get; set; }
        public string? Error { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow; // when they filled it (Meta's time)
        public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;
        /// <summary>The last lead stage reported back to Meta (Contacted, Appointment booked, Arrived, Admitted), so ads learn who becomes a patient.</summary>
        public string? StageSent { get; set; }
        /// <summary>When it was sent, or when sending last failed.</summary>
        public DateTime? StageSentAt { get; set; }
        public string? StageError { get; set; }
    }

    /// <summary>
    /// A place for a NexEagle banner or hoarding. A field agent suggests it from the app (photo + GPS), the office approves
    /// it with the rent, the agent marks it rented and then "banner up" with a photo. Rent is filled in and seen only in the CRM.
    /// </summary>
    public class Hoarding
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        /// <summary>The phone's own id for this place, so sending it twice makes one row.</summary>
        public string ClientId { get; set; } = Guid.NewGuid().ToString("N");
        public string Place { get; set; } = string.Empty;
        public string? Landmark { get; set; }
        public string? District { get; set; }
        public string? Block { get; set; }
        public double Lat { get; set; }
        public double Lng { get; set; }
        public double? Accuracy { get; set; }
        public string Kind { get; set; } = "hoarding";            // hoarding | wall | shop | pole | gate | other
        public string? Size { get; set; }                          // as written: "20 x 10 ft"
        public string Status { get; set; } = "suggested";         // suggested | approved | rented | live | ended | rejected
        public string SuggestedBy { get; set; } = string.Empty;   // agentId (or the office user who added it)
        public string SuggestedByName { get; set; } = string.Empty;
        public string? AgentNote { get; set; }
        public string? OfficeNote { get; set; }
        public Guid? OwnerId { get; set; }
        public decimal? MonthlyRent { get; set; }
        public DateOnly? RentStart { get; set; }
        public DateOnly? RentEnd { get; set; }
        /// <summary>The end date the office was last reminded about (one reminder per end date).</summary>
        public DateOnly? RemindedFor { get; set; }
        public string? DecidedBy { get; set; }
        public DateTime? DecidedAt { get; set; }
        public string? RejectReason { get; set; }
        public DateTime? RentedAt { get; set; }
        public DateTime? LiveAt { get; set; }
        public DateTime? EndedAt { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// Money spent on marketing on one day: an agent's pay, food, petrol, a banner, online ads, room rent and the like.
    /// Paid either straight by the organisation ("office") or by a person from their own pocket or their advance ("person").
    /// An agent's own entry waits for the office to approve it; only approved entries count. Never deleted: Removed hides it.
    /// </summary>
    public class MarketingExpense
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        /// <summary>The phone's own id for this entry, so sending it twice makes one row.</summary>
        public string ClientId { get; set; } = Guid.NewGuid().ToString("N");
        public DateOnly SpentOn { get; set; }
        public string Category { get; set; } = "other";           // agents | food | petrol | banner | digital | rent | other
        public decimal Amount { get; set; }
        public string? Note { get; set; }
        public string PaidBy { get; set; } = "office";            // office | person
        /// <summary>Who paid, when PaidBy is "person".</summary>
        public string? AgentId { get; set; }
        public string? AgentName { get; set; }
        /// <summary>
        /// The person the money was spent on (their petrol, their food, their stay, their pay), whoever paid.
        /// Empty on older rows: then it is the person who paid, if a person did.
        /// </summary>
        public string? ForAgentId { get; set; }
        public string? ForAgentName { get; set; }
        /// <summary>For a salary payment: the month it pays for, "yyyy-MM".</summary>
        public string? SalaryMonth { get; set; }
        /// <summary>How it was paid, when recorded: cash | upi | bank.</summary>
        public string? PayMode { get; set; }
        /// <summary>The project it was spent for, if any.</summary>
        public Guid? ProjectId { get; set; }
        /// <summary>For a constant payment (rent, a subscription…): which one, and the period it pays for ("yyyy-MM", the period's first month).</summary>
        public Guid? RecurringId { get; set; }
        public string? Period { get; set; }
        public string Status { get; set; } = "approved";          // pending | approved | rejected
        public string? DecidedBy { get; set; }
        public DateTime? DecidedAt { get; set; }
        public string? RejectReason { get; set; }
        /// <summary>The photo of the bill in private storage.</summary>
        public string? BillKey { get; set; }
        public string? BillMime { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public string CreatedByName { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public bool Removed { get; set; }
    }

    /// <summary>
    /// Money handed to a person for marketing work ("given": an advance, or paying back what they spent) or handed back by
    /// them ("returned"). With their approved expenses this gives each person's balance. Never deleted: Removed hides it.
    /// </summary>
    public class MarketingMoneyMove
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string AgentId { get; set; } = string.Empty;
        public string AgentName { get; set; } = string.Empty;
        public string Kind { get; set; } = "given";               // given | returned
        public decimal Amount { get; set; }
        public DateOnly On { get; set; }
        public string? Mode { get; set; }                          // cash | upi | bank
        /// <summary>
        /// Who handed it over (a money manager giving from the funds they hold) or got it back. Empty: the organisation
        /// directly. A manager's balance goes down by what they hand out and up by what is returned to them.
        /// </summary>
        public string? FromAgentId { get; set; }
        public string? FromAgentName { get; set; }
        /// <summary>The project the money is for, if any.</summary>
        public Guid? ProjectId { get; set; }
        public string? Note { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public string CreatedByName { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public bool Removed { get; set; }
    }

    /// <summary>
    /// One piece of website content managed from the CRM: a blog article, a question and answer, or the hospital's details.
    /// Data is the working copy people edit; Published is the copy that is live on the website (empty when it is not live).
    /// Never deleted: Archived hides it.
    /// </summary>
    public class SiteContent
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Type { get; set; } = "article";            // article | faq | site
        /// <summary>The article's slug, the question's id, or "site". Unique within its type.</summary>
        public string Key { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        /// <summary>The working copy, as JSON in the website's own shape.</summary>
        public string Data { get; set; } = "{}";
        /// <summary>What is live on the website, as JSON. Null when this item is not live.</summary>
        public string? Published { get; set; }
        public string Status { get; set; } = "draft";             // draft | review | approved | publishing | published | unpublished
        public int Version { get; set; } = 1;
        public int SortOrder { get; set; }
        public bool AiDrafted { get; set; }
        public string? SubmittedBy { get; set; }
        public string? SubmittedByName { get; set; }
        public DateTime? SubmittedAt { get; set; }
        public string? ReviewedBy { get; set; }
        public string? ReviewedByName { get; set; }
        public DateTime? ReviewedAt { get; set; }
        /// <summary>The reviewer's note when it was sent back, or the reason the last publish failed.</summary>
        public string? Note { get; set; }
        /// <summary>The day it first went live; an article keeps this date when it is published again.</summary>
        public DateOnly? FirstPublishedOn { get; set; }
        public DateTime? PublishedAt { get; set; }
        public string? PublishedByName { get; set; }
        /// <summary>The article's picture in private storage, until it is copied to the website on publish.</summary>
        public string? ImageKey { get; set; }
        public string? ImageMime { get; set; }
        public bool Archived { get; set; }
        /// <summary>When it goes live by itself (it must be ready to publish by then).</summary>
        public DateTime? PublishAt { get; set; }
        /// <summary>When it comes off the website by itself.</summary>
        public DateTime? UnpublishAt { get; set; }
        public string? ScheduledBy { get; set; }
        public string? ScheduledByName { get; set; }
        /// <summary>When this version was last put on the staging site (null when it has changed since).</summary>
        public DateTime? StagedAt { get; set; }
        /// <summary>The day a named reviewer last approved it (kept through later edits; shown on the website).</summary>
        public DateOnly? ReviewedOn { get; set; }
        /// <summary>When the reviewers were last reminded that this is due for re-review.</summary>
        public DateTime? ReReviewAskedAt { get; set; }
        /// <summary>Head office: offered to the branches of the chain.</summary>
        public bool Shared { get; set; }
        /// <summary>Branch: the head office this was adopted from, its item and version, and that version's data (to merge later updates).</summary>
        public string? ChainOrg { get; set; }
        public Guid? ChainId { get; set; }
        public int? ChainVersion { get; set; }
        public string? ChainBase { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public string CreatedByName { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string UpdatedByName { get; set; } = string.Empty;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// A picture in the website's media library. It is kept in the CRM's storage and copied to the website (Path) the
    /// first time something using it is published, and again after it is replaced. Never deleted: Archived hides it.
    /// </summary>
    public class SiteMedia
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        /// <summary>File name on the website, without the extension; also its id in the library ("kasba-camp-2026").</summary>
        public string Name { get; set; } = string.Empty;
        public string Path { get; set; } = string.Empty;
        public string Key { get; set; } = string.Empty;
        public string Mime { get; set; } = "image/webp";
        public int Width { get; set; }
        public int Height { get; set; }
        public long Bytes { get; set; }
        /// <summary>Describes the picture for people who can't see it.</summary>
        public string Alt { get; set; } = string.Empty;
        /// <summary>True when the website has the current file.</summary>
        public bool OnSite { get; set; }
        public int Version { get; set; } = 1;
        public bool Archived { get; set; }
        public string CreatedByName { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string UpdatedByName { get; set; } = string.Empty;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>How many times a website page led to a call, WhatsApp, booking or enquiry click on a day. No personal data.</summary>
    public class SiteEvent
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public DateOnly Day { get; set; }
        public string Path { get; set; } = "/";
        public string Kind { get; set; } = "call";                // call | whatsapp | booking | enquiry
        public int Count { get; set; }
    }

    /// <summary>A key another system uses to read the live website content. Only a hash is kept; it can be revoked, not deleted.</summary>
    public class SiteApiKey
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = string.Empty;
        public string Hash { get; set; } = string.Empty;
        public string Last4 { get; set; } = string.Empty;
        public string CreatedByName { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? LastUsedAt { get; set; }
        public DateTime? RevokedAt { get; set; }
    }

    /// <summary>One webhook call about a publish, with its retries. Kept as a log.</summary>
    public class SiteWebhookDelivery
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public int Hook { get; set; }
        public string Url { get; set; } = string.Empty;
        public string Event { get; set; } = string.Empty;          // content.published | content.unpublished
        public string Payload { get; set; } = "{}";
        public string Status { get; set; } = "waiting";            // waiting | sent | failed
        public int Tries { get; set; }
        public DateTime NextAt { get; set; } = DateTime.UtcNow;
        public string? LastError { get; set; }
        public int? LastStatus { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? SentAt { get; set; }
    }

    /// <summary>What a piece of website content looked like each time something happened to it. Rows are only added.</summary>
    public class SiteContentVersion
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid ContentId { get; set; }
        public int Version { get; set; }
        public string Action { get; set; } = "saved";             // created | saved | submitted | approved | sent_back | published | unpublished | imported | failed
        public string Data { get; set; } = "{}";
        public string? Note { get; set; }
        /// <summary>Who had approved it, on a "published" row: rolling back to it keeps that reviewer.</summary>
        public string? ReviewedByName { get; set; }
        public string By { get; set; } = string.Empty;
        public string ByName { get; set; } = string.Empty;
        public DateTime At { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// One publish to the website: the CRM opens a pull request with the content files, waits for the website's checks,
    /// merges, and follows the deploy. Status says where it is; Note says why in plain words when it failed.
    /// </summary>
    public class SitePublish
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        /// <summary>What is being done, for the list: "Publish: Kidney stones…".</summary>
        public string Title { get; set; } = string.Empty;
        /// <summary>JSON: [{ id, action: publish|unpublish, version }].</summary>
        public string Items { get; set; } = "[]";
        /// <summary>JSON: [{ path, text }] or [{ path, fileKey }], the files this publish writes.</summary>
        public string Files { get; set; } = "[]";
        public string Status { get; set; } = "queued";           // queued | checking | merging | deploying | live | staged | failed | deploy_failed
        /// <summary>live, or staging (the staging branch, set in Setup).</summary>
        public string Target { get; set; } = "live";
        /// <summary>JSON: ids of media library pictures this publish copies to the website.</summary>
        public string Media { get; set; } = "[]";
        public string? Branch { get; set; }
        public int? PrNumber { get; set; }
        public string? PrUrl { get; set; }
        public string? HeadSha { get; set; }
        public string? MergeSha { get; set; }
        public string? Note { get; set; }
        /// <summary>The end of the build log when a check failed, for the developer.</summary>
        public string? Log { get; set; }
        public int Tries { get; set; }
        public string StartedBy { get; set; } = string.Empty;
        public string StartedByName { get; set; } = string.Empty;
        public DateTime StartedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? FinishedAt { get; set; }
    }

    /// <summary>
    /// A kind of spend the team chooses: Food, Petrol, Room rent, Software… Constant kinds are fixed, regular costs
    /// (salaries, rent, subscriptions); variable kinds change with the work. Never deleted: Archived hides it from new entries.
    /// </summary>
    public class SpendCategory
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        /// <summary>The key stored on expenses ("food", or "c-1a2b3c" for one the team made).</summary>
        public string Key { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public string Nature { get; set; } = "variable";          // constant | variable
        public string Color { get; set; } = "#6b7280";
        public int Order { get; set; }
        /// <summary>Agents can pick it when they add an expense from the phone.</summary>
        public bool AgentCanUse { get; set; } = true;
        public bool Archived { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>A piece of marketing work with its own money: a health camp, a campaign, a launch. Closed, never deleted.</summary>
    public class SpendProject
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = string.Empty;
        public string? Description { get; set; }
        /// <summary>What it may cost in all; empty when there is no set budget.</summary>
        public decimal? Budget { get; set; }
        public DateOnly? StartDate { get; set; }
        public DateOnly? EndDate { get; set; }
        public string Status { get; set; } = "active";            // active | closed
        /// <summary>The person leading it.</summary>
        public string? LeadId { get; set; }
        public string? LeadName { get; set; }
        public string Color { get; set; } = "#0a72d6";
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// Money received for marketing: from the hospital's management, a sponsor, a partner… for a project or in general.
    /// When a person (a money manager) received it in hand, it counts in what they hold. Never deleted: Removed hides it.
    /// </summary>
    public class SpendFund
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid? ProjectId { get; set; }
        public decimal Amount { get; set; }
        public DateOnly On { get; set; }
        /// <summary>Who it came from, in words.</summary>
        public string Source { get; set; } = string.Empty;
        public string? Mode { get; set; }                          // cash | upi | bank
        public string? Note { get; set; }
        /// <summary>The person who received it and now holds it; empty when it went to the organisation's account.</summary>
        public string? ReceivedBy { get; set; }
        public string? ReceivedByName { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public string CreatedByName { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public bool Removed { get; set; }
    }

    /// <summary>
    /// A constant payment: the same amount due every month, quarter or year (room rent, a software subscription, the
    /// phone bill). Each payment is an expense with RecurringId and the period it pays for. Stopped with Active = false.
    /// </summary>
    public class SpendRecurring
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Title { get; set; } = string.Empty;
        public string Category { get; set; } = "rent";
        public decimal Amount { get; set; }
        public string Every { get; set; } = "month";              // month | quarter | year
        /// <summary>The day of the month it is due (1–28).</summary>
        public int DueDay { get; set; } = 1;
        /// <summary>The first period, "yyyy-MM".</summary>
        public string FromMonth { get; set; } = string.Empty;
        /// <summary>The last month it is due, once stopped.</summary>
        public string? ToMonth { get; set; }
        public Guid? ProjectId { get; set; }
        /// <summary>Who it is paid to (landlord, company).</summary>
        public string? Payee { get; set; }
        /// <summary>The person it is for, if any (their room, their phone).</summary>
        public string? ForAgentId { get; set; }
        public string? ForAgentName { get; set; }
        public string? Note { get; set; }
        public bool Active { get; set; } = true;
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// A money manager (the marketing manager, usually): receives the marketing funds, hands money out to the team,
    /// approves expenses and records payments, even without edit rights on the Payments page. Removed with Active = false.
    /// </summary>
    public class SpendManager
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string AgentId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public bool Active { get; set; } = true;
        public string? Note { get; set; }
        public string AddedBy { get; set; } = string.Empty;
        public DateTime AddedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>A person on the marketing team's payroll. Taken off the payroll with OnPayroll = false; the row is kept.</summary>
    public class MarketingStaff
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string AgentId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public bool OnPayroll { get; set; } = true;
        /// <summary>The first month a salary is due, "yyyy-MM".</summary>
        public string FromMonth { get; set; } = string.Empty;
        /// <summary>The last month a salary is due, once they have left.</summary>
        public string? ToMonth { get; set; }
        /// <summary>Date of joining: the first month is paid only from this day.</summary>
        public DateOnly? JoinedOn { get; set; }
        /// <summary>Last working day, once they have left: the last month is paid only up to this day.</summary>
        public DateOnly? LeftOn { get; set; }
        /// <summary>fixed (the monthly salary, by joining and leaving days) | attendance (only the days worked are paid).</summary>
        public string PayBasis { get; set; } = "fixed";
        /// <summary>"yyyy-MM": the first month paid by attendance (months before it are paid as fixed).</summary>
        public string? AttendanceFrom { get; set; }
        public string? Note { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>Money added to a person's salary for a month, with what it is for. Taken out with Removed (kept for the record).</summary>
    public class SalaryIncentive
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string AgentId { get; set; } = string.Empty;
        /// <summary>"yyyy-MM": the salary month it is paid with.</summary>
        public string Month { get; set; } = string.Empty;
        public decimal Amount { get; set; }
        /// <summary>performance | referrals | target | camp | travel | festival | other</summary>
        public string Kind { get; set; } = "performance";
        public string Title { get; set; } = string.Empty;
        /// <summary>How it was worked out, e.g. "12 admissions × ₹200".</summary>
        public string? Basis { get; set; }
        public string? Details { get; set; }
        /// <summary>Referral incentives (Payments) brought into this salary, comma-separated ids; set back to approved if this is taken out.</summary>
        public string? SourceIds { get; set; }
        public string AddedBy { get; set; } = string.Empty;
        public string AddedByName { get; set; } = string.Empty;
        public DateTime AddedAt { get; set; } = DateTime.UtcNow;
        public bool Removed { get; set; }
        public string? RemovedBy { get; set; }
        public DateTime? RemovedAt { get; set; }
    }

    /// <summary>
    /// A month's salary checked and approved for release: the days and amounts as they were when approved. Once approved,
    /// this is what is due for the month (attendance changed later doesn't move it); reopening deletes it.
    /// </summary>
    public class SalarySlip
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string AgentId { get; set; } = string.Empty;
        public string Month { get; set; } = string.Empty;
        public string Basis { get; set; } = "fixed";
        public decimal Rate { get; set; }
        public int MonthDays { get; set; }
        public int EmployedDays { get; set; }
        public decimal PresentDays { get; set; }
        public int PaidLeaveDays { get; set; }
        public int OffDays { get; set; }
        public int AbsentDays { get; set; }
        public int UnpaidLeaveDays { get; set; }
        public int HalfDays { get; set; }
        public decimal PayableDays { get; set; }
        public decimal Earned { get; set; }
        public decimal Incentives { get; set; }
        public decimal Net { get; set; }
        public string? Note { get; set; }
        public string ApprovedBy { get; set; } = string.Empty;
        public string ApprovedByName { get; set; } = string.Empty;
        public DateTime ApprovedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>A person's monthly salary from a month onwards. A raise is a new row, so past months keep what was due then.</summary>
    public class MarketingSalaryRate
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string AgentId { get; set; } = string.Empty;
        public decimal Amount { get; set; }
        public string FromMonth { get; set; } = string.Empty;    // "yyyy-MM"
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>Who a hoarding place is rented from. One owner can have several places.</summary>
    public class HoardingOwner
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = string.Empty;
        public string? Phone { get; set; }
        public string? Address { get; set; }
        public string? Notes { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>A photo of a hoarding place: the empty site, or the banner once it is up. Kept in private storage.</summary>
    public class HoardingPhoto
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid HoardingId { get; set; }
        public string Kind { get; set; } = "site";                // site | banner
        public string FileKey { get; set; } = string.Empty;
        public string Mime { get; set; } = "image/jpeg";
        public string By { get; set; } = string.Empty;
        public DateTime At { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// An organisation using NexMarket. The list lives only in the first (platform) database; each organisation's own
    /// data is in its own database, named in <see cref="Database"/> (empty = the platform database itself).
    /// </summary>
    public class Organisation
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Key { get; set; } = string.Empty;           // short sign-in name, e.g. "citylab"
        public string Name { get; set; } = string.Empty;
        public string? Database { get; set; }
        public string Status { get; set; } = "active";            // active | setting_up | paused
        public string? Kinds { get; set; }                        // hospital, clinic, lab, pharmacy, dialysis… comma separated
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        /// <summary>The chain this centre belongs to (null = on its own).</summary>
        public Guid? ChainId { get; set; }
        /// <summary>The town the centre is in, for the centre switcher and the chain board.</summary>
        public string? Town { get; set; }
        /// <summary>trial | clinic | hospital | chain (null = no plan set: treated as unlimited, as before plans).</summary>
        public string? Plan { get; set; }
        /// <summary>When the free trial ends (only for the trial plan).</summary>
        public DateTime? TrialEndsAt { get; set; }
    }

    /// <summary>
    /// A chain: one organisation's centres (hospital, clinics, labs…), each with its own database, that the chain's admins
    /// move between with one sign-in. Kept only in the platform database.
    /// </summary>
    public class Chain
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = string.Empty;
        /// <summary>The centre the chain started from.</summary>
        public string HeadOfficeKey { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string CreatedBy { get; set; } = string.Empty;
    }

    /// <summary>
    /// One person's access to one centre of a chain. The same person has one PersonId across centres and an account
    /// (AgentId) in each centre's own database. Kept only in the platform database.
    /// </summary>
    public class ChainMember
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid ChainId { get; set; }
        public Guid PersonId { get; set; }
        public string OrgKey { get; set; } = string.Empty;
        public string AgentId { get; set; } = string.Empty;
        /// <summary>Chain admins add centres, give people centres and see the all-centres board.</summary>
        public bool ChainAdmin { get; set; }
        public string? Name { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string CreatedBy { get; set; } = string.Empty;
    }

    /// <summary>A patient sent from one centre of a chain to another. Each centre keeps its own lead; this links them.</summary>
    public class ChainTransfer
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid ChainId { get; set; }
        public string FromOrg { get; set; } = string.Empty;
        public Guid FromLeadId { get; set; }
        public string ToOrg { get; set; } = string.Empty;
        public Guid ToLeadId { get; set; }
        public string? Note { get; set; }
        public string By { get; set; } = string.Empty;
        public DateTime At { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// A link or QR code for one place the hospital advertises (Instagram bio, a hoarding, a pamphlet, a newspaper ad…).
    /// Its WhatsApp link types "Ref: CODE" in the message, and its website link carries utm_campaign=CODE, so every lead it
    /// brings is credited to it.
    /// </summary>
    public class TrackedLink
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        /// <summary>Short and unique, e.g. IG-BIO, HRD-KASBA (letters, digits, dashes).</summary>
        public string Code { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        /// <summary>instagram | facebook | youtube | hoarding | print | pamphlet | poster | radio | website | other</summary>
        public string Channel { get; set; } = "other";
        public Guid? HoardingId { get; set; }
        /// <summary>What this place cost in rupees (optional), for cost per lead and per patient.</summary>
        public int? Cost { get; set; }
        public string? Note { get; set; }
        public bool IsActive { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        // ─── As content: a reel, post, story, ad, template, page or poster ───
        /// <summary>place (a bio, a hoarding, a newspaper) | reel | post | story | ad | template | page | poster | video</summary>
        public string Kind { get; set; } = "place";
        /// <summary>The Keywords topic it is about.</summary>
        public Guid? TopicId { get; set; }
        public string? OwnerId { get; set; }
        public DateOnly? PublishedOn { get; set; }
        /// <summary>Instagram media ID or Facebook post ID, when it is a post or reel.</summary>
        public string? MediaId { get; set; }
        /// <summary>Meta ad ID when it runs as an ad: Click-to-WhatsApp, Instagram and Facebook ad messages and lead forms carry it.</summary>
        public string? AdId { get; set; }
        /// <summary>The WhatsApp broadcast it went out in.</summary>
        public Guid? BroadcastId { get; set; }
        /// <summary>The website page it is ("/blog/pathri-ka-ilaj"); enquiries from that page count for it.</summary>
        public string? PagePath { get; set; }
    }

    /// <summary>
    /// One time a lead reached the hospital from somewhere known: a tracked link or code, an ad, a broadcast reply, a page, a
    /// partner, a camp, or what the desk was told. The first one is marked; later ones are kept too.
    /// </summary>
    public class LeadTouch
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid LeadId { get; set; }
        public DateTime At { get; set; } = DateTime.UtcNow;
        /// <summary>whatsapp | instagram | facebook | web | form | call | walk_in | camp | partner</summary>
        public string Channel { get; set; } = "whatsapp";
        /// <summary>code | ad | broadcast | story | comment | page | partner | camp | desk | topic</summary>
        public string Kind { get; set; } = "code";
        public Guid? LinkId { get; set; }
        public Guid? BroadcastId { get; set; }
        public string? AdId { get; set; }
        /// <summary>The code, page or ad headline as it arrived.</summary>
        public string? Ref { get; set; }
        /// <summary>More about it: the ad's click ID, its link, the story…</summary>
        public string? Detail { get; set; }
        public bool IsFirst { get; set; }
    }

    /// <summary>
    /// A keyword topic: searches answered by one page or service ("kidney stone treatment"), with how many people search
    /// for it, how valuable it is to the hospital and how much of it the hospital is missing. See KeywordService.
    /// </summary>
    public class KwTopic
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = string.Empty;
        public string? Department { get; set; }
        /// <summary>visit | compare | learn | brand</summary>
        public string Intent { get; set; } = "visit";
        /// <summary>new | planned | active | dismissed</summary>
        public string Status { get; set; } = "new";
        public string? OwnerId { get; set; }
        /// <summary>Words that put a keyword in this topic, one per line (any script): "kidney stone", "pathri", "पथरी".</summary>
        public string MatchTerms { get; set; } = string.Empty;
        /// <summary>0–100: demand × value × gap.</summary>
        public int Score { get; set; }
        /// <summary>Searches a month across its keywords.</summary>
        public int Demand { get; set; }
        public int ValuePct { get; set; }
        public int GapPct { get; set; }
        public double? BestPosition { get; set; }
        /// <summary>Months searches peak, e.g. "4,5,6".</summary>
        public string? PeakMonths { get; set; }
        public string? Note { get; set; }
        /// <summary>Made by a person (not from the starter list).</summary>
        public bool IsCustom { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? ScoredAt { get; set; }
    }

    /// <summary>One search phrase, merged from every source that saw it.</summary>
    public class KwKeyword
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        /// <summary>Lower case, single spaces.</summary>
        public string Text { get; set; } = string.Empty;
        /// <summary>hi | hinglish | en | bn</summary>
        public string Lang { get; set; } = "en";
        public string Intent { get; set; } = "learn";
        public Guid? TopicId { get; set; }
        /// <summary>District it names, if any.</summary>
        public string? District { get; set; }
        /// <summary>Comma list: gsc, gbp, ads, planner, chats, seed.</summary>
        public string Sources { get; set; } = string.Empty;
        /// <summary>Average searches a month (Keyword Planner).</summary>
        public int? Volume { get; set; }
        /// <summary>Last 12 months' searches, oldest first: [{"m":"2026-01","v":880},…]</summary>
        public string? VolumeJson { get; set; }
        public int? Competition { get; set; }
        public long? BidLowMicros { get; set; }
        public long? BidHighMicros { get; set; }
        /// <summary>Search Console, last 90 days.</summary>
        public int Impressions { get; set; }
        public int Clicks { get; set; }
        public double? Position { get; set; }
        /// <summary>Business Profile views, last 3 months.</summary>
        public int GbpViews { get; set; }
        /// <summary>Google Ads search terms, last 90 days.</summary>
        public int AdClicks { get; set; }
        public long AdCostMicros { get; set; }
        /// <summary>Incoming WhatsApp messages using it, last 90 days.</summary>
        public int ChatCount { get; set; }
        public bool IsSeed { get; set; }
        public bool Hidden { get; set; }
        public DateTime? VolumeAt { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>Searches a month for a keyword in one district (Keyword Planner, per district).</summary>
    public class KwAreaVolume
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid KeywordId { get; set; }
        public string District { get; set; } = string.Empty;
        public int Volume { get; set; }
        /// <summary>Last 12 months' searches in this district, oldest first: [{"m":"2026-01","v":88},…]</summary>
        public string? VolumeJson { get; set; }
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// One Keyword Planner look-up made from NexMarket (ideas for some words, a page or a department; one idea per district;
    /// a budget forecast), kept for 30 days so the same question doesn't spend Google's quota again.
    /// </summary>
    public class KwLookup
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        /// <summary>Hash of the kind and the question, so the same question finds the same row.</summary>
        public string Key { get; set; } = string.Empty;
        /// <summary>ideas | idea | forecast</summary>
        public string Kind { get; set; } = "ideas";
        /// <summary>The question as JSON (seeds, places, language…).</summary>
        public string Query { get; set; } = string.Empty;
        /// <summary>Google's answer, trimmed, as JSON.</summary>
        public string Result { get; set; } = string.Empty;
        public int Count { get; set; }
        public string? CreatedBy { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>Something done for a topic: a website page, a Business Profile post, an ad group, a camp, a broadcast.</summary>
    public class KwAction
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid TopicId { get; set; }
        /// <summary>page | post | ad | camp | broadcast</summary>
        public string Kind { get; set; } = "page";
        public string Title { get; set; } = string.Empty;
        /// <summary>idea | brief | writing | review | live | done</summary>
        public string Stage { get; set; } = "idea";
        public string? OwnerId { get; set; }
        public DateOnly? DueOn { get; set; }
        /// <summary>A tracked link code whose leads count for this action.</summary>
        public string? LinkCode { get; set; }
        public string? Url { get; set; }
        public string? Brief { get; set; }
        /// <summary>Rupees spent, for cost per patient.</summary>
        public int? Spend { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? LiveAt { get; set; }
    }

    /// <summary>
    /// Brand Studio: one question patients ask, gathered from the CRM's own data (searches, WhatsApp and Instagram
    /// messages, field agents' notes, reviews) or added by a person. Questions that read the same are kept as one, with
    /// a count of how often they came up.
    /// </summary>
    public class BrandQuestion
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Text { get; set; } = string.Empty;
        /// <summary>Lower case, no punctuation: how two wordings are matched.</summary>
        public string Norm { get; set; } = string.Empty;
        /// <summary>en | hi | hinglish | bn | ur</summary>
        public string Language { get; set; } = "en";
        public string Topic { get; set; } = "Other";
        /// <summary>Comma-separated: search, whatsapp, instagram, facebook, agents, reviews, quora, reddit, youtube, person.</summary>
        public string Sources { get; set; } = string.Empty;
        public int Times { get; set; } = 1;
        /// <summary>Up to five other ways people asked it, as a JSON list.</summary>
        public string OthersJson { get; set; } = "[]";
        /// <summary>new | writing | waiting | published | dismissed</summary>
        public string Status { get; set; } = "new";
        public Guid? AnswerId { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public DateTime LastSeenAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// Brand Studio: the doctor's answer to one question, written once (with Hindi, Bengali and Urdu copies) and a short
    /// version for each channel. Nothing goes out until the doctor approves it; approval makes the website article and
    /// the Social → Publish post.
    /// </summary>
    public class BrandAnswer
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid QuestionId { get; set; }
        public string Title { get; set; } = string.Empty;
        /// <summary>The full answer in English, paragraphs separated by blank lines.</summary>
        public string Body { get; set; } = string.Empty;
        /// <summary>{"hi": "...", "bn": "...", "ur": "..."}</summary>
        public string BodiesJson { get; set; } = "{}";
        /// <summary>[{"platform":"linkedin","text":"...","on":true}]: one short version per channel.</summary>
        public string ChannelsJson { get; set; } = "[]";
        /// <summary>Sentences the check found that the doctor should confirm: [{"text":"...","why":"..."}]</summary>
        public string ClaimsJson { get; set; } = "[]";
        /// <summary>draft | waiting | approved | sent_back</summary>
        public string Status { get; set; } = "draft";
        public bool AiDrafted { get; set; }
        public int Version { get; set; } = 1;
        /// <summary>The doctor's note when he sends it back.</summary>
        public string? Note { get; set; }
        public string? SubmittedBy { get; set; }
        public DateTime? SubmittedAt { get; set; }
        public string? ApprovedBy { get; set; }
        public string? ApprovedByName { get; set; }
        public DateTime? ApprovedAt { get; set; }
        /// <summary>The website article made on approval.</summary>
        public Guid? ArticleId { get; set; }
        /// <summary>The article's page ("/blogs/..."), so visits and leads from it count here.</summary>
        public string? PagePath { get; set; }
        /// <summary>The Social → Publish post made on approval.</summary>
        public Guid? HubPostId { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
