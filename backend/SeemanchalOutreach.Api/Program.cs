using System.Net;
using System.Text;
using System.Threading.RateLimiting;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Api.Hubs;
using SeemanchalOutreach.Api.SeedData;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Application;
using SeemanchalOutreach.Infrastructure;
using SeemanchalOutreach.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

// Add Clean Architecture layers
// Organisations: each has its own database; the server's short-lived memory is kept apart per organisation too.
builder.Services.AddSingleton<Microsoft.Extensions.Caching.Memory.IMemoryCache>(_ =>
    new OrgMemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions())));
builder.Services.AddSingleton<OrgDirectory>();
builder.Services.AddSingleton<SignInFinder>();
builder.Services.AddSingleton<EmailSender>();
builder.Services.AddScoped<CodeSender>();
builder.Services.AddScoped<IOrgDatabase, OrgDatabaseSetup>();
builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);
// Activity log: every saved change is stamped with the signed-in person and their device.
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<SeemanchalOutreach.Application.Interfaces.IAuditActor, SeemanchalOutreach.Api.Services.HttpAuditActor>();

// Add Controllers & SignalR
builder.Services.AddControllers();
builder.Services.AddSignalR();

// CRM: page permissions, cyclic calling, live dashboard events, WhatsApp broadcasts.
builder.Services.AddScoped<IPermissionService, PermissionService>();
builder.Services.AddScoped<CallCycleService>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.WhatsAppOutbox>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.WaBillingService>();
// Facebook & Instagram: Lead Ads, Page and Instagram messages, ad results.
builder.Services.AddHttpClient("meta", c => c.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddSingleton<SeemanchalOutreach.Api.Services.MetaGraph>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.MetaService>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.SocialPostsService>();
// Social → Publish: posting to X, LinkedIn, Threads, Telegram, Facebook, Instagram and Google Business Profile.
builder.Services.AddHttpClient("social", c => c.Timeout = TimeSpan.FromSeconds(60));
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.SocialAdapters>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.SocialHubService>();
builder.Services.AddHostedService<SeemanchalOutreach.Api.Services.SocialHubWorker>();
// Social → Ads: the Meta ad account run from the CRM, with automatic rules each morning.
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.MetaAdsService>();
// The NexMarket connector for Claude: /mcp calls the CRM's own API on this server with the person's token.
builder.Services.AddHttpClient("mcp-loopback", c => c.Timeout = TimeSpan.FromSeconds(100));
builder.Services.AddSingleton<SeemanchalOutreach.Api.Services.McpLoopback>();
builder.Services.AddHostedService<SeemanchalOutreach.Api.Services.MetaAdsWorker>();
// Brand Studio: questions patients ask, answered by the doctor and spread to every channel.
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.BrandStudioService>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.BrandPlanService>();
builder.Services.AddHostedService<SeemanchalOutreach.Api.Services.BrandCollector>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.GooglePostsService>();
builder.Services.AddHostedService<SeemanchalOutreach.Api.Services.GooglePostsWorker>();
// The hospital's own Google accounts (Business Profile, Search Console, GA4, YouTube, Google Ads), read directly from Google.
builder.Services.AddHttpClient("google", c => c.Timeout = TimeSpan.FromSeconds(60));
builder.Services.AddSingleton<SeemanchalOutreach.Api.Services.GoogleApi>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.GoogleSyncService>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.GoogleConversions>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.GoogleAdsAccount>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.GoogleAdsService>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.HmsService>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.HmsLinkService>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.ContentTracker>();
builder.Services.AddHostedService<SeemanchalOutreach.Api.Services.ContentReminders>();
builder.Services.AddHostedService<SeemanchalOutreach.Api.Services.HmsLinkWorker>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.WaBookingBot>();
// Claude on the WhatsApp desk: answers chats shortly after they come in (off until an admin turns it on).
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.ClaudeDesk>();
builder.Services.AddHostedService<SeemanchalOutreach.Api.Services.ClaudeDeskWorker>();
// Call backs: people the team promised to phone, on the Today page until done; late ones are flagged to the desk.
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.CallbackService>();
builder.Services.AddHostedService<SeemanchalOutreach.Api.Services.CallbackWorker>();
// Doctor alerts (with their once-per-kind rules) and booking a visit in one go.
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.DoctorAlertService>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.VisitFeedbackReplies>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.ReportReader>();
builder.Services.AddSingleton<SeemanchalOutreach.Api.Services.Mfa>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.MocDocClient>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.VisitBookingService>();
builder.Services.AddHttpClient("anthropic", c => c.Timeout = TimeSpan.FromSeconds(60));
builder.Services.AddHttpClient("hms", c => c.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.KeywordService>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.KeywordPlannerService>();
builder.Services.AddHostedService<SeemanchalOutreach.Api.Services.GoogleSyncScheduler>();
builder.Services.AddHostedService<SeemanchalOutreach.Api.Services.SocialPostsScheduler>();
// Reminders for leads nobody has contacted, and lead stages reported back to Meta.
builder.Services.AddHostedService<SeemanchalOutreach.Api.Services.LeadSignals>();
builder.Services.AddHostedService<SeemanchalOutreach.Api.Services.VisitReminders>();
builder.Services.AddHostedService<SeemanchalOutreach.Api.Services.VideoWorker>();
builder.Services.Configure<SeemanchalOutreach.Api.Services.LeaveSettings>(builder.Configuration.GetSection("Leave"));
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.AttendanceService>();
// AI: Claude for every AI job, on the one key pasted in NexMarket (WhatsApp → Automation → Claude replies) or Ai__ApiKey on the server.
builder.Services.Configure<SeemanchalOutreach.Api.Services.AiSettings>(builder.Configuration.GetSection("Ai"));
builder.Services.AddHttpClient("ai", c => c.Timeout = TimeSpan.FromSeconds(150));
// Speech to text only: Whisper on Groq (Speech__ApiKey; the older Groq__ApiKey still works).
builder.Services.Configure<SeemanchalOutreach.Api.Services.SpeechSettings>(o =>
{
    builder.Configuration.GetSection("Speech").Bind(o);
    if (string.IsNullOrWhiteSpace(o.ApiKey)) o.ApiKey = builder.Configuration["Groq:ApiKey"];
});
builder.Services.AddHttpClient("speech", c => c.Timeout = TimeSpan.FromSeconds(90));
builder.Services.AddSingleton<SeemanchalOutreach.Api.Services.AiClient>();
builder.Services.AddSingleton<SeemanchalOutreach.Api.Services.ChatAiService>();
builder.Services.AddSingleton<SeemanchalOutreach.Api.Services.SpeechService>();
builder.Services.Configure<SeemanchalOutreach.Api.Services.LiveKitSettings>(builder.Configuration.GetSection("LiveKit"));
builder.Services.AddHostedService<SeemanchalOutreach.Api.Services.CallSweeper>();
builder.Services.AddHostedService<SeemanchalOutreach.Api.Services.MeetingWorker>();
builder.Services.AddHostedService<SeemanchalOutreach.Api.Services.HoardingSweeper>();
builder.Services.AddHostedService<SeemanchalOutreach.Api.Services.WorkReminders>();
// Website: content written in the CRM is published to the website's GitHub repository as a pull request.
builder.Services.AddHttpClient("github", c => c.Timeout = TimeSpan.FromSeconds(40));
// Checks links before publishing: public internet addresses only, no redirects followed.
builder.Services.AddHttpClient("linkcheck", c => { c.Timeout = TimeSpan.FromSeconds(10); c.DefaultRequestHeaders.UserAgent.ParseAdd("NexMarket-LinkCheck/1.0"); })
    .ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.SocketsHttpHandler { AllowAutoRedirect = false, ConnectCallback = SeemanchalOutreach.Api.Services.LinkChecker.ConnectPublicAsync });
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.GitHubClient>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.SitePublisher>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.SiteInsights>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.SiteIndexing>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.SeoListing>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.SeoListingEdits>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.SeoAuthority>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.ComplianceCheck>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.SeoReport>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.SeoMaps>();
builder.Services.AddHttpClient("seo-data", c => c.Timeout = TimeSpan.FromSeconds(60));
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.SeoSpeed>();
builder.Services.AddHttpClient("pagespeed", c => c.Timeout = TimeSpan.FromSeconds(90));
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.SeoEngine>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.SeoQuestions>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.Improve>();
builder.Services.AddHostedService<SeemanchalOutreach.Api.Services.ImproveWorker>();
builder.Services.AddHttpClient("seo-crawl", c => { c.Timeout = TimeSpan.FromSeconds(20); c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; NexMarket-SEO-Check/1.0)"); });
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.SiteStarter>();
builder.Services.AddHostedService<SeemanchalOutreach.Api.Services.SitePublishWorker>();
builder.Services.AddSingleton<SeemanchalOutreach.Api.Services.PresenceTracker>();
builder.Services.AddSingleton<SeemanchalOutreach.Api.Services.VoiceNotes>();
builder.Services.AddSingleton<SeemanchalOutreach.Api.Services.DoctorAlertFlusher>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.BusinessData>();
// Chains of centres: one sign-in for a chain admin across a hospital, its clinics and labs.
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.ChainService>();
builder.Services.AddScoped<SeemanchalOutreach.Api.Services.FieldAssistant>();
builder.Services.AddSingleton<ILiveEvents, LiveEventPublisher>();
builder.Services.AddHostedService<BroadcastDispatcher>();
// Notifications: inbox + live CRM bell + phone push (Firebase, when Push:Fcm is configured).
builder.Services.AddHttpClient("fcm", c => c.Timeout = TimeSpan.FromSeconds(20));
// In-app navigation for agents: road routes from an OSRM server (Routing:BaseUrl; default the free OpenStreetMap one).
builder.Services.AddHttpClient("routing", c => { c.Timeout = TimeSpan.FromSeconds(12); c.DefaultRequestHeaders.UserAgent.ParseAdd("NexMarket/1.0 (field agent navigation)"); });
builder.Services.AddSingleton<SeemanchalOutreach.Api.Services.RoutingService>();
builder.Services.AddSingleton<SeemanchalOutreach.Api.Services.FcmSender>();
builder.Services.AddSingleton<INotifier, SeemanchalOutreach.Api.Services.Notifier>();
builder.Services.AddHostedService<SeemanchalOutreach.Api.Services.NotificationDispatcher>();

// Consistent JSON error shape for both validation failures ([ApiController]'s
// automatic 400s) and unhandled exceptions (via UseExceptionHandler below) —
// without this, an unhandled exception returns an empty 500 with no body.
builder.Services.AddProblemDetails();

// JWT auth — issued by AuthController, required by SyncController
var jwtKey = builder.Configuration["Jwt:Key"]
    ?? throw new InvalidOperationException("Jwt:Key is not configured.");

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = builder.Configuration["Jwt:Issuer"],
            ValidateAudience = true,
            ValidAudience = builder.Configuration["Jwt:Audience"],
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(1),
        };

        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                // Browsers can't attach an Authorization header to the WebSocket
                // upgrade request SignalR uses, so the JS client sends the token as
                // a query-string parameter instead — accept it there, but only for
                // the hub path (never widen this to accept query-string tokens on
                // ordinary REST endpoints).
                var accessToken = context.Request.Query["access_token"];
                var path = context.HttpContext.Request.Path;
                if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/hubs"))
                {
                    context.Token = accessToken;
                    return Task.CompletedTask;
                }

                // Primary auth path: the access token lives in an httpOnly cookie
                // (never readable by JS — set by AuthController on login/refresh),
                // not localStorage. Fall back to a normal Authorization header if
                // present, for tooling/testing convenience — the client no longer
                // sends one, but nothing stops it from working if it did.
                if (context.Request.Cookies.TryGetValue(SeemanchalOutreach.Api.AuthCookies.AccessToken, out var cookieToken)
                    && !string.IsNullOrEmpty(cookieToken))
                {
                    context.Token = cookieToken;
                }

                return Task.CompletedTask;
            },

            // One sign-in per kind of device: a token whose session was replaced by a newer sign-in
            // (or signed out, or reset by an admin) stops working within seconds, not when it expires.
            // Tokens issued before sessions were tracked carry no "sid" and keep working until they expire.
            OnTokenValidated = async context =>
            {
                var sp = context.HttpContext.RequestServices;
                // This check reads the database before OrgMiddleware runs, and the database connection made here is
                // the one the whole request keeps. So the token's organisation is chosen first.
                var tokenOrg = sp.GetRequiredService<OrgDirectory>().Find(context.Principal?.FindFirst(OrgDirectory.Claim)?.Value);
                if (tokenOrg == null) { context.Fail("This organisation is no longer active."); return; }
                using var inOrg = OrgScope.Enter(tokenOrg);
                var sid = context.Principal?.FindFirst("sid")?.Value;
                if (string.IsNullOrEmpty(sid)) return;
                var reason = await SeemanchalOutreach.Api.Services.SessionGuard.EndedReasonAsync(
                    sp.GetRequiredService<SeemanchalOutreach.Application.Interfaces.IMarketingDbContext>(),
                    sp.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>(),
                    sid, context.HttpContext.RequestAborted);
                if (reason != null)
                {
                    context.Response.Headers["X-Session-Ended"] = "replaced";
                    context.Fail(reason);
                }
            },
        };
    });

