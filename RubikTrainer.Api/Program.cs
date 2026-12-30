using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using RubikTrainer.Api.Data;
using RubikTrainer.Api.Hubs;
using RubikTrainer.Api.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddOpenApi();
builder.Services.AddSignalR(options =>
{
    options.KeepAliveInterval = TimeSpan.FromSeconds(15);
    options.ClientTimeoutInterval = TimeSpan.FromSeconds(45);
    options.HandshakeTimeout = TimeSpan.FromSeconds(15);
    options.MaximumReceiveMessageSize = 64 * 1024;
});

// PostgreSQL via EF Core (user configures ConnectionStrings:DefaultConnection in appsettings.json)
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? "Host=localhost;Port=5432;Database=rubiktrainer;Username=postgres;Password=postgres";

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(connectionString));

// Application services & In-Memory Cache
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<AppCacheService>();
builder.Services.AddScoped<WcaStatsService>();
builder.Services.AddSingleton<JwtService>();
builder.Services.AddSingleton<OnlinePresenceService>();
builder.Services.AddSingleton<SoloRoomManager>();

// JWT Authentication (supports both Bearer header & SignalR ?access_token=...)
const string DefaultDevJwtKey = "RubikTrainerSuperSecretDevKey_ChangeInProduction_2026!";
var jwtKey = builder.Configuration["Jwt:Key"]
    ?? builder.Configuration["JWT_KEY"]
    ?? DefaultDevJwtKey;
var jwtIssuer = builder.Configuration["Jwt:Issuer"]
    ?? builder.Configuration["JWT_ISSUER"]
    ?? "RubikTrainer";
var jwtAudience = builder.Configuration["Jwt:Audience"]
    ?? builder.Configuration["JWT_AUDIENCE"]
    ?? "RubikTrainerClient";

var isUsingDefaultJwtKey = string.IsNullOrWhiteSpace(jwtKey) || jwtKey == DefaultDevJwtKey || jwtKey.Length < 32;
if (!builder.Environment.IsDevelopment() && isUsingDefaultJwtKey)
{
    var strictJwt = builder.Configuration.GetValue<bool>("Jwt:RequireStrictKey");
    if (strictJwt)
        throw new InvalidOperationException("Jwt:Key (hoặc JWT_KEY) phải được cấu hình tối thiểu 32 ký tự trên Production.");
}

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwtIssuer,
            ValidAudience = jwtAudience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey))
        };

        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                var accessToken = context.Request.Query["access_token"];
                var path = context.HttpContext.Request.Path;
                if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/hubs/solo"))
                {
                    context.Token = accessToken;
                }
                return Task.CompletedTask;
            }
        };
    });

builder.Services.AddAuthorization();

