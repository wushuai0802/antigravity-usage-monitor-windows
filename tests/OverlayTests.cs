using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;

internal static class OverlayTests
{
    private static int _passed;

    private static void Assert(bool cond, string message)
    {
        if (!cond) throw new Exception("ASSERT FAILED: " + message);
        _passed++;
    }

    [STAThread]
    public static int Main(string[] args)
    {
        TestFreeRangeAfterModel();
        TestQuotaWindowAndAlerts();
        TestWindowTitleSessionMatch();
        TestUiaQuotaParser();
        TestNarrowPriorityTrim();
        TestDualSlotQuotaRoundTrip();
        TestBurnRateAndAccountSwitchBoundary();
        TestMilestoneDeduplication();
        TestAutoRefreshGuard();
        TestMultiUnitResetCountdown();
        TestHourPrecisionWeeklyCountdown();
        TestWeeklyWindowNearReset();
        Console.WriteLine("C# OverlayTests passed: " + _passed + " assertions.");
        return 0;
    }

    private static void TestFreeRangeAfterModel()
    {
        // Mirrors real Antigravity 2.0 UIA geometry:
        // Input row: X=874..1633, Model button: X=904..1047, Permission button: X=1452..1567
        var row = new Rect(874, 1080, 759, 28);
        var model = new Rect(904, 1080, 143, 28);
        var others = new[]
        {
            new Rect(876, 1080, 29, 28),
            new Rect(1452, 1080, 115, 28),
            new Rect(1568, 1080, 29, 28),
            new Rect(1602, 1080, 29, 28)
        };
        Rect free = OverlayLayout.FreeRangeAfterModel(row, model, others, 1.0);
        Assert(!free.IsEmpty, "FreeRangeAfterModel should locate gap between model and permission button");
        Assert(free.Left >= 1052 && free.Right <= 1447, "Gap should respect 6px control margins");
        Assert(free.Width >= 385, "Gap width should be ~393px");

        Rect placed = OverlayLayout.PlaceInRange(free.Left, free.Right, free.Top, 300, 24, 1.0);
        Assert(!placed.IsEmpty && placed.Width == 300, "Strip should fit inside gap");
        Rect tooWide = OverlayLayout.PlaceInRange(free.Left, free.Right, free.Top, 500, 24, 1.0);
        Assert(tooWide.IsEmpty, "Oversized strip should refuse placement");
    }

    private static void TestQuotaWindowAndAlerts()
    {
        var now = new DateTime(2026, 11, 24, 3, 0, 0, DateTimeKind.Utc);
        var q5hWarn = QuotaEvaluator.Evaluate("claude", 9.5, now.AddHours(3), now);
        Assert(q5hWarn.WindowKind == "5h", "3h reset must classify as 5h window");
        Assert(q5hWarn.Alert == QuotaAlertLevel.Warn5h, "9.5% in 5h must warn");

        var q5hOk = QuotaEvaluator.Evaluate("gemini", 25.0, now.AddHours(3), now);
        Assert(q5hOk.WindowKind == "5h" && q5hOk.Alert == QuotaAlertLevel.None, "25% in 5h should be normal");

        var q7dCrit = QuotaEvaluator.Evaluate("gemini", 4.0, now.AddDays(3), now);
        Assert(q7dCrit.WindowKind == "7d", ">6h reset must classify as 7d window");
        Assert(q7dCrit.Alert == QuotaAlertLevel.Critical7d, "4% in 7d must trigger critical alert");

        var qPassed = QuotaEvaluator.Evaluate("gemini", 0.0, now.AddMinutes(-5), now);
        Assert(qPassed.Alert == QuotaAlertLevel.ResetPassed && qPassed.CountdownText == "已重置", "Past reset must display 已重置");
    }

