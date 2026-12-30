using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RubikTrainer.Api.Data;
using RubikTrainer.Api.DTOs;
using RubikTrainer.Api.Models;
using RubikTrainer.Api.Services;

namespace RubikTrainer.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/[controller]")]
public class AnalyticsController(AppDbContext db) : ControllerBase
{
    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    private static DateTime ToVietnamTime(DateTime utc) =>
        DateTime.SpecifyKind(utc, DateTimeKind.Utc) + VietnamOffset;

    [HttpGet("me")]
    public async Task<ActionResult<PlayerAnalyticsResponse>> GetMyAnalytics(
        [FromQuery] string eventType = "333",
        [FromQuery] string range = "30d",
        [FromQuery] Guid? sessionId = null)
    {
        var userId = CurrentUserId;
        var normalizedEvent = string.IsNullOrWhiteSpace(eventType) ? "333" : eventType.Trim().ToLowerInvariant();
        var normalizedRange = (range ?? "30d").Trim().ToLowerInvariant();

        var nowUtc = DateTime.UtcNow;
        DateTime? cutoffUtc = normalizedRange switch
        {
            "7d" => nowUtc.AddDays(-7),
            "30d" => nowUtc.AddDays(-30),
            "90d" => nowUtc.AddDays(-90),
            _ => null
        };

        // Sessions & available events
        var allUserSessions = await db.Sessions
            .AsNoTracking()
            .Where(s => s.UserId == userId)
            .OrderByDescending(s => s.IsDefault)
            .ThenBy(s => s.CreatedAt)
            .Select(s => new SessionDto(s.Id, s.Name, s.EventType, s.IsDefault, s.Solves.Count, s.CreatedAt))
            .ToListAsync();

        var availableEvents = allUserSessions
            .Select(s => s.EventType.ToLowerInvariant())
            .Append("333")
            .Distinct()
            .OrderBy(e => e == "333" ? "" : e)
            .ToList();

        var eventSessions = allUserSessions
            .Where(s => string.Equals(s.EventType, normalizedEvent, StringComparison.OrdinalIgnoreCase))
            .ToList();

        Guid? validSessionId = sessionId.HasValue && eventSessions.Any(s => s.Id == sessionId.Value)
            ? sessionId.Value
            : null;

        // Fetch all solves for this event (and optional session) ordered chronologically
        var solvesQuery = db.Solves
            .AsNoTracking()
            .Where(s => s.UserId == userId && s.EventType == normalizedEvent);

        if (validSessionId.HasValue)
        {
            solvesQuery = solvesQuery.Where(s => s.SessionId == validSessionId.Value);
        }

        var allEventSolves = await solvesQuery
            .OrderBy(s => s.CreatedAt)
            .Select(s => new SolveProjection(
                s.Id,
                s.RawMs,
                s.Penalty,
                s.EffectiveMs,
                s.InspectionMs,
                s.OllCaseId,
                s.PllCaseId,
                s.Ao5Ms,
                s.Ao12Ms,
                s.CreatedAt))
            .ToListAsync();

        var rangeSolves = cutoffUtc.HasValue
            ? allEventSolves.Where(s => s.CreatedAt >= cutoffUtc.Value).ToList()
            : allEventSolves;

        // Previous period solves for Ao50 delta comparison
        int? previousAo50Ms = null;
        if (cutoffUtc.HasValue)
        {
            var span = nowUtc - cutoffUtc.Value;
            var prevStart = cutoffUtc.Value - span;
            var prevSolves = allEventSolves
                .Where(s => s.CreatedAt >= prevStart && s.CreatedAt < cutoffUtc.Value)
                .Select(s => s.EffectiveMs)
                .ToList();
            if (prevSolves.Count >= 50)
            {
                previousAo50Ms = WcaStatsService.CalculateTrimmedAverage(prevSolves.TakeLast(50).ToList())?.ValueMs;
            }
            else if (prevSolves.Count >= 12)
            {
                previousAo50Ms = WcaStatsService.CalculateTrimmedAverage(prevSolves.TakeLast(12).ToList())?.ValueMs;
            }
        }
        else if (rangeSolves.Count >= 100)
        {
            var firstHalf = rangeSolves.Take(rangeSolves.Count / 2).Select(s => s.EffectiveMs).ToList();
            previousAo50Ms = WcaStatsService.CalculateTrimmedAverage(firstHalf.TakeLast(50).ToList())?.ValueMs;
        }

        // Parallel-safe sequential EF queries on same DbContext
        var algSolves = await db.AlgPracticeSolves
            .AsNoTracking()
            .Where(a => a.UserId == userId)
            .OrderByDescending(a => a.CreatedAt)
            .ToListAsync();

        var learnedCases = await db.UserLearnedCases
            .AsNoTracking()
            .Where(l => l.UserId == userId)
            .ToListAsync();

        var llComboSolves = await db.LlComboSolves
            .AsNoTracking()
            .Where(c => c.UserId == userId)
            .OrderByDescending(c => c.CreatedAt)
            .ToListAsync();

        var dailyDates = await db.DailyChallengeEntries
            .AsNoTracking()
            .Where(d => d.UserId == userId)
            .Select(d => d.DateKey)
            .ToListAsync();

        var matches = await db.Matches
            .AsNoTracking()
            .Include(m => m.Player1)
            .Include(m => m.Player2)
            .Include(m => m.Rounds)
            .Where(m => (m.Player1Id == userId || m.Player2Id == userId) && m.Status == "FINISHED")
            .OrderByDescending(m => m.CreatedAt)
            .ToListAsync();

        var filteredMatches = cutoffUtc.HasValue
            ? matches.Where(m => m.CreatedAt >= cutoffUtc.Value && string.Equals(m.EventType, normalizedEvent, StringComparison.OrdinalIgnoreCase)).ToList()
            : matches.Where(m => string.Equals(m.EventType, normalizedEvent, StringComparison.OrdinalIgnoreCase)).ToList();

        // 1. Heatmap & Streaks (all activity across last 112 days + all-time streak)
        var (heatmap, currentStreak, longestStreak) = BuildHeatmapAndStreaks(
            allEventSolves.Select(s => s.CreatedAt),
            algSolves.Select(a => a.CreatedAt),
            llComboSolves.Select(c => c.CreatedAt),
            dailyDates,
            nowUtc);

        // 2. KPI
        var kpi = BuildKpi(rangeSolves, previousAo50Ms, currentStreak, longestStreak);

        // 3. Trend & PB progression
        var trend = BuildTrend(rangeSolves);

        // 4. Histogram
        var histogram = BuildHistogram(rangeSolves);

        // 5. Inspection
        var inspection = BuildInspection(rangeSolves);

        // 6. CFOP & Weakest Cases
        var cfop = BuildCfop(algSolves, learnedCases, llComboSolves, rangeSolves, nowUtc);

        // 7. Habits (Time of Day & Fatigue Curve)
        var timeOfDay = BuildTimeOfDay(rangeSolves);
        var fatigue = BuildFatigueCurve(rangeSolves);
        var habits = new AnalyticsHabitsDto(heatmap, timeOfDay, fatigue);

        // 8. 1v1 Solo Battle Psychology
        var battle = BuildBattle(userId, filteredMatches, rangeSolves);

        // 9. Actionable Insights
        var insights = BuildInsights(kpi, inspection, cfop, habits, battle);

        return Ok(new PlayerAnalyticsResponse(
            normalizedEvent,
            normalizedRange,
            validSessionId,
            availableEvents,
            eventSessions,
            kpi,
            insights,
            trend,
            histogram,
            inspection,
            cfop,
            habits,
            battle));
    }

