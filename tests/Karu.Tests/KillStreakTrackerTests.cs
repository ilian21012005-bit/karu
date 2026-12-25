namespace Karu.Tests;

public class KillStreakTrackerTests
{
    [Theory]
    [InlineData("ilian  Vandal  enemy1", "ilian", KillfeedEventKind.LocalKill)]
    [InlineData("enemy1  Phantom  ilian", "ilian", KillfeedEventKind.LocalDeath)]
    [InlineData("teammate  Operator  foe", "ilian", KillfeedEventKind.None)]
    [InlineData("pastelghost Noot Noot Rick Grimes Noot Noot im owned Clove", "Rick Grimes", KillfeedEventKind.None)]
    public void Parser_classifies_killer_and_victim(string line, string player, KillfeedEventKind expected)
    {
        Assert.Equal(expected, KillfeedLineParser.Parse(line, player).Kind);
    }

    [Fact]
    public void ExtractEvents_splits_glued_ocr_into_distinct_kills()
    {
        var events = KillfeedLineParser.ExtractEvents(
            "Rick Grimes Clove Rick Grimes SekiR0",
            "Rick Grimes");

        Assert.Equal(2, events.Count(e => e.Kind == KillfeedEventKind.LocalKill));
        Assert.Contains(events, e => e.StableKey == "k:clove");
        Assert.Contains(events, e => e.StableKey == "k:sekiro" || e.StableKey == "k:sekir0");
    }

    [Fact]
    public void ExtractEvents_ignores_name_stuck_in_middle_of_blob()
    {
        var events = KillfeedLineParser.ExtractEvents(
            "pastelghost Noot Noot im owned Clove and more junk Rick Grimes Noot Noot im owned Clove extra",
            "Rick Grimes");

        // Long préfixe (>3 tokens utiles) → pas un glue killfeed court
        Assert.Empty(events.Where(e => e.Kind == KillfeedEventKind.LocalKill && e.StableKey == "k:clove"));
    }

    [Fact]
    public void ExtractEvents_accepts_short_glued_prefix_before_player_kill()
    {
        var events = KillfeedLineParser.ExtractEvents(
            "Clove Rick Grimes Reyna",
            "Rick Grimes");

        Assert.Contains(events, e => e.Kind == KillfeedEventKind.LocalKill && e.StableKey == "k:reyna");
    }

    [Fact]
    public void ExtractEvents_keeps_victim_after_spectators_ocr_noise()
    {
        var events = KillfeedLineParser.ExtractEvents(
            "Rick Grimes CTATORS Noot Noot Clove",
            "Rick Grimes");

        Assert.Contains(events, e => e.Kind == KillfeedEventKind.LocalKill && e.StableKey == "k:noot");
    }

    [Fact]
    public void ExtractEvents_ignores_combat_report_death_screen()
    {
        var events = KillfeedLineParser.ExtractEvents(
            "Rick Grimes KILLED BY REYNA Reyna OUTGOING COMBAT REPORT 230 Unstoppable INCOMING",
            "Rick Grimes");

        Assert.Empty(events);
    }

    [Fact]
    public void ExtractEvents_quad_clip_ocr_reaches_four_kills()
    {
        var frames = new[]
        {
            "Rick Grimes sub catboy",
            "Clove Rick Grimes pastelghost Reyna",
            "Rick Grimes Noot Noot",
            "rimes Rick Grimes CTATORS Noot Noot Clove",
        };

        var tracker = new KillStreakTracker();
        var hits = new List<int>();
        tracker.ThresholdReached += hits.Add;
        var now = DateTime.UtcNow;
        for (var i = 0; i < frames.Length; i++)
        {
            tracker.ObserveOcrText(frames[i], "Rick Grimes", now.AddSeconds(i * 3));
        }

        Assert.Equal(4, tracker.Streak);
        Assert.Equal(new[] { 3, 4 }, hits);
    }

    [Fact]
    public void ExtractEvents_skips_enemy_reyna_glued_in_double_rick_blob()
    {
        var events = KillfeedLineParser.ExtractEvents(
            "Rick Grimes Rick Grimes Reyna natsuki Tejo",
            "Rick Grimes");

        Assert.Contains(events, e => e.StableKey == "k:natsuki");
        Assert.Contains(events, e => e.StableKey == "k:tejo");
        Assert.DoesNotContain(events, e => e.StableKey == "k:reyna");
    }