    private static void TestWindowTitleSessionMatch()
    {
        var sessions = new Dictionary<string, SessionStats>(StringComparer.OrdinalIgnoreCase)
        {
            { "id-1", new SessionStats { ConversationId = "id-1", Title = "Antigravity Usage Monitor Development Ideas", LastModifiedUtc = DateTime.UtcNow } },
            { "id-2", new SessionStats { ConversationId = "id-2", Title = "Other Task", LastModifiedUtc = DateTime.UtcNow.AddMinutes(-10) } }
        };
        var matched = MonitorSnapshot.MatchSessionByWindowTitle("Antigravity - 电脑 - Antigravity Usage... (WSL: Ubuntu)", sessions);
        Assert(matched != null && matched.ConversationId == "id-1", "Window title prefix should match active session");
        Assert(AnchorFinder.ExtractModelName("Select model, current: Gemini 4 Neon High") == "Gemini 4 Neon High", "Should extract model name from UIA button label");
    }

    private static void TestUiaQuotaParser()
    {
        var now = new DateTime(2026, 11, 24, 3, 25, 0, DateTimeKind.Utc);
        // Exact real Antigravity 2.0 Chinese "模型额度" modal lines
        var lines = new[]
        {
            "模型额度",
            "启用 AI 额度超量使用",
            "编排模型",
            "Gemini 4 Neon Extra High",
            "Gemini 模型",
            "剩余每周限制",
            "6 天 16 小时后刷新",
            "70%",
            "剩余五小时限制",
            "2 小时 43 分钟后刷新",
            "5%",
            "Claude 和 GPT 模型",
            "剩余每周限制",
            "6 天 22 小时后刷新",
            "56%",
            "剩余五小时限制",
            "3 小时 25 分钟后刷新",
            "12%"
        };
        PoolQuotaState g, c;
        bool ok = UiaQuotaParser.TryParseFromLines(lines, now, out g, out c);
        Assert(ok && g != null && c != null, "UIA parser should extract both pools from real Chinese modal");
        Assert(g.FiveHour != null && Math.Abs(g.FiveHour.RemainingPct - 5.0) < 0.01 && g.FiveHour.Alert == QuotaAlertLevel.Warn5h, "Gemini 5h should be 5% warn");
        Assert(g.Weekly != null && Math.Abs(g.Weekly.RemainingPct - 70.0) < 0.01 && g.Weekly.WindowKind == "7d", "Gemini 7d should be 70%");
        Assert(c.FiveHour != null && Math.Abs(c.FiveHour.RemainingPct - 12.0) < 0.01 && c.FiveHour.WindowKind == "5h", "Claude 5h should be 12%");
        Assert(c.Weekly != null && Math.Abs(c.Weekly.RemainingPct - 56.0) < 0.01 && c.Weekly.WindowKind == "7d", "Claude 7d should be 56%");

        // Also verify real model-menu "使用量" popover (including 100% Claude pool without reset line)
        var popoverLines = new[]
        {
            "使用量",
            "Gemini 模型",
            "周限额",
            "99% 剩余",
            "6 天 16 小时 后重置",
            "5 小时限额",
            "99% 剩余",
            "2 小时 31 分钟 后重置",
            "Claude 和 GPT 模型",
            "周限额",
            "100% 剩余",
            "5 小时限额",
            "100% 剩余"
        };
        PoolQuotaState pg, pc;
        bool popOk = UiaQuotaParser.TryParseFromLines(popoverLines, now, out pg, out pc);
        Assert(popOk && pg != null && pc != null, "Model-menu 使用量 popover should extract both Gemini and 100% Claude pools");
        Assert(pg.FiveHour != null && Math.Abs(pg.FiveHour.RemainingPct - 99.0) < 0.01, "Popover Gemini 5h should be 99%");
        Assert(pc.FiveHour != null && Math.Abs(pc.FiveHour.RemainingPct - 100.0) < 0.01 && pc.FiveHour.CountdownText == "满额", "Popover Claude 5h 100% should show 满额");
        Assert(pc.Weekly != null && Math.Abs(pc.Weekly.RemainingPct - 100.0) < 0.01, "Popover Claude 7d should be 100%");

        // Verify modal where Claude pool omits reset-time lines (e.g. 48% / 0%)
        var omittedResetLines = new[]
        {
            "模型额度",
            "Gemini 模型",
            "剩余每周限制",
            "6 天 16 小时后刷新",
            "91%",
            "剩余五小时限制",
            "2 小时 18 分钟后刷新",
            "71%",
            "Claude 和 GPT 模型",
            "剩余每周限制",
            "48%",
            "剩余五小时限制",
            "0%"
        };
        PoolQuotaState og, oc;
        bool omOk = UiaQuotaParser.TryParseFromLines(omittedResetLines, now, out og, out oc);
        Assert(omOk && og != null && oc != null, "Modal with omitted reset lines on Claude pool must still parse both pools");
        Assert(oc.Weekly != null && Math.Abs(oc.Weekly.RemainingPct - 48.0) < 0.01, "Claude weekly should be 48%");
        Assert(oc.FiveHour != null && Math.Abs(oc.FiveHour.RemainingPct - 0.0) < 0.01, "Claude 5h should be 0%");

        // Verify React split-span nodes (["85", "%", "剩余"], ["6 天 16 小时", "后重置"], ["Claude", "和 GPT 模型"])
        var splitSpanLines = new[]
        {
            "使用量",
            "Gemini", "模型",
            "周限额",
            "85", "%", "剩余",
            "6 天 16 小时", "后重置",
            "5 小时限额",
            "42%", "剩余",
            "2 小时 2 分钟", "后重置",
            "Claude", "和 GPT 模型",
            "周限额",
            "48%", "剩余",
            "6 天 23 小时", "后重置",
            "5 小时限额",
            "0%", "剩余",
            "4 小时 32 分钟", "后重置"
        };
        PoolQuotaState sg, sc;
        bool splitOk = UiaQuotaParser.TryParseFromLines(splitSpanLines, now, out sg, out sc);
        Assert(splitOk && sg != null && sc != null, "Split-span Usage popover lines must merge and parse both pools");
        Assert(sg.FiveHour != null && Math.Abs(sg.FiveHour.RemainingPct - 42.0) < 0.01 && sg.FiveHour.ResetAtUtc.HasValue, "Split Gemini 5h should be 42% with reset");
        Assert(sc.Weekly != null && Math.Abs(sc.Weekly.RemainingPct - 48.0) < 0.01 && sc.Weekly.ResetAtUtc.HasValue, "Split Claude 7d should be 48% with reset");
        Assert(sc.FiveHour != null && Math.Abs(sc.FiveHour.RemainingPct - 0.0) < 0.01 && sc.FiveHour.ResetAtUtc.HasValue, "Split Claude 5h should be 0% with reset");

        // Verify exact FromPoint RawView capture from real Antigravity 2.0 "(Menu)[查看用量]"
        var exactCapturedLines = new[]
        {
            "查看用量",
            "使用量",
            "Gemini 模型",
            "Gemini 模型",
            "周限额",
            "94",
            "% 剩余",
            "6 天 15 小时 后重置",
            "5 小时限额",
            "77",
            "% 剩余",
            "1 小时 8 分钟 后重置",
            "Claude 和 GPT 模型",
            "Claude 和 GPT 模型",
            "周限额",
            "100",
            "% 剩余",
            "5 小时限额",
            "100",
            "% 剩余"
        };
        PoolQuotaState eg, ec;
        bool exactOk = UiaQuotaParser.TryParseFromLines(exactCapturedLines, now, out eg, out ec);
        Assert(exactOk && eg != null && ec != null, "Exact FromPoint captured submenu lines must parse both pools");
        Assert(eg.Weekly != null && Math.Abs(eg.Weekly.RemainingPct - 94.0) < 0.01, "Exact Gemini 7d should be 94%");
        Assert(eg.FiveHour != null && Math.Abs(eg.FiveHour.RemainingPct - 77.0) < 0.01, "Exact Gemini 5h should be 77%");
        Assert(ec.Weekly != null && Math.Abs(ec.Weekly.RemainingPct - 100.0) < 0.01 && ec.Weekly.CountdownText == "满额", "Exact Claude 7d should be 100%");
        Assert(ec.FiveHour != null && Math.Abs(ec.FiveHour.RemainingPct - 100.0) < 0.01 && ec.FiveHour.CountdownText == "满额", "Exact Claude 5h should be 100%");

        // Verify exact FromPoint RawView capture with "正在刷新..." and hour-only reset "1 小时 后重置"
        var refreshingLines = new[]
        {
            "查看用量", "使用量", "正在刷新...",
            "Gemini 模型", "周限额", "91", "% 剩余", "6 天 15 小时 后重置",
            "5 小时限额", "64", "% 剩余", "1 小时 后重置",
            "Claude 和 GPT 模型", "周限额", "100", "% 剩余", "5 小时限额", "100", "% 剩余"
        };
        PoolQuotaState rg, rc;
        bool rOk = UiaQuotaParser.TryParseFromLines(refreshingLines, now, out rg, out rc);
        Assert(rOk && rg != null && rc != null, "Refreshing submenu with hour-only reset must parse both pools");
        Assert(rg.FiveHour != null && Math.Abs(rg.FiveHour.RemainingPct - 64.0) < 0.01 && rg.FiveHour.ResetAtUtc.HasValue, "Hour-only reset '1 小时 后重置' must parse");

        // Guard: ordinary chat lines mentioning quota keywords and percentages must NOT be misread
        var chatLines = new[]
        {
            "识别 模型额度、Gemini 模型、Claude 和 GPT 模型、剩余每周限制、剩余五小时限制",
            "从你截图看当前 Gemini 5h 窗口已剩 5%，约 2h 43m 后刷新"
        };
        PoolQuotaState g2, c2;
        bool chatOk = UiaQuotaParser.TryParseFromLines(chatLines, now, out g2, out c2);
        Assert(!chatOk && g2 == null && c2 == null, "Chat prose discussing quota labels must be rejected");
    }

