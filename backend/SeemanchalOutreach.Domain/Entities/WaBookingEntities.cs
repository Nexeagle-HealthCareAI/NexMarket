using System;

namespace SeemanchalOutreach.Domain.Entities
{
    /// <summary>
    /// A patient booking an OPD appointment inside WhatsApp: they tap "Appointment lein", answer a few short questions
    /// (only the name is needed; the number is their WhatsApp), and the appointment is booked in 1HMS. One row per number.
    /// Step: name | sex | age | day | problem | town | confirm | done | cancelled
    /// </summary>
    public class WaBookingFlow
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        /// <summary>91XXXXXXXXXX</summary>
        public string Phone { get; set; } = string.Empty;
        public Guid? LeadId { get; set; }
        public string Step { get; set; } = "name";
        public string? Name { get; set; }
        public int? Age { get; set; }
        /// <summary>M | F</summary>
        public string? Sex { get; set; }
        /// <summary>The day they picked; null when they asked the team to fix one.</summary>
        public DateOnly? Day { get; set; }
        public string? Problem { get; set; }
        public string? Town { get; set; }
        public Guid? HmsBookingId { get; set; }
        public DateTime StartedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? DoneAt { get; set; }
    }
}