    private sealed record SolveProjection(
        Guid Id,
        int RawMs,
        string Penalty,
        int? EffectiveMs,
        int? InspectionMs,
        string? OllCaseId,
        string? PllCaseId,
        int? Ao5Ms,
        int? Ao12Ms,
        DateTime CreatedAt);

    private static AnalyticsKpiDto BuildKpi(
        List<SolveProjection> solves,
        int? previousAo50Ms,
        int currentStreak,
        int longestStreak)
    {
        var validTimes = solves.Where(s => s.EffectiveMs.HasValue).Select(s => s.EffectiveMs!.Value).ToList();
        int? bestSingle = validTimes.Count > 0 ? validTimes.Min() : null;
        int? meanMs = validTimes.Count > 0 ? (int)Math.Round(validTimes.Average()) : null;

        int? stdDevMs = null;
        double? cvPct = null;
        if (validTimes.Count >= 2 && meanMs.HasValue && meanMs.Value > 0)
        {
            double avg = validTimes.Average();
            double variance = validTimes.Sum(t => Math.Pow(t - avg, 2)) / validTimes.Count;
            double sd = Math.Sqrt(variance);
            stdDevMs = (int)Math.Round(sd);
            cvPct = Math.Round((sd / avg) * 100.0, 1);
        }

        // Recompute rolling Ao5, Ao12, Ao50 on rangeSolves
        int? bestAo5 = null;
        int? bestAo12 = null;
        int? currentAo50 = null;
        var effList = solves.Select(s => s.EffectiveMs).ToList();

        for (int i = 0; i < effList.Count; i++)
        {
            if (i >= 4)
            {
                var ao5 = WcaStatsService.CalculateTrimmedAverage(effList.GetRange(i - 4, 5));
                if (ao5?.ValueMs is int v5 && (!bestAo5.HasValue || v5 < bestAo5.Value)) bestAo5 = v5;
            }
            if (i >= 11)
            {
                var ao12 = WcaStatsService.CalculateTrimmedAverage(effList.GetRange(i - 11, 12));
                if (ao12?.ValueMs is int v12 && (!bestAo12.HasValue || v12 < bestAo12.Value)) bestAo12 = v12;
            }
        }

        if (effList.Count >= 50)
        {
            currentAo50 = WcaStatsService.CalculateTrimmedAverage(effList.GetRange(effList.Count - 50, 50))?.ValueMs;
        }
        else if (effList.Count >= 12)
        {
            currentAo50 = WcaStatsService.CalculateTrimmedAverage(effList.GetRange(effList.Count - 12, 12))?.ValueMs;
        }

        int okCount = solves.Count(s => s.Penalty == SolvePenalty.Ok);
        int plus2Count = solves.Count(s => s.Penalty == SolvePenalty.Plus2);
        int dnfCount = solves.Count(s => s.Penalty == SolvePenalty.Dnf);

        return new AnalyticsKpiDto(
            solves.Count,
            validTimes.Count,
            bestSingle,
            bestAo5,
            bestAo12,
            currentAo50,
            previousAo50Ms,
            meanMs,
            stdDevMs,
            cvPct,
            okCount,
            plus2Count,
            dnfCount,
            currentStreak,
            longestStreak);
    }