    [Fact]
    public void ExtractEvents_reads_jiao_after_spectators_noise()
    {
        var events = KillfeedLineParser.ExtractEvents(
            "Rick Grimes SPECTATORS 1 Jiao",
            "Rick Grimes");

        Assert.Contains(events, e => e.Kind == KillfeedEventKind.LocalKill && e.StableKey == "k:jiao");
    }

    [Fact]
    public void ExtractEvents_matches_truncated_long_player_name()
    {
        var events = KillfeedLineParser.ExtractEvents(
            "iblamehyperga SPECTATORS 2 Omen",
            "iblamehypergamy");

        Assert.Contains(events, e => e.Kind == KillfeedEventKind.LocalKill && e.StableKey == "k:omen");
    }

    [Fact]
    public void ExtractEvents_ignores_spectators_prefix_as_death()
    {
        var events = KillfeedLineParser.ExtractEvents(
            "SPECTATORS 2 iblamehypergamy",
            "iblamehypergamy");

        Assert.DoesNotContain(events, e => e.Kind == KillfeedEventKind.LocalDeath);
    }

    [Fact]
    public void Ground_truth_24411_quad_natsuki_tejo_clove_jiao()
    {
        var frames = new[]
        {
            "Rick Grimes Rick Grimes natsuki Tejo",
            "Rick Grimes natsuki Rick Grimes Tejo",
            "Rick Grimes Rick Grimes Reyna natsuki Tejo astelghost",
            "Rick Grimes Clove",
            "Rick Grimes SPECTATORS 1 Clove",
            "Rick Grimes SPECTATORS 1 Jiao",
        };

        var tracker = new KillStreakTracker();
        var hits = new List<int>();
        tracker.ThresholdReached += hits.Add;
        var t0 = DateTime.UtcNow;
        for (var i = 0; i < frames.Length; i++)
        {
            tracker.ObserveOcrText(frames[i], "Rick Grimes", t0.AddSeconds(i));
        }

        Assert.Equal(4, tracker.Streak);
        Assert.Equal(new[] { 3, 4 }, hits);
    }

    [Fact]
    public void ExtractEvents_victim_is_first_token_not_next_killfeed_line()
    {
        var events = KillfeedLineParser.ExtractEvents(
            "Rick Grimes sub catboy Reyna PawsocksEgirluwu",
            "Rick Grimes");

        Assert.Contains(events, e => e.StableKey == "k:sub");
        Assert.DoesNotContain(events, e => e.StableKey == "k:pawsocksegirluwu");
    }

    [Fact]
    public void Medal_ocr_dump_does_not_overcount_to_triple()
    {
        var frames = new[]
        {
            "pastelghost Reyna",
            "pastelghost Noot Noot Rick Grimes Noot Noot im owned Clove",
            "Rick Grimes Clove",
            "Rick Grimes Rick Grimes Clove SekiR0",
            "Rick Grimes Rick Grimes Clove A. SekiR0",
            "Rick Grimes Rick Grimes Clove",
            "Rick Grimes sub catboy pastelghost",
        };

        var tracker = new KillStreakTracker();
        var hits = new List<int>();
        tracker.ThresholdReached += hits.Add;
        var now = DateTime.UtcNow;

        for (var i = 0; i < frames.Length; i++)
        {
            tracker.ObserveOcrText(frames[i], "Rick Grimes", now.AddSeconds(i));
        }

        // Avant : Triple/Quad/Ace fantômes sur les mêmes 2 victimes OCR collées.
        Assert.InRange(tracker.Streak, 2, 3);
        Assert.DoesNotContain(4, hits);
        Assert.DoesNotContain(5, hits);
    }