    private static void TestNarrowPriorityTrim()
    {
        var pal = ThemePalette.For(false);
        var items = new List<StripItem>
        {
            new StripItem { Key = "rate", Text = "48.2 tok/s", Ink = pal.InkPrimary },
            new StripItem { Key = "today", Text = "184.5万", Ink = pal.InkMuted },
            new StripItem { Key = "cache", Text = "84.6%", Ink = pal.InkMuted },
            new StripItem { Key = "quota", Text = "G 25% · C 12%", Ink = pal.InkPrimary },
            new StripItem { Key = "context", Text = "上下文 14%", Ink = pal.InkMuted }
        };
        var priority = new List<string> { "rate", "quota", "context", "today", "cache" };
        // Fake width: each item costs 80 dip
        var trimmed = StripBuilder.FitToWidth(items, priority, 250, list => list.Count * 80.0);
        Assert(trimmed.Count == 3, "Should trim down to 3 highest-priority items");
        Assert(trimmed[0].Key == "rate" && trimmed[1].Key == "quota" && trimmed[2].Key == "context", "Should drop cache & today while keeping visual order");
    }

    private static void TestDualSlotQuotaRoundTrip()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "agy-monitor-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var now = new DateTime(2026, 11, 24, 3, 0, 0, DateTimeKind.Utc);
            var g = QuotaEvaluator.Evaluate("gemini", 25.0, now.AddHours(3), now);
            var c = QuotaEvaluator.Evaluate("claude", 12.0, now.AddHours(3), now);
            DualSlotStore.WriteQuotaFromUia(tmp, g, c, now);
            var snap = DualSlotStore.LoadSnapshot(tmp, now);
            Assert(snap.Quota != null && snap.Quota.Gemini != null && snap.Quota.Claude != null, "Should reload dual-slot quota snapshot");
            Assert(MetricFormatter.FormatCompactQuota(snap.Quota, "gemini") == "G 25% · C 12%", "Gemini active should place G first");
            Assert(MetricFormatter.FormatCompactQuota(snap.Quota, "claude") == "C 12% · G 25%", "Claude active should place C first");
        }
        finally
        {
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        }
    }

    private static void TestBurnRateAndAccountSwitchBoundary()
    {
        var t0 = new DateTime(2026, 11, 24, 3, 0, 0, DateTimeKind.Utc);
        var resetA = t0.AddHours(3);
        var resetB = t0.AddHours(4);

        // Old account burned quickly from 50% -> 10% in 1h, then switched to Account B (90% -> 70% in 1h)
        var series = new List<QuotaHistorySample>
        {
            new QuotaHistorySample { AtUtc = t0, RemainingPct = 50.0, ResetAtUtc = resetA, Boundary = true },
            new QuotaHistorySample { AtUtc = t0.AddHours(1), RemainingPct = 10.0, ResetAtUtc = resetA, Boundary = false },
            // Account switch boundary: quota jumped back up + reset time shifted
            new QuotaHistorySample { AtUtc = t0.AddHours(1).AddMinutes(5), RemainingPct = 90.0, ResetAtUtc = resetB, Boundary = true },
            new QuotaHistorySample { AtUtc = t0.AddHours(2).AddMinutes(5), RemainingPct = 70.0, ResetAtUtc = resetB, Boundary = false }
        };

        Assert(QuotaHistoryStore.IsBoundaryTransition(series[1], 90.0, resetB), "Upward jump / shifted reset must detect boundary");
        Assert(!QuotaHistoryStore.IsBoundaryTransition(series[2], 70.0, resetB.AddMinutes(1)), "Normal burn with 1m jitter must not trigger boundary");

        var curB = QuotaEvaluator.Evaluate("gemini", 70.0, resetB, t0.AddHours(2).AddMinutes(5));
        var burn = QuotaHistoryStore.ComputeBurnRate(series, curB, t0.AddHours(2).AddMinutes(5));
        Assert(burn != null && Math.Abs(burn.PctPerHour - 20.0) < 0.2, "Burn rate must isolate post-boundary Account B (~20%/h)");
        Assert(!burn.WillExhaustBeforeReset, "70% at 20%/h (3.5h runway) must safely survive remaining ~1.9h until reset");

        // Fast burn scenario: 20% left at 20%/h = 1h runway, but 2.5h until reset -> warns early exhaustion
        var curFast = QuotaEvaluator.Evaluate("claude", 20.0, t0.AddHours(4).AddMinutes(35), t0.AddHours(2).AddMinutes(5));
        var burnFast = QuotaHistoryStore.ComputeBurnRate(series, curFast, t0.AddHours(2).AddMinutes(5));
        Assert(burnFast != null && burnFast.WillExhaustBeforeReset, "1h runway with 2.5h left must flag exhaustion before reset");
    }

    private static void TestMilestoneDeduplication()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "agy-milestone-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var now = new DateTime(2026, 11, 24, 3, 0, 0, DateTimeKind.Utc);
            var tracker = new MilestoneTracker(tmp);
            var q1 = new QuotaSnapshot { Gemini = QuotaEvaluator.Evaluate("gemini", 18.0, now.AddHours(2), now) };
            var ev1 = tracker.Evaluate(q1);
            Assert(ev1.Count == 1 && ev1[0].ThresholdPct == 20, "Crossing <=20% in 5h must fire one 20% alert");

            // Same cycle, still 16% -> must NOT repeat
            var q2 = new QuotaSnapshot { Gemini = QuotaEvaluator.Evaluate("gemini", 16.0, now.AddHours(2).AddMinutes(1), now) };
            Assert(tracker.Evaluate(q2).Count == 0, "Same cycle above 10% must not re-fire 20% alert");

            // Drops to 8% -> fires 10% alert once
            var q3 = new QuotaSnapshot { Gemini = QuotaEvaluator.Evaluate("gemini", 8.0, now.AddHours(2), now) };
            var ev3 = tracker.Evaluate(q3);
            Assert(ev3.Count == 1 && ev3[0].ThresholdPct == 10 && ev3[0].Critical, "Crossing <=10% in 5h must fire critical 10% alert");

            // Next 5h cycle (reset time shifted by 2h, still <=6h so 5h window) -> allowed to alert again
            var qNext = new QuotaSnapshot { Gemini = QuotaEvaluator.Evaluate("gemini", 15.0, now.AddHours(4), now) };
            Assert(tracker.Evaluate(qNext).Count == 1, "New reset cycle must allow milestone alert again");
        }
        finally
        {
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        }
    }

    private static void TestAutoRefreshGuard()
    {
        // Background window must NEVER trigger even when idle >= 45s and interval elapsed
        Assert(!AutoRefreshGuard.ShouldTrigger(true, false, 60.0, true, false, false, false, false, 120.0, 300.0, true, 30.0, 10, 5000000L),
            "Background Antigravity window must never trigger auto quota refresh");
        // Newly focused foreground window (< 15s) must wait
        Assert(!AutoRefreshGuard.ShouldTrigger(true, true, 5.0, true, false, false, false, false, 60.0, 300.0, true, 30.0, 10, 0L),
            "Freshly focused window (< 15s) must not trigger auto quota refresh");
        // Active user (idle < 45s) or mouse button held must not trigger
        Assert(!AutoRefreshGuard.ShouldTrigger(true, true, 60.0, true, false, false, false, false, 20.0, 300.0, true, 30.0, 10, 0L),
            "User idle < 45s must not trigger auto quota refresh");
        Assert(!AutoRefreshGuard.ShouldTrigger(true, true, 60.0, true, false, false, false, true, 60.0, 300.0, true, 30.0, 10, 0L),
            "Held mouse button must not trigger auto quota refresh");
        // Foreground >= 15s, idle >= 45s, interval elapsed -> allowed
        Assert(AutoRefreshGuard.ShouldTrigger(true, true, 25.0, true, false, false, false, false, 50.0, 120.0, true, 12.0, 10, 0L),
            "Foreground >= 15s + idle >= 45s + interval elapsed must allow auto quota refresh");
        // Foreground >= 15s, idle >= 45s, burn >= 3M tokens and age >= 2m -> allowed
        Assert(AutoRefreshGuard.ShouldTrigger(true, true, 25.0, true, false, false, false, false, 50.0, 120.0, true, 3.0, 10, 3500000L),
            "Foreground >= 15s + idle >= 45s + >=3M token burn must allow auto quota refresh");
    }

    // Antigravity prints countdowns in their two largest units ("6 天 16 小时后刷新", "2 小时 43 分钟后刷新").
    private static string CnCountdown(TimeSpan left)
    {
        if (left.Days > 0) return left.Days + " 天 " + left.Hours + " 小时后刷新";
        if (left.Hours > 0) return left.Hours + " 小时 " + left.Minutes + " 分钟后刷新";
        return Math.Max(1, left.Minutes) + " 分钟后刷新";
    }

    private static PoolQuotaState ReadGeminiModal(DateTime now, TimeSpan weeklyLeft, int weeklyPct, TimeSpan fiveHourLeft, int fiveHourPct)
    {
        var lines = new[]
        {
            "模型额度", "Gemini 模型",
            "剩余每周限制", CnCountdown(weeklyLeft), weeklyPct + "%",
            "剩余五小时限制", CnCountdown(fiveHourLeft), fiveHourPct + "%"
        };
        PoolQuotaState g, c;
        Assert(UiaQuotaParser.TryParseFromLines(lines, now, out g, out c) && g != null, "Gemini quota modal must parse");
        return g;
    }

    private static void TestMultiUnitResetCountdown()
    {
        var now = new DateTime(2026, 11, 24, 3, 0, 0, DateTimeKind.Utc);
        Assert(UiaQuotaParser.TryParseResetTime("Resets in 2 hours 43 minutes", now) == now.AddHours(2).AddMinutes(43), "English hours + minutes countdown must keep the minutes");
        Assert(UiaQuotaParser.TryParseResetTime("Refreshes in 6 days 16 hours", now) == now.AddDays(6).AddHours(16), "English days + hours countdown must keep the hours");
        Assert(UiaQuotaParser.TryParseResetTime("Resets in 4 hrs 32 mins", now) == now.AddHours(4).AddMinutes(32), "Abbreviated hrs + mins countdown must keep both units");
        Assert(UiaQuotaParser.TryParseResetTime("Resets in 5h 20m", now) == now.AddHours(5).AddMinutes(20), "Compact 5h 20m countdown must still parse");
        Assert(UiaQuotaParser.TryParseResetTime("6 天 16 小时后刷新", now) == now.AddDays(6).AddHours(16), "Chinese days + hours countdown must still parse");
    }

    private static void TestHourPrecisionWeeklyCountdown()
    {
        // The weekly countdown is shown to the hour, so reads of the same reset drift by up to an hour.
        // Reading it every 10 minutes must neither look like account switches nor repeat a milestone alert.
        string tmp = Path.Combine(Path.GetTempPath(), "agy-precision-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var t0 = new DateTime(2026, 11, 24, 3, 0, 0, DateTimeKind.Utc);
            DateTime weeklyReset = t0.AddDays(6).AddHours(16).AddMinutes(50);
            DateTime fiveHourReset = t0.AddHours(4).AddMinutes(55);
            QuotaSnapshot last = null;
            for (int k = 0; k <= 24; k++)
            {
                DateTime t = t0.AddMinutes(10 * k);
                last = new QuotaSnapshot { Source = "uia", UpdatedAtUtc = t, Gemini = ReadGeminiModal(t, weeklyReset - t, 80 - k / 3, fiveHourReset - t, 90 - k) };
                QuotaHistoryStore.RecordSnapshot(tmp, last, t);
            }
            QuotaHistoryStore.EnrichBurnRates(tmp, last, t0.AddMinutes(240));
            BurnRateEstimate weeklyBurn = last.Gemini.Weekly.BurnRate;
            Assert(weeklyBurn != null && Math.Abs(weeklyBurn.PctPerHour - 2.0) < 0.2, "Hour-precision weekly countdown must keep one 7d burn segment (~2%/h)");

            var tracker = new MilestoneTracker(tmp);
            int alerts = 0;
            foreach (int minutes in new[] { 0, 35, 70 })
            {
                DateTime t = t0.AddMinutes(minutes);
                alerts += tracker.Evaluate(new QuotaSnapshot { UpdatedAtUtc = t, Gemini = ReadGeminiModal(t, weeklyReset - t, 9, fiveHourReset - t, 60) }).Count;
            }
            Assert(alerts == 1, "7d milestone alert must fire once per cycle despite the hour-precision countdown");

            // A reset that moved further than the display precision allows is still a new cycle or another account.
            var prev = new QuotaHistorySample { AtUtc = t0, RemainingPct = 60.0, ResetAtUtc = t0.AddDays(6).AddHours(16) };
            Assert(QuotaHistoryStore.IsBoundaryTransition(prev, 55.0, t0.AddDays(6).AddHours(18)), "Weekly reset moved by 2h must still mark a boundary");
        }
        finally
        {
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        }
    }

    private static void TestWeeklyWindowNearReset()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "agy-weekly-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var now = new DateTime(2026, 11, 24, 3, 0, 0, DateTimeKind.Utc);
            // Last hours of the weekly cycle: the weekly reset is less than 6h away, yet it is still the weekly window.
            PoolQuotaState g = ReadGeminiModal(now, new TimeSpan(5, 20, 0), 4, new TimeSpan(2, 10, 0), 50);
            Assert(g.Weekly.WindowKind == "7d" && g.Weekly.Alert == QuotaAlertLevel.Critical7d, "Weekly window under 6h before reset must keep 7d alert rules");
            Assert(g.Alert == QuotaAlertLevel.Critical7d, "Pool headline must surface the critical weekly window");

            var fullPopover = new[] { "使用量", "Claude 和 GPT 模型", "周限额", "100% 剩余", "5 小时限额", "100% 剩余" };
            PoolQuotaState fg, fc;
            Assert(UiaQuotaParser.TryParseFromLines(fullPopover, now, out fg, out fc) && fc != null, "Full Claude pool must parse");

            DualSlotStore.WriteQuotaFromUia(tmp, g, fc, now);
            var snap = DualSlotStore.LoadSnapshot(tmp, now);
            Assert(snap.Quota.Gemini.Weekly.WindowKind == "7d" && snap.Quota.Gemini.Weekly.Alert == QuotaAlertLevel.Critical7d, "Reloaded weekly window under 6h before reset must stay 7d");
            Assert(snap.Quota.Claude.FiveHour.WindowKind == "5h" && snap.Quota.Claude.Weekly.WindowKind == "7d", "Reloaded pools without reset lines must keep their window kinds");
        }
        finally
        {
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        }
    }
}