    private static List<AnalyticsTrendPointDto> BuildTrend(List<SolveProjection> solves)
    {
        if (solves.Count == 0) return [];

        var effList = solves.Select(s => s.EffectiveMs).ToList();
        var rawPoints = new List<AnalyticsTrendPointDto>(solves.Count);
        int? runningBestSingle = null;
        int? runningBestAo5 = null;

        for (int i = 0; i < solves.Count; i++)
        {
            var s = solves[i];
            int? ao5 = i >= 4 ? WcaStatsService.CalculateTrimmedAverage(effList.GetRange(i - 4, 5))?.ValueMs : null;
            int? ao12 = i >= 11 ? WcaStatsService.CalculateTrimmedAverage(effList.GetRange(i - 11, 12))?.ValueMs : null;
            int? ao50 = i >= 49 ? WcaStatsService.CalculateTrimmedAverage(effList.GetRange(i - 49, 50))?.ValueMs : null;

            bool isPbSingle = false;
            if (s.EffectiveMs.HasValue && (!runningBestSingle.HasValue || s.EffectiveMs.Value < runningBestSingle.Value))
            {
                isPbSingle = runningBestSingle.HasValue; // mark PB improvements after first solve
                runningBestSingle = s.EffectiveMs.Value;
            }

            bool isPbAo5 = false;
            if (ao5.HasValue && (!runningBestAo5.HasValue || ao5.Value < runningBestAo5.Value))
            {
                isPbAo5 = runningBestAo5.HasValue;
                runningBestAo5 = ao5.Value;
            }

            var vn = ToVietnamTime(s.CreatedAt);
            rawPoints.Add(new AnalyticsTrendPointDto(
                vn.ToString("dd/MM"),
                s.CreatedAt,
                s.EffectiveMs,
                ao5,
                ao12,
                ao50,
                isPbSingle,
                isPbAo5));
        }

        // Downsample to max 45 points while preserving PB points and latest point
        const int maxPoints = 45;
        if (rawPoints.Count <= maxPoints) return rawPoints;

        var sampled = new List<AnalyticsTrendPointDto>(maxPoints + 10);
        double step = (double)(rawPoints.Count - 1) / (maxPoints - 1);
        var pickedIndices = new HashSet<int>();

        for (int k = 0; k < maxPoints; k++)
        {
            pickedIndices.Add((int)Math.Round(k * step));
        }
        for (int i = 0; i < rawPoints.Count; i++)
        {
            if (rawPoints[i].IsPbAo5 || rawPoints[i].IsPbSingle)
            {
                pickedIndices.Add(i);
            }
        }

        foreach (var idx in pickedIndices.OrderBy(x => x))
        {
            sampled.Add(rawPoints[idx]);
        }

        return sampled;
    }

    private static List<AnalyticsHistogramBinDto> BuildHistogram(List<SolveProjection> solves)
    {
        var valid = solves.Where(s => s.EffectiveMs.HasValue).Select(s => s.EffectiveMs!.Value).OrderBy(x => x).ToList();
        if (valid.Count == 0) return [];

        int p10 = valid[(int)(valid.Count * 0.1)];
        int p90 = valid[Math.Min(valid.Count - 1, (int)(valid.Count * 0.9))];
        int spread = Math.Max(2000, p90 - p10);

        int stepMs = spread switch
        {
            <= 3000 => 1000,
            <= 8000 => 2000,
            <= 16000 => 3000,
            <= 30000 => 5000,
            _ => 10000
        };

        int startMs = Math.Max(0, (p10 / stepMs) * stepMs);
        int binCount = 6;
        var bins = new List<AnalyticsHistogramBinDto>();

        // Underflow bin if startMs > 0 and there are solves below it
        if (startMs > 0 && valid.Any(t => t < startMs))
        {
            bins.Add(new AnalyticsHistogramBinDto(
                $"<{startMs / 1000}s",
                0,
                startMs,
                valid.Count(t => t < startMs)));
        }

        for (int i = 0; i < binCount - 1; i++)
        {
            int lo = startMs + i * stepMs;
            int hi = lo + stepMs;
            bins.Add(new AnalyticsHistogramBinDto(
                $"{lo / 1000}-{hi / 1000}s",
                lo,
                hi,
                valid.Count(t => t >= lo && t < hi)));
        }

        int lastLo = startMs + (binCount - 1) * stepMs;
        bins.Add(new AnalyticsHistogramBinDto(
            $"{lastLo / 1000}s+",
            lastLo,
            int.MaxValue,
            valid.Count(t => t >= lastLo)));

        return bins;
    }

