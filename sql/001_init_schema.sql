-- =============================================================================
-- RubikTrainer — PostgreSQL Schema Script (DB-First)
-- Khớp 100% với EF Core AppDbContext (Npgsql / PostgreSQL 14+ / Supabase)
-- Có thể chạy trực tiếp trong Supabase SQL Editor, pgAdmin hoặc psql
-- =============================================================================

BEGIN;

-- 1. Users
CREATE TABLE IF NOT EXISTS "Users" (
    "Id"           uuid                        NOT NULL,
    "Email"        character varying(200)      NOT NULL,
    "Username"     character varying(64)       NOT NULL,
    "DisplayName"  character varying(100)      NOT NULL,
    "PasswordHash" text                        NOT NULL,
    "CreatedAt"    timestamp with time zone    NOT NULL DEFAULT NOW(),
    CONSTRAINT "PK_Users" PRIMARY KEY ("Id")
);

CREATE UNIQUE INDEX IF NOT EXISTS "IX_Users_Email"    ON "Users" ("Email");
CREATE UNIQUE INDEX IF NOT EXISTS "IX_Users_Username" ON "Users" ("Username");

-- 2. Sessions
CREATE TABLE IF NOT EXISTS "Sessions" (
    "Id"        uuid                        NOT NULL,
    "UserId"    uuid                        NOT NULL,
    "Name"      character varying(100)      NOT NULL,
    "EventType" character varying(16)       NOT NULL DEFAULT '333',
    "IsDefault" boolean                     NOT NULL DEFAULT FALSE,
    "CreatedAt" timestamp with time zone    NOT NULL DEFAULT NOW(),
    CONSTRAINT "PK_Sessions" PRIMARY KEY ("Id"),
    CONSTRAINT "FK_Sessions_Users_UserId"
        FOREIGN KEY ("UserId") REFERENCES "Users" ("Id") ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS "IX_Sessions_UserId_EventType"
    ON "Sessions" ("UserId", "EventType");

-- 3. Solves
CREATE TABLE IF NOT EXISTS "Solves" (
    "Id"          uuid                        NOT NULL,
    "SessionId"   uuid                        NOT NULL,
    "UserId"      uuid                        NOT NULL,
    "EventType"   character varying(16)       NOT NULL DEFAULT '333',
    "RawMs"       integer                     NOT NULL,
    "Penalty"     character varying(16)       NOT NULL DEFAULT 'OK',
    "EffectiveMs" integer                     NULL,
    "Scramble"    character varying(256)      NOT NULL,
    "Comment"     character varying(300)      NULL,
    "Ao5Ms"       integer                     NULL,
    "Ao12Ms"      integer                     NULL,
    "Ao5Dnf"      boolean                     NOT NULL DEFAULT FALSE,
    "Ao12Dnf"     boolean                     NOT NULL DEFAULT FALSE,
    "CreatedAt"   timestamp with time zone    NOT NULL DEFAULT NOW(),
    CONSTRAINT "PK_Solves" PRIMARY KEY ("Id"),
    CONSTRAINT "FK_Solves_Sessions_SessionId"
        FOREIGN KEY ("SessionId") REFERENCES "Sessions" ("Id") ON DELETE CASCADE,
    CONSTRAINT "FK_Solves_Users_UserId"
        FOREIGN KEY ("UserId") REFERENCES "Users" ("Id") ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS "IX_Solves_SessionId_CreatedAt"
    ON "Solves" ("SessionId", "CreatedAt");
CREATE INDEX IF NOT EXISTS "IX_Solves_UserId_EventType_CreatedAt"
    ON "Solves" ("UserId", "EventType", "CreatedAt");

-- 4. UserRecords (Materialized PB table for fast Global Leaderboard)
CREATE TABLE IF NOT EXISTS "UserRecords" (
    "UserId"            uuid                        NOT NULL,
    "EventType"         character varying(16)       NOT NULL DEFAULT '333',
    "BestSingleMs"      integer                     NULL,
    "BestSingleSolveId" uuid                        NULL,
    "BestAo5Ms"         integer                     NULL,
    "BestAo12Ms"        integer                     NULL,
    "TotalSolves"       integer                     NOT NULL DEFAULT 0,
    "SoloWins"          integer                     NOT NULL DEFAULT 0,
    "SoloLosses"        integer                     NOT NULL DEFAULT 0,
    "UpdatedAt"         timestamp with time zone    NOT NULL DEFAULT NOW(),
    CONSTRAINT "PK_UserRecords" PRIMARY KEY ("UserId", "EventType"),
    CONSTRAINT "FK_UserRecords_Users_UserId"
        FOREIGN KEY ("UserId") REFERENCES "Users" ("Id") ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS "IX_UserRecords_EventType_BestSingleMs"
    ON "UserRecords" ("EventType", "BestSingleMs");
CREATE INDEX IF NOT EXISTS "IX_UserRecords_EventType_BestAo5Ms"
    ON "UserRecords" ("EventType", "BestAo5Ms");
CREATE INDEX IF NOT EXISTS "IX_UserRecords_EventType_BestAo12Ms"
    ON "UserRecords" ("EventType", "BestAo12Ms");

-- 5. Matches (Solo 1v1 History)
CREATE TABLE IF NOT EXISTS "Matches" (
    "Id"           uuid                        NOT NULL,
    "RoomCode"     character varying(16)       NOT NULL,
    "EventType"    character varying(16)       NOT NULL DEFAULT '333',
    "Format"       character varying(24)       NOT NULL DEFAULT 'FIRST_TO_5',
    "Status"       character varying(24)       NOT NULL DEFAULT 'FINISHED',
    "Player1Id"    uuid                        NOT NULL,
    "Player2Id"    uuid                        NOT NULL,
    "WinnerId"     uuid                        NULL,
    "Player1Score" integer                     NOT NULL DEFAULT 0,
    "Player2Score" integer                     NOT NULL DEFAULT 0,
    "CreatedAt"    timestamp with time zone    NOT NULL DEFAULT NOW(),
    "FinishedAt"   timestamp with time zone    NULL,
    CONSTRAINT "PK_Matches" PRIMARY KEY ("Id"),
    CONSTRAINT "FK_Matches_Users_Player1Id"
        FOREIGN KEY ("Player1Id") REFERENCES "Users" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_Matches_Users_Player2Id"
        FOREIGN KEY ("Player2Id") REFERENCES "Users" ("Id") ON DELETE RESTRICT
);

CREATE INDEX IF NOT EXISTS "IX_Matches_RoomCode"  ON "Matches" ("RoomCode");
CREATE INDEX IF NOT EXISTS "IX_Matches_CreatedAt" ON "Matches" ("CreatedAt");
CREATE INDEX IF NOT EXISTS "IX_Matches_Player1Id" ON "Matches" ("Player1Id");
CREATE INDEX IF NOT EXISTS "IX_Matches_Player2Id" ON "Matches" ("Player2Id");

-- 6. MatchRounds
CREATE TABLE IF NOT EXISTS "MatchRounds" (
    "Id"            uuid                   NOT NULL,
    "MatchId"       uuid                   NOT NULL,
    "RoundNumber"   integer                NOT NULL,
    "Scramble"      character varying(256) NOT NULL,
    "P1EffectiveMs" integer                NULL,
    "P1Penalty"     character varying(16)  NOT NULL DEFAULT 'OK',
    "P2EffectiveMs" integer                NULL,
    "P2Penalty"     character varying(16)  NOT NULL DEFAULT 'OK',
    "WinnerId"      uuid                   NULL,
    CONSTRAINT "PK_MatchRounds" PRIMARY KEY ("Id"),
    CONSTRAINT "FK_MatchRounds_Matches_MatchId"
        FOREIGN KEY ("MatchId") REFERENCES "Matches" ("Id") ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS "IX_MatchRounds_MatchId_RoundNumber"
    ON "MatchRounds" ("MatchId", "RoundNumber");

COMMIT;