// Configure CORS for offline-first PWA frontend.
// Cors:AllowedOrigins is a comma-separated list (env var override: Cors__AllowedOrigins)
// so the deployed UI origin can be injected per-environment without a code change.
var configuredOrigins = builder.Configuration["Cors:AllowedOrigins"];
var allowedOrigins = string.IsNullOrWhiteSpace(configuredOrigins)
    ? new[] { "http://localhost:3000", "http://localhost:3001", "http://localhost:3002" }
    : configuredOrigins.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowFrontend", policy =>
    {
        policy.WithOrigins(allowedOrigins)
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials();
    });
});

// Configure Swagger / OpenAPI
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new() { Title = "NexMarket Outreach API", Version = "v1" });
});

// Caddy fronts this app on the same host (--network host) and terminates TLS,
// so without this, every request's RemoteIpAddress is Caddy's own loopback
// address rather than the real client — which would make the rate limiter
// below key off "everyone" as a single bucket instead of per-client.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownProxies.Add(IPAddress.Loopback);
    options.KnownProxies.Add(IPAddress.IPv6Loopback);
});

// Login/refresh/change-password have no other brute-force protection (BCrypt
// slows a single guess, not a flood of them) — cap attempts per client IP.
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("auth", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 8,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }));
    // The public website enquiry form: a person sends one or two; a bot sends hundreds.
    // The camp's QR booking page: a family books a few people from one phone, and many phones at a camp share one
    // mobile-network address, so this allows more than the website form.
    options.AddPolicy("campbook", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 40,
                Window = TimeSpan.FromMinutes(10),
                QueueLimit = 0,
            }));
    // The website asks for a Google ad click code once per ad visit; Google's lead-form webhook posts each lead.
    options.AddPolicy("adclick", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 60,
                Window = TimeSpan.FromMinutes(10),
                QueueLimit = 0,
            }));
    options.AddPolicy("webform", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(10),
                QueueLimit = 0,
            }));
    // QR health games: one play sends about ten small requests (start, each answer, finish), and at a football
    // match or a camp hundreds of phones can share one mobile-network address, so this allows far more.
    options.AddPolicy("game", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 600,
                Window = TimeSpan.FromMinutes(10),
                QueueLimit = 0,
            }));
    // The field app's APK (about 75 MB, no sign-in needed so a phone can scan the QR code): a few tries per phone.
    options.AddPolicy("appdownload", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(10),
                QueueLimit = 0,
            }));
});