    private static AnalyticsInspectionDto BuildInspection(List<SolveProjection> solves)
    {
        var withInsp = solves.Where(s => s.InspectionMs.HasValue && s.InspectionMs.Value > 0).ToList();
        if (withInsp.Count == 0)
        {
            return new AnalyticsInspectionDto(0, null, []);
        }

        int avgInsp = (int)Math.Round(withInsp.Average(s => s.InspectionMs!.Value));

        var defs = new (string Label, string Tone, Func<int, bool> Match)[]
        {
            ("Vội (< 5s)", "danger", ms => ms < 5000),
            ("Nhanh (5–8s)", "info", ms => ms >= 5000 && ms < 8000),
            ("Chuẩn (8–13s)", "success", ms => ms >= 8000 && ms <= 13000),
            ("Sát giờ (> 13s)", "warning", ms => ms > 13000),
        };

        var buckets = defs.Select(d =>
        {
            var matched = withInsp.Where(s => d.Match(s.InspectionMs!.Value)).ToList();
            var validTimes = matched.Where(s => s.EffectiveMs.HasValue).Select(s => s.EffectiveMs!.Value).ToList();
            int? avgSolve = validTimes.Count > 0 ? (int)Math.Round(validTimes.Average()) : null;
            double pct = Math.Round((double)matched.Count / withInsp.Count * 100.0, 1);
            return new AnalyticsInspectionBucketDto(d.Label, d.Tone, matched.Count, pct, avgSolve);
        }).ToList();

        return new AnalyticsInspectionDto(withInsp.Count, avgInsp, buckets);
    }

    private static AnalyticsCfopDto BuildCfop(
        List<AlgPracticeSolve> algSolves,
        List<UserLearnedCase> learnedCases,
        List<LlComboSolve> llCombos,
        List<SolveProjection> rangeSolves,
        DateTime nowUtc)
    {
        // Category averages from AlgPracticeSolves
        var catAvgMs = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var cat in new[] { "f2l", "oll", "pll" })
        {
            var valid = algSolves
                .Where(a => string.Equals(a.Category, cat, StringComparison.OrdinalIgnoreCase) && a.EffectiveMs.HasValue)
                .Select(a => a.EffectiveMs!.Value)
                .ToList();
            if (valid.Count > 0) catAvgMs[cat] = (int)Math.Round(valid.Average());
        }

