using System;
using System.Collections.Generic;
using System.Text;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// Personal-data breaches under the DPDP Rules, Rule 7: tell the people affected without delay; tell the Data
    /// Protection Board at once, and send the Board the full report within 72 hours of becoming aware. NexMarket keeps the
    /// case, the clock and a draft for each message; a person checks and sends each one and marks it here.
    /// </summary>
    public static class Breaches
    {
        public const string ContactKey = "dpdp.contact";
        public const int FullReportHours = 72;

        public static readonly string[] Steps = { "contain", "board_first", "people", "board_full", "close" };

        public static DateTime FullReportDue(BreachCase c) => c.FoundAt.AddHours(FullReportHours);

        /// <summary>The next step not yet done, or null when the case is closed.</summary>
        public static string? Next(BreachCase c) =>
            c.ContainedAt == null ? "contain" : c.BoardFirstAt == null ? "board_first" : c.PeopleToldAt == null ? "people"
            : c.BoardFullAt == null ? "board_full" : c.ClosedAt == null ? "close" : null;

        /// <summary>Marks a step done now (or undoes it). Closing needs the full report sent first.</summary>
        public static string? Mark(BreachCase c, string step, bool done, DateTime now)
        {
            DateTime? v = done ? now : null;
            switch (step)
            {
                case "contain": c.ContainedAt = v; break;
                case "board_first": c.BoardFirstAt = v; break;
                case "people": c.PeopleToldAt = v; break;
                case "board_full": c.BoardFullAt = v; break;
                case "close":
                    if (done && c.BoardFullAt == null) return "Send the full report to the Board first, then close the case.";
                    c.ClosedAt = v; break;
                default: return "Unknown step.";
            }
            c.UpdatedAt = now;
            return null;
        }

        private static string Ist(DateTime utc) => utc.Add(IstClock.Offset).ToString("d MMM yyyy, h:mm tt") + " IST";
        private static string Or(string? s, string blank) => string.IsNullOrWhiteSpace(s) ? blank : s.Trim();

        /// <summary>The short first notice to the Board: description, nature, extent, timing, location and likely impact.</summary>
        public static string BoardFirst(BreachCase c, PracticeProfile p, string? contact)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Personal data breach intimation: {p.HospitalInTown}");
            sb.AppendLine();
            sb.AppendLine($"What happened: {Or(c.What, c.Title)}");
            sb.AppendLine($"When we became aware: {Ist(c.FoundAt)}");
            sb.AppendLine($"Where: {Or(c.Where, "Being established")}");
            sb.AppendLine($"Personal data involved: {Or(c.DataInvolved, "Being established")}");
            sb.AppendLine($"People affected: {(c.PeopleAffected is int n ? $"about {n}" : "being counted")}");
            sb.AppendLine($"Likely impact: {Or(c.LikelyHarm, "Being assessed")}");
            sb.AppendLine($"Contact for this case: {Or(contact, "the hospital's grievance officer")}");
            sb.AppendLine();
            sb.AppendLine($"A full report will follow within {FullReportHours} hours of {Ist(c.FoundAt)}.");
            return sb.ToString().TrimEnd();
        }

        /// <summary>The full report to the Board within 72 hours.</summary>
        public static string BoardFull(BreachCase c, PracticeProfile p, string? contact)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Personal data breach: full report from {p.HospitalInTown}");
            sb.AppendLine();
            sb.AppendLine($"What happened and when: {Or(c.What, c.Title)} (aware from {Ist(c.FoundAt)})");
            sb.AppendLine($"Where: {Or(c.Where, "Not known")}");
            sb.AppendLine($"Personal data involved: {Or(c.DataInvolved, "Not known")}");
            sb.AppendLine($"People affected: {(c.PeopleAffected is int n ? n.ToString() : "Not known")}");
            sb.AppendLine($"Facts and reasons: {Or(c.Cause, "Under investigation")}");
            sb.AppendLine($"What was done to limit the risk: {Or(c.Measures, c.ContainedAt != null ? $"Contained on {Ist(c.ContainedAt.Value)}" : "In progress")}");
            sb.AppendLine($"Who caused it, if known: {Or(c.Responsible, "Not known")}");
            sb.AppendLine($"Steps so it does not happen again: {Or(c.Prevention, "Being decided")}");
            sb.AppendLine($"People told: {(c.PeopleToldAt is DateTime t ? $"on {Ist(t)}, {Or(c.PeopleToldHow, "by message")}" : "Not yet")}");
            sb.AppendLine($"Contact for this case: {Or(contact, "the hospital's grievance officer")}");
            return sb.ToString().TrimEnd();
        }

        /// <summary>The message to each person affected, in Hindi then English, in plain words.</summary>
        public static string People(BreachCase c, PracticeProfile p, string? contact)
        {
            var who = Or(contact, "अस्पताल के शिकायत अधिकारी / the hospital's grievance officer");
            var sb = new StringBuilder();
            sb.AppendLine($"नमस्ते, {p.HospitalName} की ओर से एक ज़रूरी सूचना।");
            sb.AppendLine($"{Ist(c.FoundAt)} को हमें पता चला कि आपकी कुछ जानकारी ({Or(c.DataInvolved, "नाम और फ़ोन नंबर")}) सुरक्षित नहीं रही: {Or(c.What, c.Title)}.");
            sb.AppendLine($"इसका असर: {Or(c.LikelyHarm, "अनचाहे कॉल या संदेश आ सकते हैं")}.");
            sb.AppendLine($"हमने क्या किया: {Or(c.Measures, "हमने इसे तुरंत रोक दिया है")}.");
            sb.AppendLine("आप क्या करें: किसी अनजान कॉल पर OTP, बैंक या कार्ड की जानकारी न दें।");
            sb.AppendLine($"सवाल हो तो: {who}");
            sb.AppendLine();
            sb.AppendLine($"Hello, an important notice from {p.HospitalName}.");
            sb.AppendLine($"On {Ist(c.FoundAt)} we found that some of your details ({Or(c.DataInvolved, "name and phone number")}) were exposed: {Or(c.What, c.Title)}.");
            sb.AppendLine($"What it may mean for you: {Or(c.LikelyHarm, "unwanted calls or messages")}.");
            sb.AppendLine($"What we did: {Or(c.Measures, "we stopped it at once")}.");
            sb.AppendLine("What you can do: never share an OTP, bank or card details with an unknown caller.");
            sb.AppendLine($"Questions: {who}");
            return sb.ToString().TrimEnd();
        }
    }
}