    [Fact]
    public void Tracker_fires_on_triple_quad_and_ace()
    {
        var tracker = new KillStreakTracker();
        var hits = new List<int>();
        tracker.ThresholdReached += hits.Add;
        var now = DateTime.UtcNow;

        for (var i = 1; i <= 5; i++)
        {
            tracker.ObserveLine($"me  Vandal  foe{i}", "me", now.AddSeconds(i));
        }

        Assert.Equal(new[] { 3, 4, 5 }, hits);
        Assert.Equal(5, tracker.Streak);
    }

    [Fact]
    public void Death_resets_streak()
    {
        var tracker = new KillStreakTracker();
        var now = DateTime.UtcNow;
        tracker.ObserveLine("me  Vandal  alpha", "me", now);
        tracker.ObserveLine("me  Vandal  bravo", "me", now.AddSeconds(1));
        tracker.ObserveLine("enemy  Spectre  me", "me", now.AddSeconds(2));
        Assert.Equal(0, tracker.Streak);
    }

    [Fact]
    public void Duplicate_line_is_ignored()
    {
        var tracker = new KillStreakTracker();
        var hits = new List<int>();
        tracker.ThresholdReached += hits.Add;
        var now = DateTime.UtcNow;
        tracker.ObserveLine("me  Vandal  alpha", "me", now);
        tracker.ObserveLine("me  Vandal  alpha", "me", now.AddSeconds(1));
        tracker.ObserveLine("me  Vandal  bravo", "me", now.AddSeconds(2));
        Assert.Equal(2, tracker.Streak);
        Assert.Empty(hits);
    }

    [Fact]
    public void Duplicate_victim_across_ocr_frames_is_ignored()
    {
        var tracker = new KillStreakTracker();
        var hits = new List<int>();
        tracker.ThresholdReached += hits.Add;
        var now = DateTime.UtcNow;

        tracker.ObserveOcrText("Rick Grimes Clove", "Rick Grimes", now);
        tracker.ObserveOcrText("Rick Grimes Clove Rick Grimes SekiR0", "Rick Grimes", now.AddSeconds(1));
        tracker.ObserveOcrText("Rick Grimes Clove", "Rick Grimes", now.AddSeconds(2));

        // clove une fois + sekiro une fois
        Assert.Equal(2, tracker.Streak);
        Assert.Empty(hits);
    }

    [Fact]
    public void Ocr_blob_can_reach_triple_with_three_victims()
    {
        var tracker = new KillStreakTracker();
        var hits = new List<int>();
        tracker.ThresholdReached += hits.Add;
        var now = DateTime.UtcNow;

        tracker.ObserveOcrText(
            "Rick Grimes Alpha Rick Grimes Bravo Rick Grimes Charlie",
            "Rick Grimes",
            now);

        Assert.Equal(3, tracker.Streak);
        Assert.Equal(new[] { 3 }, hits);
    }

    [Fact]
    public void Idle_timeout_resets_streak()
    {
        var tracker = new KillStreakTracker { IdleReset = TimeSpan.FromSeconds(10) };
        var t0 = DateTime.UtcNow;
        tracker.ObserveLine("me  Vandal  alpha", "me", t0);
        tracker.ObserveLine("me  Vandal  bravo", "me", t0.AddSeconds(1));
        tracker.ObserveLine("me  Vandal  charlie", "me", t0.AddSeconds(20));
        Assert.Equal(1, tracker.Streak);
    }

    [Fact]
    public void Ground_truth_07031_ace_iblamehypergamy()
    {
        // MedalTVValorant20260826223007031 — Ace réel :
        // Yuriox (~11s), Omen (~35s), Mrsweaty (~62s), Iso + Reyna (~69s)
        var frames = new (string Text, double Sec)[]
        {
            ("iblamehypergamy Yuriox", 11),
            ("iblamehyperga SPECTATORS 2 Omen", 35),
            ("ibtamehyperga SPECTATORS Mrsweaty", 61),
            ("iblamehyperga SPECTATORS Mr sweaty", 62),
            ("iblamehypergamy Dead Yet JLT READY", 66),
            ("VE THE SPIKE iblamehypergamy iblamehypergamy SPECTATORS Iso Reyna", 69),
            ("iblamehypergamy INITIATIN SPECTATORS Reyna", 72),
        };

        var tracker = new KillStreakTracker();
        var hits = new List<int>();
        tracker.ThresholdReached += hits.Add;
        var t0 = DateTime.UtcNow;
        foreach (var (text, sec) in frames)
        {
            tracker.ObserveOcrText(text, "iblamehypergamy", t0.AddSeconds(sec));
        }

        Assert.Equal(5, tracker.Streak);
        Assert.Contains(5, hits);
    }