        // Slow count per category (cases with avg > 1.2x category avg and >= 2 solves)
        var slowCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["f2l"] = 0,
            ["oll"] = 0,
            ["pll"] = 0
        };

        var weakCases = new List<AnalyticsWeakCaseDto>();
        foreach (var grp in algSolves.GroupBy(a => new { Cat = a.Category.ToLowerInvariant(), a.CaseId }))
        {
            var items = grp.ToList();
            var valid = items.Where(x => x.EffectiveMs.HasValue).Select(x => x.EffectiveMs!.Value).ToList();
            if (valid.Count == 0) continue;

            int avg = (int)Math.Round(valid.Average());
            int catBase = catAvgMs.TryGetValue(grp.Key.Cat, out var b) ? b : avg;
            int diff = avg - catBase;
            double penRate = Math.Round((double)items.Count(x => x.Penalty != SolvePenalty.Ok) / items.Count * 100.0, 1);
            int daysAgo = Math.Max(0, (int)(nowUtc - items.Max(x => x.CreatedAt)).TotalDays);

            if (valid.Count >= 2 && avg > catBase * 1.2)
            {
                if (slowCounts.ContainsKey(grp.Key.Cat)) slowCounts[grp.Key.Cat]++;
            }

            if (grp.Key.Cat is "oll" or "pll")
            {
                string tag = (diff > 300 && penRate >= 10)
                    ? "Chậm & hay +2"
                    : diff > 300
                        ? "Chậm hơn TB"
                        : daysAgo >= 14
                            ? $"Lâu chưa ôn ({daysAgo} ngày)"
                            : penRate >= 10
                                ? "Hay +2 / DNF"
                                : "Ổn định";

                weakCases.Add(new AnalyticsWeakCaseDto(
                    grp.Key.CaseId,
                    grp.Key.Cat,
                    avg,
                    diff,
                    items.Count,
                    penRate,
                    daysAgo,
                    tag));
            }
        }

        // If user has tagged OLL/PLL on regular timer solves but few AlgPracticeSolves, supplement weakCases
        if (weakCases.Count < 5)
        {
            var existingIds = weakCases.Select(w => w.CaseId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var validRangeAvg = rangeSolves.Where(s => s.EffectiveMs.HasValue).Select(s => s.EffectiveMs!.Value).DefaultIfEmpty(0).Average();
            int baseSolveAvg = (int)Math.Round(validRangeAvg);

            void AddFromTagged(string cat, Func<SolveProjection, string?> selector)
            {
                foreach (var g in rangeSolves.Where(s => !string.IsNullOrWhiteSpace(selector(s))).GroupBy(s => selector(s)!))
                {
                    if (existingIds.Contains(g.Key)) continue;
                    var list = g.ToList();
                    var valid = list.Where(x => x.EffectiveMs.HasValue).Select(x => x.EffectiveMs!.Value).ToList();
                    if (valid.Count == 0) continue;
                    int avg = (int)Math.Round(valid.Average());
                    int diff = baseSolveAvg > 0 ? avg - baseSolveAvg : 0;
                    double penRate = Math.Round((double)list.Count(x => x.Penalty != SolvePenalty.Ok) / list.Count * 100.0, 1);
                    int daysAgo = Math.Max(0, (int)(nowUtc - list.Max(x => x.CreatedAt)).TotalDays);
                    weakCases.Add(new AnalyticsWeakCaseDto(
                        g.Key,
                        cat,
                        avg,
                        diff,
                        list.Count,
                        penRate,
                        daysAgo,
                        diff > 500 ? "Kéo chậm full solve" : "Ghi nhận từ Timer"));
                }
            }

            AddFromTagged("oll", s => s.OllCaseId);
            AddFromTagged("pll", s => s.PllCaseId);
        }

        var topWeak = weakCases
            .OrderByDescending(w => w.DiffMs)
            .ThenByDescending(w => w.PenaltyRatePct)
            .Take(12)
            .ToList();

        var mastery = new List<AnalyticsAlgMasteryItemDto>
        {
            new("f2l", "F2L (41 cases)", learnedCases.Count(l => l.Category.Equals("f2l", StringComparison.OrdinalIgnoreCase)), 41, slowCounts["f2l"]),
            new("oll", "OLL (57 cases)", learnedCases.Count(l => l.Category.Equals("oll", StringComparison.OrdinalIgnoreCase)), 57, slowCounts["oll"]),
            new("pll", "PLL (21 cases)", learnedCases.Count(l => l.Category.Equals("pll", StringComparison.OrdinalIgnoreCase)), 21, slowCounts["pll"]),
        };

        var validCombos = llCombos.Where(c => c.EffectiveMs.HasValue).Select(c => c.EffectiveMs!.Value).ToList();
        int? avgComboMs = validCombos.Count > 0 ? (int)Math.Round(validCombos.Average()) : null;
        int? avgSeparateSumMs = (catAvgMs.TryGetValue("oll", out var ollAvg) && catAvgMs.TryGetValue("pll", out var pllAvg))
            ? ollAvg + pllAvg
            : null;
        int? overheadMs = (avgComboMs.HasValue && avgSeparateSumMs.HasValue)
            ? avgComboMs.Value - avgSeparateSumMs.Value
            : null;

        return new AnalyticsCfopDto(
            mastery,
            new AnalyticsLlComboSummaryDto(llCombos.Count, avgComboMs, avgSeparateSumMs, overheadMs),
            topWeak);
    }

    private static (List<AnalyticsHeatmapDayDto> Heatmap, int CurrentStreak, int LongestStreak) BuildHeatmapAndStreaks(
        IEnumerable<DateTime> solveTimes,
        IEnumerable<DateTime> algTimes,
        IEnumerable<DateTime> comboTimes,
        IEnumerable<string> dailyDateKeys,
        DateTime nowUtc)
    {
        var countsByDate = new Dictionary<DateOnly, int>();

        void AddTimestamps(IEnumerable<DateTime> times)
        {
            foreach (var dt in times)
            {
                var d = DateOnly.FromDateTime(ToVietnamTime(dt));
                countsByDate[d] = countsByDate.GetValueOrDefault(d) + 1;
            }
        }

        AddTimestamps(solveTimes);
        AddTimestamps(algTimes);
        AddTimestamps(comboTimes);

        foreach (var key in dailyDateKeys)
        {
            if (DateOnly.TryParse(key, out var d))
            {
                countsByDate[d] = countsByDate.GetValueOrDefault(d) + 5;
            }
        }

        var today = DateOnly.FromDateTime(ToVietnamTime(nowUtc));

        // 16 weeks (112 days) ending today
        var heatmap = new List<AnalyticsHeatmapDayDto>(112);
        for (int i = 111; i >= 0; i--)
        {
            var d = today.AddDays(-i);
            heatmap.Add(new AnalyticsHeatmapDayDto(d.ToString("yyyy-MM-dd"), countsByDate.GetValueOrDefault(d)));
        }

        // Streaks across all active dates
        var activeDates = countsByDate.Where(kv => kv.Value > 0).Select(kv => kv.Key).OrderBy(d => d).ToList();
        int longest = 0;
        int run = 0;
        DateOnly? prev = null;
        foreach (var d in activeDates)
        {
            if (prev.HasValue && d == prev.Value.AddDays(1)) run++;
            else run = 1;
            if (run > longest) longest = run;
            prev = d;
        }

        int current = 0;
        var cursor = countsByDate.GetValueOrDefault(today) > 0 ? today : today.AddDays(-1);
        while (countsByDate.GetValueOrDefault(cursor) > 0)
        {
            current++;
            cursor = cursor.AddDays(-1);
        }

        return (heatmap, current, longest);
    }

    private static List<AnalyticsTimeOfDayDto> BuildTimeOfDay(List<SolveProjection> solves)
    {
        var slots = new (string Label, Func<int, bool> Match)[]
        {
            ("Sáng (6h–11h)", h => h >= 6 && h < 11),
            ("Trưa (11h–14h)", h => h >= 11 && h < 14),
            ("Chiều (14h–18h)", h => h >= 14 && h < 18),
            ("Tối (18h–22h)", h => h >= 18 && h < 22),
            ("Khuya (22h–6h)", h => h >= 22 || h < 6),
        };

        var raw = slots.Select(s =>
        {
            var matched = solves.Where(x => s.Match(ToVietnamTime(x.CreatedAt).Hour)).ToList();
            var valid = matched.Where(x => x.EffectiveMs.HasValue).Select(x => x.EffectiveMs!.Value).ToList();
            int? avg = valid.Count > 0 ? (int)Math.Round(valid.Average()) : null;
            double dnfPct = matched.Count > 0 ? Math.Round((double)matched.Count(x => x.Penalty == SolvePenalty.Dnf) / matched.Count * 100.0, 1) : 0;
            return (s.Label, matched.Count, Avg: avg, DnfPct: dnfPct);
        }).ToList();

        var candidates = raw.Where(r => r.Count >= 5 && r.Avg.HasValue).ToList();
        int? bestAvg = candidates.Count > 0 ? candidates.Min(r => r.Avg!.Value) : null;
        int? worstAvg = candidates.Count > 1 ? candidates.Max(r => r.Avg!.Value) : null;

        return raw.Select(r => new AnalyticsTimeOfDayDto(
            r.Label,
            r.Count,
            r.Avg,
            r.DnfPct,
            bestAvg.HasValue && r.Avg == bestAvg && r.Count >= 5,
            worstAvg.HasValue && r.Avg == worstAvg && r.Count >= 5)).ToList();
    }

    private static List<AnalyticsFatiguePointDto> BuildFatigueCurve(List<SolveProjection> solves)
    {
        if (solves.Count == 0) return [];

        // Split into continuous practice sittings (gap > 30 min = new sitting)
        var bucketTimes = new Dictionary<string, List<int>>
        {
            ["1–10"] = [],
            ["11–25"] = [],
            ["26–50"] = [],
            ["51–80"] = [],
            ["80+"] = []
        };

        int indexInSitting = 0;
        DateTime? lastTime = null;

        foreach (var s in solves)
        {
            if (lastTime.HasValue && (s.CreatedAt - lastTime.Value).TotalMinutes > 30)
            {
                indexInSitting = 0;
            }
            indexInSitting++;
            lastTime = s.CreatedAt;

            if (!s.EffectiveMs.HasValue) continue;

            string bucket = indexInSitting switch
            {
                <= 10 => "1–10",
                <= 25 => "11–25",
                <= 50 => "26–50",
                <= 80 => "51–80",
                _ => "80+"
            };
            bucketTimes[bucket].Add(s.EffectiveMs.Value);
        }

        return bucketTimes.Select(kv => new AnalyticsFatiguePointDto(
            kv.Key,
            kv.Value.Count,
            kv.Value.Count > 0 ? (int)Math.Round(kv.Value.Average()) : null)).ToList();
    }

    private static AnalyticsBattleDto BuildBattle(
        Guid userId,
        List<Match> matches,
        List<SolveProjection> practiceSolves)
    {
        var practiceValid = practiceSolves.Where(s => s.EffectiveMs.HasValue).Select(s => s.EffectiveMs!.Value).ToList();
        int? practiceAvg = practiceValid.Count > 0 ? (int)Math.Round(practiceValid.Average()) : null;
        double practicePenPct = practiceSolves.Count > 0
            ? Math.Round((double)practiceSolves.Count(s => s.Penalty != SolvePenalty.Ok) / practiceSolves.Count * 100.0, 1)
            : 0;

        int total = matches.Count;
        int wins = matches.Count(m => m.WinnerId == userId);
        int losses = matches.Count(m => m.WinnerId.HasValue && m.WinnerId != userId);
        double winrate = total > 0 ? Math.Round((double)wins / total * 100.0, 1) : 0;

        var myBattleTimes = new List<int>();
        int myBattleTotalRounds = 0;
        int myBattlePenRounds = 0;
        int clutchPlayed = 0;
        int clutchWins = 0;

        foreach (var m in matches)
        {
            bool isP1 = m.Player1Id == userId;
            var orderedRounds = m.Rounds.OrderBy(r => r.RoundNumber).ToList();
            foreach (var r in orderedRounds)
            {
                myBattleTotalRounds++;
                var myTime = isP1 ? r.P1EffectiveMs : r.P2EffectiveMs;
                var myPen = isP1 ? r.P1Penalty : r.P2Penalty;
                if (myTime.HasValue) myBattleTimes.Add(myTime.Value);
                if (myPen != SolvePenalty.Ok) myBattlePenRounds++;
            }

            // Deciding round (close match: score diff <= 1)
            if (orderedRounds.Count > 0 && Math.Abs(m.Player1Score - m.Player2Score) <= 1)
            {
                var lastRound = orderedRounds[^1];
                if (lastRound.WinnerId.HasValue)
                {
                    clutchPlayed++;
                    if (lastRound.WinnerId == userId) clutchWins++;
                }
            }
        }

        int? battleAvg = myBattleTimes.Count > 0 ? (int)Math.Round(myBattleTimes.Average()) : null;
        int? pressureDelta = (battleAvg.HasValue && practiceAvg.HasValue) ? battleAvg.Value - practiceAvg.Value : null;
        double battlePenPct = myBattleTotalRounds > 0
            ? Math.Round((double)myBattlePenRounds / myBattleTotalRounds * 100.0, 1)
            : 0;
        double clutchRate = clutchPlayed > 0 ? Math.Round((double)clutchWins / clutchPlayed * 100.0, 1) : 0;

        var formatStats = matches
            .GroupBy(m => m.Format)
            .Select(g =>
            {
                int p = g.Count();
                int w = g.Count(x => x.WinnerId == userId);
                return new AnalyticsBattleFormatDto(g.Key, p, w, p > 0 ? Math.Round((double)w / p * 100.0, 1) : 0);
            })
            .OrderByDescending(f => f.Played)
            .ToList();

        var h2h = matches
            .GroupBy(m => m.Player1Id == userId ? m.Player2.DisplayName : m.Player1.DisplayName)
            .Select(g =>
            {
                int played = g.Count();
                int w = g.Count(x => x.WinnerId == userId);
                int l = g.Count(x => x.WinnerId.HasValue && x.WinnerId != userId);
                var myT = new List<int>();
                var oppT = new List<int>();
                foreach (var m in g)
                {
                    bool isP1 = m.Player1Id == userId;
                    foreach (var r in m.Rounds)
                    {
                        var mt = isP1 ? r.P1EffectiveMs : r.P2EffectiveMs;
                        var ot = isP1 ? r.P2EffectiveMs : r.P1EffectiveMs;
                        if (mt.HasValue) myT.Add(mt.Value);
                        if (ot.HasValue) oppT.Add(ot.Value);
                    }
                }
                return new AnalyticsHeadToHeadDto(
                    g.Key,
                    played,
                    w,
                    l,
                    played > 0 ? Math.Round((double)w / played * 100.0, 1) : 0,
                    myT.Count > 0 ? (int)Math.Round(myT.Average()) : null,
                    oppT.Count > 0 ? (int)Math.Round(oppT.Average()) : null);
            })
            .OrderByDescending(x => x.Matches)
            .Take(10)
            .ToList();

        return new AnalyticsBattleDto(
            total,
            wins,
            losses,
            winrate,
            practiceAvg,
            battleAvg,
            pressureDelta,
            practicePenPct,
            battlePenPct,
            clutchPlayed,
            clutchWins,
            clutchRate,
            formatStats,
            h2h);
    }

    private static List<AnalyticsInsightDto> BuildInsights(
        AnalyticsKpiDto kpi,
        AnalyticsInspectionDto inspection,
        AnalyticsCfopDto cfop,
        AnalyticsHabitsDto habits,
        AnalyticsBattleDto battle)
    {
        var list = new List<AnalyticsInsightDto>();

        // 1. Penalty warning
        if (kpi.TotalSolves >= 10)
        {
            double plus2Pct = (double)kpi.Plus2Count / kpi.TotalSolves * 100.0;
            if (plus2Pct >= 5.0)
            {
                list.Add(new AnalyticsInsightDto(
                    "Kiểm soát lỗi +2",
                    "warning",
                    $"Tỷ lệ +2 đang ở mức {plus2Pct:0.1}% ({kpi.Plus2Count}/{kpi.TotalSolves} lượt). Chú ý chỉnh tầng U cuối (AUF) và thả tay chắc hơn khi dừng timer.",
                    "overview"));
            }
            else if (kpi.CurrentAo50Ms.HasValue && kpi.PreviousAo50Ms.HasValue && kpi.CurrentAo50Ms.Value < kpi.PreviousAo50Ms.Value)
            {
                double improved = (kpi.PreviousAo50Ms.Value - kpi.CurrentAo50Ms.Value) / 1000.0;
                list.Add(new AnalyticsInsightDto(
                    "Tiến bộ rõ rệt",
                    "success",
                    $"Ao50 của bạn đã nhanh hơn {improved:0.2}s so với kỳ trước (độ lệch chuẩn ±{(kpi.StdDevMs ?? 0) / 1000.0:0.2}s). Tiếp tục duy trì nhịp luyện hiện tại.",
                    "overview"));
            }
        }

        // 2. Weakest CFOP cases
        var topSlow = cfop.WeakCases.Where(c => c.DiffMs > 250).Take(3).ToList();
        if (topSlow.Count > 0)
        {
            string names = string.Join(", ", topSlow.Select(c => $"{c.CaseId} (+{c.DiffMs / 1000.0:0.2}s)"));
            list.Add(new AnalyticsInsightDto(
                "Case cần luyện ngay",
                "danger",
                $"Các case đang kéo chậm tốc độ nhất: {names}. Ôn nhanh nhóm này trong Cẩm nang CFOP để cải thiện ngay Ao12.",
                "cfop"));
        }

        // 3. Inspection insight
        if (inspection.SampleCount >= 10)
        {
            var fastInsp = inspection.Buckets.FirstOrDefault(b => b.Label.StartsWith("Vội"));
            var idealInsp = inspection.Buckets.FirstOrDefault(b => b.Label.StartsWith("Chuẩn"));
            if (fastInsp?.AvgSolveMs is int fMs && idealInsp?.AvgSolveMs is int iMs && fMs - iMs >= 300)
            {
                list.Add(new AnalyticsInsightDto(
                    "Tối ưu Inspection",
                    "info",
                    $"Khi inspect đủ 8–13s, bạn giải nhanh hơn {(fMs - iMs) / 1000.0:0.2}s so với lúc inspect vội dưới 5s ({fastInsp.Pct:0.#}% số lượt).",
                    "overview"));
            }
        }

        // 4. Time of day or Battle pressure
        var bestSlot = habits.TimeOfDay.FirstOrDefault(t => t.IsBest);
        if (bestSlot is not null && bestSlot.AvgMs.HasValue)
        {
            list.Add(new AnalyticsInsightDto(
                "Khung giờ vàng",
                "info",
                $"Phong độ tốt nhất của bạn nằm ở khung {bestSlot.Slot} với trung bình {bestSlot.AvgMs.Value / 1000.0:0.2}s ({bestSlot.Count} lượt).",
                "habits"));
        }

        if (battle.TotalMatches >= 3 && battle.PressureDeltaMs.HasValue && list.Count < 3)
        {
            if (battle.PressureDeltaMs.Value > 400)
            {
                list.Add(new AnalyticsInsightDto(
                    "Áp lực đấu 1v1",
                    "warning",
                    $"Khi đấu Solo 1v1 bạn chậm hơn luyện tập +{battle.PressureDeltaMs.Value / 1000.0:0.2}s (tỷ lệ lỗi {battle.BattlePenaltyPct:0.1}%). Nên giữ nhịp xoay chậm lại một chút để tránh lock-up.",
                    "battle"));
            }
            else if (battle.PressureDeltaMs.Value < -150)
            {
                list.Add(new AnalyticsInsightDto(
                    "Tâm lý thi đấu tốt",
                    "success",
                    $"Bạn thi đấu 1v1 còn nhanh hơn lúc tập {-battle.PressureDeltaMs.Value / 1000.0:0.2}s (Winrate {battle.WinratePct:0.#}%).",
                    "battle"));
            }
        }

        if (list.Count == 0)
        {
            list.Add(new AnalyticsInsightDto(
                "Bắt đầu thu thập dữ liệu",
                "info",
                "Hãy hoàn thành thêm lượt giải WCA Timer, bật Inspection hoặc luyện OLL/PLL để hệ thống tự động phân tích điểm yếu chính xác hơn.",
                "overview"));
        }

        return list.Take(3).ToList();
    }
}
