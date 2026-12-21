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
builder.Services.AddSignalR();

// PostgreSQL via EF Core (user configures ConnectionStrings:DefaultConnection in appsettings.json)
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? "Host=localhost;Port=5432;Database=rubiktrainer;Username=postgres;Password=postgres";

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(connectionString));

// Application services
builder.Services.AddScoped<WcaStatsService>();
builder.Services.AddSingleton<JwtService>();
builder.Services.AddSingleton<SoloRoomManager>();

// JWT Authentication (supports both Bearer header & SignalR ?access_token=...)
var jwtKey = builder.Configuration["Jwt:Key"] ?? "RubikTrainerSuperSecretDevKey_ChangeInProduction_2026!";
var jwtIssuer = builder.Configuration["Jwt:Issuer"] ?? "RubikTrainer";
var jwtAudience = builder.Configuration["Jwt:Audience"] ?? "RubikTrainerClient";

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

// CORS (allow any origin with credentials so Vercel preview/prod & SignalR work seamlessly)
builder.Services.AddCors(options =>
{
    options.AddPolicy("Frontend", policy =>
    {
        policy.SetIsOriginAllowed(_ => true)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials();
    });
});

var app = builder.Build();

// Auto-create schema if DB is reachable (convenient for initial setup; EF migrations also supported)
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    try
    {
        db.Database.EnsureCreated();
        db.Database.ExecuteSqlRaw("""
            ALTER TABLE "Users" ADD COLUMN IF NOT EXISTS "Role" integer NOT NULL DEFAULT 2;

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
