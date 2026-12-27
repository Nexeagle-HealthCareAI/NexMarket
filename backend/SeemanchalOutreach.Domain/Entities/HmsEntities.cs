using System;

namespace SeemanchalOutreach.Domain.Entities
{
    /// <summary>
    /// An OPD appointment NexMarket booked in 1HMS (the hospital's own system) for a lead, through 1HMS's public booking API.
    /// 1HMS keeps it as an appointment request until the front desk confirms the slot. Status: requested | cancelled | failed.
    /// </summary>
    public class HmsBooking
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid? LeadId { get; set; }
        /// <summary>91XXXXXXXXXX</summary>
        public string Phone { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public int? Age { get; set; }
        /// <summary>M | F | O</summary>
        public string? Sex { get; set; }
        public string DoctorId { get; set; } = string.Empty;
        public string? DoctorName { get; set; }
        public DateOnly Date { get; set; }
        /// <summary>The preferred time, HH:mm, when the patient gave one. The desk confirms the real slot in 1HMS.</summary>
        public string? Time { get; set; }
        public string? Reason { get; set; }
        public string? Language { get; set; }
        /// <summary>1HMS's appointment ID, once booked.</summary>
        public string? AppointmentId { get; set; }
        public string? PatientId { get; set; }
        public string Status { get; set; } = "requested";
        /// <summary>The latest status 1HMS reported (PRE_APPOINTMENT, CONFIRMED, CHECKED_IN, …), when read back.</summary>
        public string? HmsStatus { get; set; }
        public string? Error { get; set; }
        public string BookedBy { get; set; } = string.Empty;
        public string? BookedByName { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// An OPD visit read from 1HMS through the hospital's link key (Settings › Hospital software › 1HMS). Only the fields the
    /// 1HMS admin ticked come across; the rest stay empty. RecordId is 1HMS's appointment id.
    /// </summary>
    public class HmsVisit
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string RecordId { get; set; } = string.Empty;
        public string? PatientId { get; set; }
        public DateOnly Day { get; set; }
        public string? Status { get; set; }
        public string? DoctorId { get; set; }
        public string? DoctorName { get; set; }
        /// <summary>91XXXXXXXXXX, when contact details are shared.</summary>
        public string? Phone { get; set; }
        public string? Name { get; set; }
        public int? Age { get; set; }
        public string? Sex { get; set; }
        public string? Block { get; set; }
        public string? District { get; set; }
        public string? City { get; set; }
        public string? Pincode { get; set; }
        public string? Problem { get; set; }
        public decimal? Amount { get; set; }
        public string? BookingSource { get; set; }
        public string? Campaign { get; set; }
        public string? Referrer { get; set; }
        public string? ReferrerType { get; set; }
        public bool MarketingConsent { get; set; }
        public Guid? LeadId { get; set; }
        public DateTime UpdatedAtHms { get; set; }
        public DateTime SyncedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>An admission read from 1HMS through the link key, with only the fields the 1HMS admin ticked.</summary>
    public class HmsAdmission
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string RecordId { get; set; } = string.Empty;
        public string? AdmissionNo { get; set; }
        public string? PatientId { get; set; }
        public DateTime AdmittedAt { get; set; }
        public DateTime? DischargedAt { get; set; }
        public int? DaysStayed { get; set; }
        public string? Status { get; set; }
        public string? DoctorId { get; set; }
        public string? DoctorName { get; set; }
        public string? Phone { get; set; }
        public string? Name { get; set; }
        public int? Age { get; set; }
        public string? Sex { get; set; }
        public string? Block { get; set; }
        public string? District { get; set; }
        public string? City { get; set; }
        public string? Pincode { get; set; }
        public string? Diagnosis { get; set; }
        public string? Procedure { get; set; }
        public decimal? Bill { get; set; }
        public string? PayerType { get; set; }
        public string? PayerName { get; set; }
        public string? ReferralSource { get; set; }
        public string? ReferralName { get; set; }
        public Guid? LeadId { get; set; }
        public DateTime UpdatedAtHms { get; set; }
        public DateTime SyncedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// An admission NexMarket asked 1HMS for (Request admission on a lead). The 1HMS desk confirms the date and bed; the
    /// sync brings back pending | admitted | declined | follow_up. failed = 1HMS refused it (Error says why).
    /// </summary>
    public class HmsAdmissionRequest
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid? LeadId { get; set; }
        public string Phone { get; set; } = string.Empty;
        public string? Name { get; set; }
        public string DoctorId { get; set; } = string.Empty;
        public string? DoctorName { get; set; }
        public DateOnly? PlannedDate { get; set; }
        public string Reason { get; set; } = string.Empty;
        public string? Notes { get; set; }
        public string? ReferralId { get; set; }
        public string Status { get; set; } = "pending";
        public string? Error { get; set; }
        public string? DeclineReason { get; set; }
        public string RequestedBy { get; set; } = string.Empty;
        public string? RequestedByName { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
