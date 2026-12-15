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
}