    [Fact]
    public void ExtractEvents_reads_kill_despite_spike_hud_prefix()
    {
        var events = KillfeedLineParser.ExtractEvents(
            "VE THE SPIKE iblamehypergamy SPECTATORS Reyna",
            "iblamehypergamy");

        Assert.Contains(events, e => e.Kind == KillfeedEventKind.LocalKill && e.StableKey == "k:reyna");
    }

    [Fact]
    public void ExtractEvents_joins_mr_sweaty_ocr_split()
    {
        var events = KillfeedLineParser.ExtractEvents(
            "iblamehyperga SPECTATORS Mr sweaty",
            "iblamehypergamy");

        Assert.Contains(events, e => e.Kind == KillfeedEventKind.LocalKill && e.StableKey == "k:mrsweaty");
    }

    [Fact]
    public void ExtractEvents_matches_ocr_typo_long_player_name()
    {
        var events = KillfeedLineParser.ExtractEvents(
            "ibtamehyperga SPECTATORS Mrsweaty",
            "iblamehypergamy");

        Assert.Contains(events, e => e.Kind == KillfeedEventKind.LocalKill && e.StableKey == "k:mrsweaty");
    }

    [Fact]
    public void ExtractEvents_ignores_party_ready_ui_as_kill()
    {
        var events = KillfeedLineParser.ExtractEvents(
            "iblamehypergamy Dead Yet JLT READY",
            "iblamehypergamy");

        Assert.DoesNotContain(events, e => e.Kind == KillfeedEventKind.LocalKill);
    }

    [Fact]
    public void ExtractEvents_ignores_garbled_spectators_as_victim()
    {
        var events = KillfeedLineParser.ExtractEvents(
            "iblamehypergamy SPECTATO Mr sweaty",
            "iblamehypergamy");

        Assert.Contains(events, e => e.StableKey == "k:mrsweaty");
        Assert.DoesNotContain(events, e => e.StableKey.Contains("spect", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ExtractEvents_ignores_initiating_hud_as_death()
    {
        var events = KillfeedLineParser.ExtractEvents(
            "SPECTATORS Iso E INITIATINC iblamehypergamy",
            "iblamehypergamy");

        Assert.DoesNotContain(events, e => e.Kind == KillfeedEventKind.LocalDeath);
    }

    [Fact]
    public void Double_kill_does_not_trigger_threshold_event()
    {
        var tracker = new KillStreakTracker();
        var hits = new List<int>();
        tracker.ThresholdReached += hits.Add;
        var t0 = new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);

        tracker.ObserveLine("me Vandal alpha", "me", t0);
        tracker.ObserveLine("me Phantom bravo", "me", t0.AddSeconds(4));

        Assert.Equal(2, tracker.Streak);
        Assert.Equal(t0, tracker.FirstKillUtc);
        Assert.Equal(t0.AddSeconds(4), tracker.LastKillUtc);
        Assert.Empty(hits);
    }

    [Fact]
    public void Sixth_kill_does_not_emit_extra_threshold_event()
    {
        var tracker = new KillStreakTracker();
        var hits = new List<int>();
        tracker.ThresholdReached += hits.Add;
        var t0 = new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);

        for (var i = 1; i <= 6; i++)
        {
            tracker.ObserveLine($"me Vandal foe{i}", "me", t0.AddSeconds(i * 2));
        }

        Assert.Equal(6, tracker.Streak);
        Assert.Equal(new[] { 3, 4, 5 }, hits);
    }

    [Fact]
    public void Idle_reset_boundary_keeps_streak_at_exact_limit_and_resets_after()
    {
        var tracker = new KillStreakTracker { IdleReset = TimeSpan.FromSeconds(10) };
        var t0 = new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);

        tracker.ObserveLine("me Vandal alpha", "me", t0);
        tracker.ObserveLine("me Vandal bravo", "me", t0.AddSeconds(10));
        Assert.Equal(2, tracker.Streak);
        Assert.Equal(t0, tracker.FirstKillUtc);

        var tReset = t0.AddSeconds(20).AddMilliseconds(1);
        tracker.ObserveLine("me Vandal charlie", "me", tReset);
        Assert.Equal(1, tracker.Streak);
        Assert.Equal(tReset, tracker.FirstKillUtc);
        Assert.Equal(tReset, tracker.LastKillUtc);
    }

