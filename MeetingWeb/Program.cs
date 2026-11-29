using Hangfire;
using Hangfire.PostgreSql;
using Hangfire.PostgreSql.Factories;
using MeetingWeb.Data;
using MeetingWeb.Models;
using MeetingWeb.Services;
using MeetingWeb.Services.Ai;
using MeetingWeb.Services.ArchiveSearch;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NpgsqlTypes;
using Serilog;
using Serilog.Sinks.PostgreSQL.ColumnWriters;
using Microsoft.AspNetCore.DataProtection;
using System.Security.Claims;
using System.Threading.RateLimiting;

// STEP 1: Temporary, safe bootstrap logger for application startup
Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .WriteTo.Console() // Write to the console for Docker logs
    .WriteTo.File("logs/bootstrap-log-.txt", rollingInterval: RollingInterval.Day)
    .CreateLogger();

var isTesting = false;
try
{
    Log.Information("Uygulama başlatılıyor, servisler yükleniyor...");
    var builder = WebApplication.CreateBuilder(args);

    // Integration tests run in the "Testing" environment: database-dependent components (Hangfire, migrations, SQL logging) are skipped.
    isTesting = builder.Environment.IsEnvironment("Testing");

    // Read the connection string from appsettings.json
    var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
        ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");

    if (isTesting)
        Program.InitializeTestEncryption(builder.Configuration);
    else
        EncryptionHelper.Initialize(builder.Configuration);

    // Register Serilog using the temporary bootstrap logger
    builder.Host.UseSerilog();

    // --- 1. Database Connections ---
    builder.Services.AddDbContext<ApplicationDbContext>(options =>
        options.UseNpgsql(connectionString));
    builder.Services.AddDatabaseDeveloperPageExceptionFilter();

    // --- 2. Identity & Security ---
    builder.Services.AddDefaultIdentity<ApplicationUser>(options =>
        {
            options.SignIn.RequireConfirmedAccount = false;
            options.Tokens.PasswordResetTokenProvider = PasswordResetTokenProvider.ProviderName;
        })
        .AddErrorDescriber<TurkishIdentityErrorDescriber>()
        .AddEntityFrameworkStores<ApplicationDbContext>()
        .AddTokenProvider<PasswordResetTokenProvider>(PasswordResetTokenProvider.ProviderName)
        .AddClaimsPrincipalFactory<AppClaimsPrincipalFactory>();
    // A deletion request changes the security stamp; reject existing cookies on their next request.
    builder.Services.Configure<SecurityStampValidatorOptions>(options =>
        options.ValidationInterval = TimeSpan.Zero);

    // S9b: Data Protection keys sign the login cookie, antiforgery tokens and TempData. Inside the container they
    // vanished on every rebuild (everyone logged out, open forms failed). They now live in a persistent folder:
    // App_Data/keys under the content root, which Docker keeps on the host through the ./MeetingWeb bind mount.
    var keysPath = builder.Configuration["DataProtection:KeysPath"] is { Length: > 0 } configuredKeys
        ? configuredKeys
        : Path.Combine(builder.Environment.ContentRootPath, "App_Data", "keys");
    builder.Services.AddDataProtection()
        .PersistKeysToFileSystem(new DirectoryInfo(keysPath))
        .SetApplicationName("Briefyn");

    builder.Services.ConfigureApplicationCookie(options =>
    {
        options.LoginPath = "/Auth/Login";
        options.AccessDeniedPath = "/Durum/403";
    });

    // --- 3. Application Settings ---
    builder.Services.Configure<EmailSettings>(builder.Configuration.GetSection("EmailSettings"));
    builder.Services.Configure<ReminderOptions>(builder.Configuration.GetSection("Reminders"));
    builder.Services.AddOptions<AppOptions>().Bind(builder.Configuration.GetSection("App"))
        .Validate(o => string.IsNullOrWhiteSpace(o.PublicUrl) || PasswordResetLink.IsValidPublicUrl(o.PublicUrl),
            "App:PublicUrl must be an absolute http or https address.")
        .ValidateOnStart();
    builder.Services.Configure<PasswordResetOptions>(builder.Configuration.GetSection("PasswordReset"));
    builder.Services.AddOptions<PasswordResetTokenProviderOptions>().Configure<IOptions<PasswordResetOptions>>((options, reset) =>
        options.TokenLifespan = TimeSpan.FromMinutes(reset.Value.LinkLifetimeMinutes));
    builder.Services.Configure<AskOptions>(builder.Configuration.GetSection("Ask"));
    builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);

    // --- 4. AI pipeline (ADR-0018) ---
    builder.Services.AddScoped<IAiEngine, DotNetAiEngine>();
    builder.Services.AddGroqAi(builder.Configuration);

    // ADR-0011: Zoom's API. Redirects are followed by ZoomApiClient itself, so the token goes only to zoom.us hosts.
    builder.Services.Configure<ZoomOptions>(builder.Configuration.GetSection("Zoom"));
    builder.Services.AddHttpClient(ZoomApiClient.HttpClientName, client => client.Timeout = TimeSpan.FromMinutes(10))
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });

    // --- 5. Background Jobs (Hangfire) ---
    // Tests skip Hangfire setup and replace IBackgroundJobClient with a fake client.
    if (!isTesting)
    {
        builder.Services.AddHangfire(config => config
            .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
            .UseSimpleAssemblyNameTypeSerializer()
            .UseRecommendedSerializerSettings()
            // ADR-0009: Hangfire tables are installed by the "migrate" step; the app user cannot change the schema.
            .UsePostgreSqlStorage(c => c.UseNpgsqlConnection(connectionString),
                new PostgreSqlStorageOptions { PrepareSchemaIfNecessary = false }));

        builder.Services.AddHangfireServer(options =>
        {
            options.WorkerCount = 1;
        });
        // Emails a person waits for must not wait behind a long meeting analysis on the default worker.
        builder.Services.AddHangfireServer(options =>
        {
            options.ServerName = $"{Environment.MachineName}:{JobQueues.Email}";
            options.Queues = new[] { JobQueues.Email };
            options.WorkerCount = 1;
        });
    }

    // --- 6. Custom Services ---
    builder.Services.AddSingleton<IArchiveSearchService, ArchiveSearchService>();
    builder.Services.AddSingleton<AskRateLimiter>();
    builder.Services.AddSingleton<PasswordResetRateLimiter>();
    builder.Services.AddScoped<IAskService, AskService>();
    builder.Services.AddScoped<IMeetingAccessService, MeetingAccessService>();
    builder.Services.AddScoped<IMeetingCommentService, MeetingCommentService>();
    builder.Services.AddScoped<IMeetingLinesService, MeetingLinesService>();
    builder.Services.AddScoped<IMeetingDeletionService, MeetingDeletionService>();
    builder.Services.AddScoped<IMeetingUploadService, MeetingUploadService>();
    builder.Services.AddScoped<IMeetingRetryService, MeetingRetryService>();
    builder.Services.AddScoped<IActiveWorkspaceService, ActiveWorkspaceService>();
    builder.Services.AddScoped<IWorkspaceTeamService, WorkspaceTeamService>();
    builder.Services.AddScoped<IWorkspaceCreationService, WorkspaceCreationService>();
    builder.Services.AddScoped<IWorkspaceInvitationService, WorkspaceInvitationService>();
    builder.Services.AddScoped<AppNavigationService>();
    builder.Services.AddSingleton<IAudioStorage, AudioStorage>();
    builder.Services.AddSingleton<IAvatarStorage, AvatarStorage>();
    builder.Services.AddScoped<IAudioCleanupService, AudioCleanupService>();
    builder.Services.AddScoped<ILogCleanupService, LogCleanupService>();
    builder.Services.AddScoped<IAccountDeletionService, AccountDeletionService>();
    builder.Services.AddScoped<IAccountProfileService, AccountProfileService>();
    builder.Services.AddScoped<IAccountRegistrationService, AccountRegistrationService>();
    builder.Services.AddScoped<IOverdueReminderService, OverdueReminderService>();
    builder.Services.AddScoped<IPasswordResetService, PasswordResetService>();
    builder.Services.AddScoped<ICalendarSyncService, CalendarSyncService>();
    builder.Services.AddScoped<IMeetingProcessor, MeetingProcessor>();
    builder.Services.AddScoped<IMeetingSeriesService, MeetingSeriesService>();
    builder.Services.AddScoped<ISpeakerNamingService, SpeakerNamingService>();
    builder.Services.AddScoped<ISeriesAgendaService, SeriesAgendaService>();
    builder.Services.AddScoped<ZoomApiClient>();
    builder.Services.AddScoped<IZoomService, ZoomService>();
    builder.Services.AddScoped<ZoomWebhookHandler>();
    builder.Services.AddTransient<IEmailService, EmailService>();
    builder.Services.AddHttpContextAccessor();

    // --- 7. Session & SignalR ---
    builder.Services.AddSession(options =>
    {
        options.IdleTimeout = TimeSpan.FromHours(2);
        options.Cookie.HttpOnly = true;
        options.Cookie.IsEssential = true;
    });
    // Match the routed page, not the raw path, because routing also accepts a trailing slash.
    static string? MatchedPage(HttpContext http) => http.Request.RouteValues["page"] as string;

    // Razor Pages picks the handler from the route value, else the first "handler" query value.
    static string? MatchedHandler(HttpContext http) =>
        http.Request.RouteValues["handler"] as string is { Length: > 0 } routed ? routed
        : http.Request.Query["handler"] is { Count: > 0 } values ? values[0] : null;

    // S8: sharing a report sends real email from our account, so each user gets a small hourly budget.
    builder.Services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        // Instead of a bare 429 page, send the user back to the meeting with an explanation.
        options.OnRejected = (rejected, _) =>
        {
            var http = rejected.HttpContext;
            // Zoom's notifications get the bare 429.
            if (http.Request.Path.StartsWithSegments(ZoomWebhookHandler.Path))
            {
                ZoomWebhookHandler.SkipStatusPage(http);
                return ValueTask.CompletedTask;
            }
            var tempData = http.RequestServices.GetRequiredService<Microsoft.AspNetCore.Mvc.ViewFeatures.ITempDataDictionaryFactory>().GetTempData(http);
            if (MatchedPage(http) is "/Auth/ForgotPassword" or "/Auth/ResetPassword")
            {
                tempData["ErrorMessage"] = "Çok fazla deneme yaptınız. Lütfen biraz sonra tekrar deneyin.";
                tempData.Save();
                http.Response.Redirect("/Auth/ForgotPassword");
                return ValueTask.CompletedTask;
            }
            tempData["ErrorMessage"] = string.Equals(MatchedPage(http), "/MyActions", StringComparison.Ordinal)
                ? "Bu saat içinde çok fazla takvim daveti istediniz. Lütfen biraz sonra tekrar deneyin."
                : "Bu saat içinde çok fazla rapor gönderdiniz. Lütfen biraz sonra tekrar deneyin.";
            tempData.Save();

            var referer = http.Request.Headers.Referer.ToString();
            var back = Uri.TryCreate(referer, UriKind.Absolute, out var uri) && uri.Host == http.Request.Host.Host ? uri.PathAndQuery : "/History";
            http.Response.Redirect(back);
            return ValueTask.CompletedTask;
        };
        options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        {
            // ADR-0012: the public Zoom endpoint, per caller address.
            if (HttpMethods.IsPost(context.Request.Method) && context.Request.Path.StartsWithSegments(ZoomWebhookHandler.Path))
                return RateLimitPartition.GetFixedWindowLimiter("zoom-webhook:" + context.Connection.RemoteIpAddress, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = context.RequestServices.GetRequiredService<IConfiguration>().GetValue("Zoom:WebhookLimitPerMinute", 60),
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0
                });

            if (HttpMethods.IsPost(context.Request.Method) && MatchedPage(context) == "/Auth/ForgotPassword")
                return RateLimitPartition.GetFixedWindowLimiter("forgot-password:" + context.Connection.RemoteIpAddress, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = context.RequestServices.GetRequiredService<IOptions<PasswordResetOptions>>().Value.RequestsPerIpPer15Minutes,
                    Window = TimeSpan.FromMinutes(15),
                    QueueLimit = 0
                });

            if (HttpMethods.IsPost(context.Request.Method) && MatchedPage(context) == "/Auth/ResetPassword")
                return RateLimitPartition.GetFixedWindowLimiter("reset-password:" + context.Connection.RemoteIpAddress, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = context.RequestServices.GetRequiredService<IOptions<PasswordResetOptions>>().Value.ResetsPerIpPer15Minutes,
                    Window = TimeSpan.FromMinutes(15),
                    QueueLimit = 0
                });

            var userKey = context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "anonymous";
            if (HttpMethods.IsPost(context.Request.Method) && string.Equals(MatchedPage(context), "/MyActions", StringComparison.Ordinal)
                && string.Equals(MatchedHandler(context), "SendToCalendar", StringComparison.OrdinalIgnoreCase))
                return RateLimitPartition.GetFixedWindowLimiter("calendar:" + userKey, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = context.RequestServices.GetRequiredService<IConfiguration>().GetValue("EmailSettings:CalendarResendLimitPerHour", 5),
                    Window = TimeSpan.FromHours(1),
                    QueueLimit = 0
                });

            var isShare = HttpMethods.IsPost(context.Request.Method) &&
                          ((string.Equals(MatchedPage(context), "/Details", StringComparison.Ordinal) &&
                            string.Equals(MatchedHandler(context), "Share", StringComparison.OrdinalIgnoreCase)) ||
                           (string.Equals(MatchedPage(context), "/Series/Show", StringComparison.Ordinal) &&
                            string.Equals(MatchedHandler(context), "SendAgenda", StringComparison.OrdinalIgnoreCase)));
            if (!isShare) return RateLimitPartition.GetNoLimiter("unlimited");

            return RateLimitPartition.GetFixedWindowLimiter("share:" + userKey, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = context.RequestServices.GetRequiredService<IConfiguration>().GetValue("EmailSettings:ShareLimitPerHour", 10),
                Window = TimeSpan.FromHours(1),
                QueueLimit = 0
            });
        });
    });

    // Uploads: allow recordings up to Upload:MaxMegabytes (+ room for the form itself); the page explains the limit.
    builder.Services.AddOptions<Microsoft.AspNetCore.Http.Features.FormOptions>().Configure<IConfiguration>((o, c) =>
        o.MultipartBodyLengthLimit = (c.GetValue("Upload:MaxMegabytes", 300) + 5) * 1024L * 1024L);
    builder.Services.AddOptions<Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions>().Configure<IConfiguration>((o, c) =>
        o.Limits.MaxRequestBodySize = (c.GetValue("Upload:MaxMegabytes", 300) + 5) * 1024L * 1024L);

    builder.Services.AddSignalR();
    builder.Services.AddSingleton<MeetingWeb.Services.PublicSite.SiteCatalog>();
    builder.Services.AddSingleton<MeetingWeb.Services.PublicSite.UploadRules>();
    builder.Services.AddRazorPages();

    var app = builder.Build();

    // =========================================================================
    // STEP 2: Install the schema separately (ADR-0009), then enable full logging
    // =========================================================================
    //   dotnet run -- migrate   -> Apply EF migrations and install Hangfire tables, then exit (Compose "migrate" service,
    //                              using briefyn_migrator with schema permissions). Web (briefyn_app) only reads/writes.
    if (args.Contains("migrate"))
    {
        using var scope = app.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.Migrate();
        // Creating the storage with PrepareSchemaIfNecessary installs (or upgrades) Hangfire's PostgreSQL schema and tables.
        // A failed installation must fail the migrate step instead of allowing degraded startup.
        var storageOptions = new PostgreSqlStorageOptions
        {
            PrepareSchemaIfNecessary = true,
            AllowDegradedModeWithoutStorage = false
        };
        _ = new PostgreSqlStorage(new NpgsqlConnectionFactory(connectionString, storageOptions), storageOptions);
        Log.Information("migrate: veritabanı şeması hazır.");
        return;
    }

    // Tests create their own database (SQLite, EnsureCreated) and do not use the database log sink.
    if (!isTesting)
    {
        using (var scope = app.Services.CreateScope())
        {
            var pending = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.GetPendingMigrations().ToList();
            if (pending.Count > 0)
            {
                throw new InvalidOperationException($"Veritabanı şeması eski ({string.Join(", ", pending)}). Önce migrate adımını çalıştırın.");
            }
        }

        // The database is confirmed to exist; switch to the main logger.
        Log.Information("Veritabanı loglamasına geçiliyor...");
        Log.CloseAndFlush(); // Close and flush the temporary logger

        // ADR-0009: log framework details (request URLs, invitation links, SQL commands) only at Warning or above;
        // the database stores only warnings and errors (30-day retention, LogCleanupService). Migrations create the Logs table.
        Log.Logger = new LoggerConfiguration()
            .ApplyLevels()
            .WriteTo.Console() // Keep console logging enabled for Docker logs
            .WriteTo.File("logs/ai-service-log-.txt", rollingInterval: RollingInterval.Day) // File copy of the log
            .WriteTo.PostgreSQL(
                connectionString: connectionString,
                tableName: "Logs",
                columnOptions: new Dictionary<string, ColumnWriterBase>
                {
                    ["Message"] = new RenderedMessageColumnWriter(NpgsqlDbType.Text),
                    ["MessageTemplate"] = new MessageTemplateColumnWriter(NpgsqlDbType.Text),
                    ["Level"] = new LevelColumnWriter(renderAsText: true, NpgsqlDbType.Varchar),
                    ["TimeStamp"] = new TimestampColumnWriter(NpgsqlDbType.TimestampTz),
                    ["Exception"] = new ExceptionColumnWriter(NpgsqlDbType.Text),
                    ["Properties"] = new PropertiesColumnWriter(NpgsqlDbType.Text)
                },
                restrictedToMinimumLevel: Serilog.Events.LogEventLevel.Warning,
                useCopy: false,
                schemaName: "public",
                needAutoCreateTable: false)
            .CreateLogger();
    }
    // =========================================================================

    // --- HTTP REQUEST PIPELINE (MIDDLEWARE) ---
    if (app.Environment.IsDevelopment())
    {
        app.UseMigrationsEndPoint();
    }
    else
    {
        app.UseExceptionHandler("/Error");
        app.UseHsts();
    }

    // Skip HTTPS redirection in Docker to avoid container edge cases
    if (!app.Environment.IsDevelopment() && Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") != "true")
    {
        app.UseHttpsRedirection();
    }

    // S2: wwwroot/uploads may still hold recordings from before the private audio store; only avatars stay public.
    app.Use(async (context, next) =>
    {
        var path = context.Request.Path;
        if (path.StartsWithSegments("/uploads") && !path.StartsWithSegments("/uploads/avatars"))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        await next();
    });

    // The framework's built-in account pages (/Identity/...) come with AddDefaultIdentity; the app has its own sign-up,
    // sign-in and profile pages and uses only the built-in logout. The rest is closed: its sign-up skips the consent and
    // the personal space, and its account deletion does not fit the v2 schema (ADR-0009).
    app.Use(async (context, next) =>
    {
        var path = context.Request.Path;
        if (path.StartsWithSegments("/Identity") && !path.StartsWithSegments("/Identity/Account/Logout"))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        await next();
    });

    // Empty error responses (404, 401, ...) are re-rendered as a friendly page instead of the browser's blank one.
    app.UseStatusCodePagesWithReExecute("/Durum/{0}");

    app.UseStaticFiles();
    app.UseRouting();
    app.UseSession();
    app.UseAuthentication();
    app.UseAuthorization();
    app.UseRateLimiter();

    if (!isTesting)
    {
        app.UseHangfireDashboard("/hangfire", new DashboardOptions
        {
            Authorization = new[] { new HangfireAuthorizationFilter() }
        });

        // Daily sweep of recordings left behind by failed analyses (see AudioCleanupService).
        app.Services.GetRequiredService<IRecurringJobManager>()
            .AddOrUpdate<IAudioCleanupService>("audio-cleanup", s => s.RunAsync(), Cron.Daily());
        app.Services.GetRequiredService<IRecurringJobManager>()
            .AddOrUpdate<ILogCleanupService>("log-cleanup", s => s.RunAsync(), Cron.Daily());
        app.Services.GetRequiredService<IRecurringJobManager>()
            .AddOrUpdate<IAccountDeletionService>("account-deletion", s => s.RunAsync(), Cron.Daily());
        // Sweep after account deletion and before the 09:00 reminders, in Turkey's time zone.
        app.Services.GetRequiredService<IRecurringJobManager>()
            .AddOrUpdate<ICalendarSyncService>("calendar-sweep", s => s.SweepAsync(), Cron.Daily(4), new RecurringJobOptions { TimeZone = DisplayTime.Zone });
        var reminderHour = builder.Configuration.GetValue<int>("Reminders:Hour", 9);
        app.Services.GetRequiredService<IRecurringJobManager>()
            .AddOrUpdate<IOverdueReminderService>("overdue-reminders", s => s.RunAsync(), Cron.Daily(reminderHour), new RecurringJobOptions { TimeZone = DisplayTime.Zone });
    }

    app.MapHub<MeetingWeb.Hubs.MeetingHub>("/meetingHub");
    app.MapPost(ZoomWebhookHandler.Path, (HttpRequest request, ZoomWebhookHandler handler) => handler.HandleAsync(request));
    app.MapRazorPages();

    Log.Information("Web uygulaması dinlemeye başladı...");
    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Uygulama beklenmedik şekilde çöktü!");
    // A failed "migrate" must not look successful to Docker Compose, which would then start the web service.
    Environment.ExitCode = 1;
    // WebApplicationFactory must see the original startup failure, not just a missing IHost.
    if (isTesting) throw;
}
finally
{
    Log.CloseAndFlush();
}

// Allow WebApplicationFactory (integration tests) to access Program.
public partial class Program
{
    private static readonly object TestEncryptionLock = new();
    private static bool _testEncryptionInitialized;

    internal static void InitializeTestEncryption(IConfiguration configuration)
    {
        lock (TestEncryptionLock)
        {
            if (_testEncryptionInitialized) return;
            EncryptionHelper.Initialize(configuration);
            _testEncryptionInitialized = true;
        }
    }
}