// CORS: enforce explicit origin whitelist when configured (supports wildcard like https://*.vercel.app)
var configuredCorsOrigins = (builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? [])
    .Concat((builder.Configuration["Cors:AllowedOrigins"] ?? string.Empty)
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    .Concat((builder.Configuration["CORS_ORIGIN"] ?? string.Empty)
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    .Select(o => o.TrimEnd('/'))
    .Where(o => !string.IsNullOrWhiteSpace(o))
    .Distinct(StringComparer.OrdinalIgnoreCase)
    .ToArray();

var hasCustomProductionOrigins = configuredCorsOrigins.Any(o =>
    !o.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase) &&
    !o.StartsWith("http://127.0.0.1", StringComparison.OrdinalIgnoreCase));

bool IsOriginAllowed(string origin)
{
    if (string.IsNullOrWhiteSpace(origin)) return false;
    var normalized = origin.TrimEnd('/');

    // In Development or if production CORS env isn't set yet, allow localhost + fallback safely
    if (builder.Environment.IsDevelopment() || !hasCustomProductionOrigins)
    {
        if (normalized.StartsWith("http://localhost:", StringComparison.OrdinalIgnoreCase) ||
            normalized.StartsWith("http://127.0.0.1:", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!hasCustomProductionOrigins)
            return true;
    }

    foreach (var pattern in configuredCorsOrigins)
    {
        if (string.Equals(pattern, "*", StringComparison.Ordinal))
            return true;
        if (string.Equals(pattern, normalized, StringComparison.OrdinalIgnoreCase))
            return true;
        if (pattern.Contains("://*.", StringComparison.Ordinal))
        {
            var idx = pattern.IndexOf("://*.", StringComparison.Ordinal);
            var scheme = pattern[..idx];
            var suffix = pattern[(idx + 4)..]; // includes leading dot, e.g. ".vercel.app"
            if (Uri.TryCreate(normalized, UriKind.Absolute, out var uri) &&
                string.Equals(uri.Scheme, scheme, StringComparison.OrdinalIgnoreCase) &&
                uri.Host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
    }

    return false;
}

builder.Services.AddCors(options =>
{
    options.AddPolicy("Frontend", policy =>
    {
        policy.SetIsOriginAllowed(IsOriginAllowed)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials();
    });
});

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    if (isUsingDefaultJwtKey)
        app.Logger.LogCritical("SECURITY WARNING: Jwt:Key đang dùng khóa mặc định dev. Hãy đặt secret Jwt__Key (>= 32 ký tự) trên Production!");
    if (!hasCustomProductionOrigins)
        app.Logger.LogWarning("CORS WARNING: Chưa cấu hình Cors__AllowedOrigins / CORS_ORIGIN trên Production (đang mở fallback). Nên đặt domain Frontend cụ thể (VD: https://your-app.vercel.app,https://*.vercel.app).");
}

// Auto-create schema if DB is reachable (convenient for initial setup; EF migrations also supported)
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    try
    {
        db.Database.EnsureCreated();
        db.Database.ExecuteSqlRaw("""
            ALTER TABLE "Users" ADD COLUMN IF NOT EXISTS "Role" integer NOT NULL DEFAULT 2;
            ALTER TABLE "Solves" ADD COLUMN IF NOT EXISTS "InspectionMs" integer NULL;
            ALTER TABLE "Solves" ADD COLUMN IF NOT EXISTS "OllCaseId" varchar(64) NULL;
            ALTER TABLE "Solves" ADD COLUMN IF NOT EXISTS "PllCaseId" varchar(64) NULL;

            CREATE TABLE IF NOT EXISTS "AlgPracticeSolves" (
                "Id" uuid PRIMARY KEY,
                "UserId" uuid NOT NULL REFERENCES "Users"("Id") ON DELETE CASCADE,
                "CaseId" varchar(64) NOT NULL,
                "Category" varchar(16) NOT NULL,
                "RawMs" integer NOT NULL,
                "Penalty" varchar(16) NOT NULL DEFAULT 'OK',
                "EffectiveMs" integer NULL,
                "CreatedAt" timestamp with time zone NOT NULL DEFAULT NOW()
            );
            CREATE INDEX IF NOT EXISTS "IX_AlgPracticeSolves_UserId_CaseId_CreatedAt"
                ON "AlgPracticeSolves" ("UserId", "CaseId", "CreatedAt" DESC);

            CREATE TABLE IF NOT EXISTS "UserLearnedCases" (
                "UserId" uuid NOT NULL REFERENCES "Users"("Id") ON DELETE CASCADE,
                "CaseId" varchar(64) NOT NULL,
                "Category" varchar(16) NOT NULL,
                "LearnedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
                PRIMARY KEY ("UserId", "CaseId")
            );
            CREATE INDEX IF NOT EXISTS "IX_UserLearnedCases_UserId_Category"
                ON "UserLearnedCases" ("UserId", "Category");

            CREATE TABLE IF NOT EXISTS "AppSettings" (
                "Key" varchar(64) PRIMARY KEY,
                "Value" varchar(256) NOT NULL,
                "UpdatedAt" timestamp with time zone NOT NULL DEFAULT NOW()
            );

            CREATE TABLE IF NOT EXISTS "DailyChallengeEntries" (
                "Id" uuid PRIMARY KEY,
                "DateKey" varchar(16) NOT NULL,
                "UserId" uuid NOT NULL REFERENCES "Users"("Id") ON DELETE CASCADE,
                "SolvesJson" text NOT NULL DEFAULT '[]',
                "Ao5Ms" integer NULL,
                "Ao5Dnf" boolean NOT NULL DEFAULT false,
                "BestSingleMs" integer NULL,
                "SubmittedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
                CONSTRAINT "UQ_DailyChallengeEntries_DateKey_UserId" UNIQUE ("DateKey", "UserId")
            );
            CREATE INDEX IF NOT EXISTS "IX_DailyChallengeEntries_DateKey_Ao5"
                ON "DailyChallengeEntries" ("DateKey", "Ao5Dnf", "Ao5Ms");

            CREATE TABLE IF NOT EXISTS "LlComboSolves" (
                "Id" uuid PRIMARY KEY,
                "UserId" uuid NOT NULL REFERENCES "Users"("Id") ON DELETE CASCADE,
                "OllCaseId" varchar(64) NOT NULL,
                "PllCaseId" varchar(64) NOT NULL,
                "SetupScramble" varchar(256) NOT NULL DEFAULT '',
                "RawMs" integer NOT NULL,
                "InspectionMs" integer NULL,
                "Penalty" varchar(16) NOT NULL DEFAULT 'OK',
                "EffectiveMs" integer NULL,
                "CreatedAt" timestamp with time zone NOT NULL DEFAULT NOW()
            );
            CREATE INDEX IF NOT EXISTS "IX_LlComboSolves_UserId_CreatedAt"
                ON "LlComboSolves" ("UserId", "CreatedAt" DESC);
            CREATE INDEX IF NOT EXISTS "IX_LlComboSolves_UserId_Combo"
                ON "LlComboSolves" ("UserId", "OllCaseId", "PllCaseId");

            CREATE TABLE IF NOT EXISTS "RefreshTokens" (
                "Id" uuid PRIMARY KEY,
                "UserId" uuid NOT NULL REFERENCES "Users"("Id") ON DELETE CASCADE,
                "TokenHash" varchar(128) NOT NULL UNIQUE,
                "ExpiresAt" timestamp with time zone NOT NULL,
                "CreatedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
                "RevokedAt" timestamp with time zone NULL,
                "ReplacedByTokenHash" varchar(128) NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_RefreshTokens_UserId_ExpiresAt"
                ON "RefreshTokens" ("UserId", "ExpiresAt");

            CREATE TABLE IF NOT EXISTS "Friendships" (
                "Id" uuid PRIMARY KEY,
                "RequesterId" uuid NOT NULL REFERENCES "Users"("Id") ON DELETE CASCADE,
                "AddresseeId" uuid NOT NULL REFERENCES "Users"("Id") ON DELETE CASCADE,
                "Status" varchar(16) NOT NULL DEFAULT 'PENDING',
                "CreatedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
                "RespondedAt" timestamp with time zone NULL,
                CONSTRAINT "UQ_Friendships_Requester_Addressee" UNIQUE ("RequesterId", "AddresseeId")
            );
            CREATE INDEX IF NOT EXISTS "IX_Friendships_AddresseeId_Status"
                ON "Friendships" ("AddresseeId", "Status");

            INSERT INTO "UserRecords" ("UserId", "EventType", "TotalSolves", "SoloWins", "SoloLosses", "UpdatedAt")
            SELECT d."UserId", '333', COUNT(*) * 5, 0, 0, NOW()
            FROM "DailyChallengeEntries" d
            LEFT JOIN "UserRecords" r ON r."UserId" = d."UserId" AND r."EventType" = '333'
            WHERE r."UserId" IS NULL
            GROUP BY d."UserId"
            ON CONFLICT ("UserId", "EventType") DO NOTHING;

            UPDATE "UserRecords" r
            SET "TotalSolves" = COALESCE(s.cnt, 0) + COALESCE(d.cnt, 0) * 5
            FROM (
                SELECT u."Id" AS "UserId",
                       (SELECT COUNT(*) FROM "Solves" sv WHERE sv."UserId" = u."Id" AND sv."EventType" = '333') AS cnt
                FROM "Users" u
            ) s
            LEFT JOIN (
                SELECT "UserId", COUNT(*) AS cnt
                FROM "DailyChallengeEntries"
                GROUP BY "UserId"
            ) d ON d."UserId" = s."UserId"
            WHERE r."UserId" = s."UserId"
              AND r."EventType" = '333'
              AND r."TotalSolves" <> COALESCE(s.cnt, 0) + COALESCE(d.cnt, 0) * 5;
        """);

        // Promote configured admin emails/usernames if provided (Admin:Emails / Admin:Usernames)
        var configuredAdmins = (builder.Configuration["Admin:Emails"] ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Concat((builder.Configuration["Admin:Usernames"] ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(x => x.ToLowerInvariant())
            .ToHashSet();

        if (configuredAdmins.Count > 0)
        {
            var matched = db.Users
                .Where(u => u.Role != RubikTrainer.Api.Models.UserRole.Admin &&
                            (configuredAdmins.Contains(u.Email) || configuredAdmins.Contains(u.Username)))
                .ToList();
            if (matched.Count > 0)
            {
                foreach (var u in matched) u.Role = RubikTrainer.Api.Models.UserRole.Admin;
                db.SaveChanges();
            }
        }
    }
    catch (Exception ex)
    {
        app.Logger.LogWarning("Could not auto-connect to PostgreSQL on startup: {Message}. Update ConnectionStrings:DefaultConnection in appsettings.json.", ex.Message);
    }
}

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseCors("Frontend");
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapHub<SoloHub>("/hubs/solo");
app.MapGet("/api/health", () => Results.Ok(new { status = "ok", service = "RubikTrainer.Api" }));

app.Run();
