using System;

namespace SeemanchalOutreach.Domain.Entities
{
    /// <summary>
    /// A Google Search campaign made in NexMarket before it exists on Google: places, languages, keywords, the ad's headlines
    /// and descriptions, the page it opens, the budget and dates. Dr Noori (or another approver) approves it; only then is it
    /// sent to Google Ads. Status: draft | review | changes | published | failed.
    /// </summary>
    public class GoogleAdDraft
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = string.Empty;
        /// <summary>whatsapp (the page's WhatsApp and call buttons) | form (a Google lead form) | calls (call only)</summary>
        public string Goal { get; set; } = "whatsapp";
        /// <summary>[{ "name": "Purnia", "lat": 25.77, "lng": 87.47, "km": 25 }]</summary>
        public string PlacesJson { get; set; } = "[]";
        /// <summary>hi,en,bn,ur</summary>
        public string Languages { get; set; } = "hi,en";
        /// <summary>Only people in the places, not people elsewhere searching about them.</summary>
        public bool PresenceOnly { get; set; } = true;
        /// <summary>[{ "text": "pathri ka ilaj purnia", "searches": 1300, "low": 18, "high": 42 }]</summary>
        public string KeywordsJson { get; set; } = "[]";
        /// <summary>Words that must never show the ad, comma separated.</summary>
        public string Negatives { get; set; } = string.Empty;
        public string HeadlinesJson { get; set; } = "[]";
        public string DescriptionsJson { get; set; } = "[]";
        /// <summary>The website page the ad opens (a path like /services/urologist-in-purnia).</summary>
        public string? PagePath { get; set; }
        public bool CallButton { get; set; } = true;
        public string? Phone { get; set; }
        public int DailyBudget { get; set; } = 500;
        /// <summary>The most Google may pay for one click, in rupees.</summary>
        public int? MaxCpc { get; set; }
        public DateOnly StartOn { get; set; }
        public DateOnly? EndOn { get; set; }

        public string Status { get; set; } = "draft";
        /// <summary>What the approver asked to change, when sent back.</summary>
        public string? ReviewNote { get; set; }
        public string? SubmittedBy { get; set; }
        public DateTime? SubmittedAt { get; set; }
        public string? ApprovedBy { get; set; }
        public string? ApprovedByName { get; set; }
        public DateTime? ApprovedAt { get; set; }
        /// <summary>on_approval: runs from its start date once Google approves the ad. paused: sent paused.</summary>
        public string StartMode { get; set; } = "on_approval";
        public string? CampaignId { get; set; }
        public string? Error { get; set; }

        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? PublishedAt { get; set; }
    }

    /// <summary>Every change NexMarket made to a Google Ads campaign: switched on or off, budget, a blocked or added search, published.</summary>
    public class GoogleAdChange
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string CampaignId { get; set; } = string.Empty;
        public string? CampaignName { get; set; }
        /// <summary>status | budget | negative | keyword | publish</summary>
        public string Kind { get; set; } = "status";
        public string Text { get; set; } = string.Empty;
        public string By { get; set; } = string.Empty;
        public string? ByName { get; set; }
        public DateTime At { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// A Google ad click the website turned into a short code (GA-7K2M) for its WhatsApp message, so a chat that starts there is
    /// credited to the click, the campaign and the keyword, and Google can later be told the person came to the hospital.
    /// </summary>
    public class GoogleAdClick
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Code { get; set; } = string.Empty;
        public string? Gclid { get; set; }
        public string? Gbraid { get; set; }
        public string? Wbraid { get; set; }
        public string? CampaignId { get; set; }
        public string? AdGroupId { get; set; }
        public string? Keyword { get; set; }
        public string? Page { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public Guid? LeadId { get; set; }
        public DateTime? UsedAt { get; set; }
    }

    /// <summary>A lead from a Google Ads lead form, as Google's webhook delivered it. Stored once per Google lead ID.</summary>
    public class GoogleFormLead
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string GoogleLeadId { get; set; } = string.Empty;
        public string? FormId { get; set; }
        public string? CampaignId { get; set; }
        public string? AdGroupId { get; set; }
        public string? Gclid { get; set; }
        /// <summary>The answers as Google sent them: [{ "column_id": "FULL_NAME", "string_value": "…" }].</summary>
        public string? FieldsJson { get; set; }
        public string? Name { get; set; }
        public string? Phone { get; set; }
        public Guid? LeadId { get; set; }
        public bool IsTest { get; set; }
        public string? Error { get; set; }
        public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;
    }
}
