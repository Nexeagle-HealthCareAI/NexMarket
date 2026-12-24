using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Application.Interfaces
{
    public interface IMarketingDbContext
    {
        DbSet<FieldAgent> Agents { get; }
        DbSet<Panchayat> Panchayats { get; }
        DbSet<FieldShift> Shifts { get; }
        DbSet<FieldVisit> Visits { get; }
        DbSet<OutreachContact> Contacts { get; }
        DbSet<ContactHistoryEntry> ContactHistory { get; }
        DbSet<PatientReferral> Referrals { get; }
        DbSet<PatientReading> PatientReadings { get; }
        DbSet<TrajectoryPoint> TrajectoryPoints { get; }
        DbSet<SurveyResponse> SurveyResponses { get; }
        DbSet<BlockAssignment> BlockAssignments { get; }
        DbSet<AgentRefreshToken> AgentRefreshTokens { get; }
        DbSet<SurveyQuestion> SurveyQuestions { get; }
        DbSet<ContactDocument> ContactDocuments { get; }
        DbSet<RolePermission> RolePermissions { get; }
        DbSet<CallCycle> CallCycles { get; }
        DbSet<CallLog> CallLogs { get; }
        DbSet<PartnerPayment> PartnerPayments { get; }
        DbSet<ReferralBill> ReferralBills { get; }
        DbSet<DiseaseRecord> DiseaseRecords { get; }
        DbSet<SocialPost> SocialPosts { get; }
        DbSet<SocialHubPost> SocialHubPosts { get; }
        DbSet<SocialHubTarget> SocialHubTargets { get; }
        DbSet<MetaAd> MetaAds { get; }
        DbSet<MetaAdRule> MetaAdRules { get; }
        DbSet<MetaAdChange> MetaAdChanges { get; }
        DbSet<BrandQuestion> BrandQuestions { get; }
        DbSet<BrandAnswer> BrandAnswers { get; }
        DbSet<ChannelMetric> ChannelMetrics { get; }
        DbSet<GoogleReview> GoogleReviews { get; }
        DbSet<FieldSurvey> FieldSurveys { get; }
        DbSet<FieldSurveyAssignee> FieldSurveyAssignees { get; }
        DbSet<FieldSurveyTrack> FieldSurveyTracks { get; }
        DbSet<FieldSurveySpot> FieldSurveySpots { get; }
        DbSet<WorkCard> WorkCards { get; }
        DbSet<WorkNote> WorkNotes { get; }
        DbSet<WorkSprint> WorkSprints { get; }
        DbSet<WorkCardLink> WorkCardLinks { get; }
        DbSet<WorkCardDoc> WorkCardDocs { get; }
        DbSet<WorkLog> WorkLogs { get; }
        DbSet<WorkDoc> WorkDocs { get; }
        DbSet<WorkDocRevision> WorkDocRevisions { get; }
        DbSet<WorkDocFolder> WorkDocFolders { get; }
        DbSet<WorkDocShare> WorkDocShares { get; }
        DbSet<WorkDocComment> WorkDocComments { get; }
        DbSet<WorkDocStar> WorkDocStars { get; }
        DbSet<AgentIncentive> AgentIncentives { get; }
        DbSet<Department> Departments { get; }
        DbSet<Doctor> Doctors { get; }
        DbSet<ReferralStatusEntry> ReferralStatusEntries { get; }
        DbSet<Broadcast> Broadcasts { get; }
        DbSet<BroadcastRecipient> BroadcastRecipients { get; }
        DbSet<LeaveRequest> LeaveRequests { get; }
        DbSet<AttendanceMark> AttendanceMarks { get; }
        DbSet<ActivityDay> ActivityDays { get; }
        DbSet<ContactNote> ContactNotes { get; }
        DbSet<AiBriefing> AiBriefings { get; }
        DbSet<AiItem> AiItems { get; }
        DbSet<SurveyEdit> SurveyEdits { get; }
        DbSet<AgentTask> AgentTasks { get; }
        DbSet<AuditLog> AuditLogs { get; }
        DbSet<ChatThread> ChatThreads { get; }
        DbSet<ChatMessage> ChatMessages { get; }
        DbSet<ChatRead> ChatReads { get; }
        DbSet<CallSession> CallSessions { get; }
        DbSet<Meeting> Meetings { get; }
        DbSet<CallParticipant> CallParticipants { get; }
        DbSet<Hoarding> Hoardings { get; }
        DbSet<HoardingOwner> HoardingOwners { get; }
        DbSet<HoardingPhoto> HoardingPhotos { get; }
        DbSet<MarketingExpense> MarketingExpenses { get; }
        DbSet<MarketingMoneyMove> MarketingMoneyMoves { get; }
        DbSet<SpendCategory> SpendCategories { get; }
        DbSet<SpendProject> SpendProjects { get; }
        DbSet<SpendFund> SpendFunds { get; }
        DbSet<SpendRecurring> SpendRecurrings { get; }
        DbSet<SpendManager> SpendManagers { get; }
        DbSet<MarketingStaff> MarketingStaff { get; }
        DbSet<MarketingSalaryRate> MarketingSalaryRates { get; }
        DbSet<SalaryIncentive> SalaryIncentives { get; }
        DbSet<SalarySlip> SalarySlips { get; }
        DbSet<HealthCardPlan> HealthCardPlans { get; }
        DbSet<HealthCard> HealthCards { get; }
        DbSet<HealthCardPayment> HealthCardPayments { get; }
        DbSet<HealthCardUse> HealthCardUses { get; }
        DbSet<SiteContent> SiteContents { get; }
        DbSet<SiteContentVersion> SiteContentVersions { get; }
        DbSet<SitePublish> SitePublishes { get; }
        DbSet<SiteMedia> SiteMedia { get; }
        DbSet<SiteEvent> SiteEvents { get; }
        DbSet<Game> Games { get; }
        DbSet<GamePlace> GamePlaces { get; }
        DbSet<GamePlay> GamePlays { get; }
        DbSet<SiteApiKey> SiteApiKeys { get; }
        DbSet<SiteWebhookDelivery> SiteWebhookDeliveries { get; }
        DbSet<Organisation> Organisations { get; }
        DbSet<ChatReaction> ChatReactions { get; }
        DbSet<ChatPin> ChatPins { get; }
        DbSet<FieldRole> FieldRoles { get; }
        DbSet<Notification> Notifications { get; }
        DbSet<PushDevice> PushDevices { get; }
        DbSet<NotificationSetting> NotificationSettings { get; }
        DbSet<Lead> Leads { get; }
        DbSet<LeadActivity> LeadActivities { get; }
        DbSet<WaMessage> WaMessages { get; }
        DbSet<AppSetting> AppSettings { get; }
        DbSet<WaConversation> WaConversations { get; }
        DbSet<Callback> Callbacks { get; }
        DbSet<UploadedContact> UploadedContacts { get; }
        DbSet<HealthCamp> HealthCamps { get; }
        DbSet<CampPatient> CampPatients { get; }
        DbSet<SocialConversation> SocialConversations { get; }
        DbSet<SocialMessage> SocialMessages { get; }
        DbSet<AdLead> AdLeads { get; }
        DbSet<GoogleAdDraft> GoogleAdDrafts { get; }
        DbSet<GoogleAdChange> GoogleAdChanges { get; }
        DbSet<GoogleAdClick> GoogleAdClicks { get; }
        DbSet<GoogleFormLead> GoogleFormLeads { get; }
        DbSet<HmsBooking> HmsBookings { get; }
        DbSet<WaBookingFlow> WaBookingFlows { get; }
        DbSet<ScratchContact> ScratchContacts { get; }
        DbSet<ScratchRun> ScratchRuns { get; }
        DbSet<ScratchUpload> ScratchUploads { get; }
        DbSet<BrandVideo> BrandVideos { get; }
        DbSet<TrackedLink> TrackedLinks { get; }
        DbSet<LeadTouch> LeadTouches { get; }
        DbSet<KwTopic> KwTopics { get; }
        DbSet<KwKeyword> KwKeywords { get; }
        DbSet<KwAreaVolume> KwAreaVolumes { get; }
        DbSet<KwLookup> KwLookups { get; }
        DbSet<KwAction> KwActions { get; }

        ChangeTracker ChangeTracker { get; }

        Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
    }
}