var app = builder.Build();
SeemanchalOutreach.Api.Services.PracticeProfile.Store = app.Services.GetRequiredService<SeemanchalOutreach.Application.Interfaces.IAppSettings>();

// Auto-apply EF Core migrations on boot. Fine for this dev-stage deployment
// (single instance, no concurrent-migration risk); revisit with an explicit
// migration step in the deploy pipeline before this ever runs multi-instance
// or against a production database.
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<MarketingDbContext>();
    db.Database.Migrate();

    // Real LGD panchayat data (Bihar + bordering Uttar Dinajpur) — synced from
    // SeedData/panchayats.json on every startup so updates to the file (new/
    // corrected panchayats) reach the DB without a manual migration.
    await PanchayatSeeder.SyncAsync(db, app.Environment.ContentRootPath);

    // The original 6-question survey used to be hardcoded into the agent app's
    // translations — now it's real, admin-editable rows. Only fires on a
    // completely empty table, so this never overwrites admin-configured questions.
    await SurveyQuestionSeeder.SeedIfEmptyAsync(db);

    // First-run bootstrap: create the one real Admin account so there is always
    // a way to log in on a fresh database — no demo credentials in the app itself.
    var seededAdminPassword = await AdminSeeder.SeedIfEmptyAsync(db, app.Configuration);
    if (seededAdminPassword != null)
    {
        // The password itself must never go through the structured logger — logs are
        // routinely shipped to aggregators/dashboards with far broader read access
        // than "whoever is watching this deploy's console output". Console.WriteLine
        // keeps the one-time credential out of that persisted, widely-readable sink.
        app.Logger.LogWarning(
            "Seeded default Admin account — AgentId: '{AgentId}'. Password was printed to " +
            "console output only. You will be required to change it on first login.",
            AdminSeeder.DefaultAgentId);
        Console.WriteLine(
            $"[first-run] Seeded Admin account '{AdminSeeder.DefaultAgentId}' with password: {seededAdminPassword}");
    }
}