    [Fact]
    public void Reset_clears_streak_timestamps_and_seen_victims()
    {
        var tracker = new KillStreakTracker();
        var t0 = new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);

        tracker.ObserveLine("me Vandal alpha", "me", t0);
        tracker.ObserveLine("me Vandal bravo", "me", t0.AddSeconds(2));
        tracker.Reset();

        Assert.Equal(0, tracker.Streak);
        Assert.Equal(DateTime.MinValue, tracker.FirstKillUtc);
        Assert.Equal(DateTime.MinValue, tracker.LastKillUtc);

        tracker.ObserveLine("me Vandal alpha", "me", t0.AddSeconds(5));
        Assert.Equal(1, tracker.Streak);
    }

    [Fact]
    public void Death_clears_seen_victims_so_next_round_same_enemy_counts()
    {
        var tracker = new KillStreakTracker();
        var t0 = new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);

        tracker.ObserveLine("me Vandal alpha", "me", t0);
        tracker.ObserveLine("enemy1 Phantom me", "me", t0.AddSeconds(3));
        Assert.Equal(0, tracker.Streak);
        Assert.Equal(DateTime.MinValue, tracker.FirstKillUtc);

        tracker.ObserveLine("me Vandal alpha", "me", t0.AddSeconds(10));
        Assert.Equal(1, tracker.Streak);
    }

    [Fact]
    public void Duplicate_victim_with_minor_ocr_typo_is_deduplicated()
    {
        var tracker = new KillStreakTracker();
        var t0 = new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);

        tracker.ObserveLine("me Vandal mrsweaty", "me", t0);
        tracker.ObserveLine("me Vandal mrweaty", "me", t0.AddSeconds(1));
        Assert.Equal(1, tracker.Streak);
    }

    [Fact]
    public void Seen_keys_rollover_after_forty_distinct_kills_keeps_counting()
    {
        var tracker = new KillStreakTracker();
        var t0 = new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);

        for (var i = 1; i <= 45; i++)
        {
            tracker.ObserveLine($"me Vandal fo{i:00}", "me", t0.AddSeconds(i));
        }

        Assert.Equal(45, tracker.Streak);
    }

    [Theory]
    [InlineData("", "me")]
    [InlineData("   ", "me")]
    [InlineData("me Vandal foe", "")]
    [InlineData("me Vandal foe", "   ")]
    public void Parser_and_tracker_ignore_blank_inputs(string text, string player)
    {
        Assert.Equal(KillfeedEventKind.None, KillfeedLineParser.Parse(text, player).Kind);
        Assert.Empty(KillfeedLineParser.ExtractEvents(text, player));

        var tracker = new KillStreakTracker();
        tracker.ObserveOcrText(text, player, DateTime.UtcNow);
        Assert.Equal(0, tracker.Streak);
    }

    [Theory]
    [InlineData("ibtamehyperga SPECTATORS Alpha", "iblamehypergamy", "k:alpha")]
    [InlineData("iblamehyperga SPECTATORS Bravo", "iblamehypergamy", "k:bravo")]
    public void ExtractEvents_handles_long_player_name_ocr_typos_and_truncation(string ocrText, string player, string expectedKey)
    {
        var events = KillfeedLineParser.ExtractEvents(ocrText, player);
        Assert.Contains(events, e => e.Kind == KillfeedEventKind.LocalKill && e.StableKey == expectedKey);
    }

    [Fact]
    public void ExtractEvents_rejects_unrelated_player_name_outside_typo_threshold()
    {
        var events = KillfeedLineParser.ExtractEvents("completelydiff SPECTATORS Alpha", "iblamehypergamy");
        Assert.Empty(events);
    }
}