// Every other organisation's database gets the same updates. A new organisation's database is created here on its
// first start. One that fails does not stop the others.
foreach (var org in app.Services.GetRequiredService<OrgDirectory>().All().Where(o => o.Database != null))
{
    try
    {
        using var enter = OrgScope.Enter(org);
        using var orgScope = app.Services.CreateScope();
        await orgScope.ServiceProvider.GetRequiredService<IOrgDatabase>().SetUpAsync();
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Could not update the database of organisation {Org}", org.Key);
    }
}

// Gated on an explicit config flag, not IsDevelopment() — the Dev VM deployment
// runs with ASPNETCORE_ENVIRONMENT=Development (it's the "Dev" environment, not
// a local machine), which made this true there too and left the full API schema
// publicly browsable at /swagger with no auth. appsettings.Development.json (the
// only place this defaults to true) is excluded from the Docker image, so it
// only turns on for a real local `dotnet run`.
if (app.Configuration.GetValue<bool>("Swagger:Enabled"))
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseCors("AllowFrontend");
app.UseRateLimiter();
app.UseAuthentication();
// After sign-in is known, before anything reads data: choose the organisation's database for this request.
app.UseMiddleware<OrgMiddleware>();
app.UseAuthorization();

app.MapControllers();
app.MapHub<LocationHub>("/hubs/location").RequireAuthorization();
app.MapHub<LiveHub>("/hubs/live").RequireAuthorization();

// Deploy-pipeline health check — intentionally anonymous, no DB round-trip
// (keep it cheap so it can't false-negative on a slow query under load).
app.MapGet("/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();

// For monitoring: also checks that the database answers. 503 when it does not, so an alert can fire.
app.MapGet("/health/ready", async (MarketingDbContext db, CancellationToken ct) =>
    await db.Database.CanConnectAsync(ct) ? Results.Ok(new { status = "ok", database = "ok" }) : Results.Json(new { status = "down", database = "unreachable" }, statusCode: 503))
    .AllowAnonymous();

app.Run();
