using System;
using System.Linq;
using MADTOM.Plugins.NoxAI.ViewModels;
using Xunit;

namespace MADTOM.Tests.Plugins.NoxAI;

public class SearchLabTabTests
{
    [Fact]
    public void ParseScorerInfo_parses_scorer_flags_and_limits()
    {
        const string json = """
        {
          "ok": true,
          "scorer": {
            "kind": "linear",
            "version": 7,
            "model_path": "/srv/nox/data/models/info_scorer.npz",
            "model_file_exists": true
          },
          "flags": {
            "info_score_enabled": true,
            "semantic_enabled": true,
            "semantic_serve": false,
            "group_to_dm_enabled": false
          },
          "limits": {
            "lab_max_messages": 2000,
            "lab_max_text_chars": 8000
          }
        }
        """;

        var res = SearchLabTabViewModel.ParseScorerInfo(json);
        Assert.True(res.Ok);
        Assert.NotNull(res.Data);
        Assert.Equal("linear", res.Data!.Scorer.Kind);
        Assert.Equal(7, res.Data.Scorer.Version);
        Assert.Equal("linear v7", res.Data.Scorer.Summary);
        Assert.True(res.Data.Scorer.ModelFileExists);
        Assert.Equal("/srv/nox/data/models/info_scorer.npz", res.Data.Scorer.ModelPath);

        Assert.Equal(4, res.Data.Flags.Count);
        Assert.Equal(new[] { "info_score_enabled", "semantic_enabled", "semantic_serve", "group_to_dm_enabled" },
            res.Data.Flags.Select(f => f.Name).ToArray());
        Assert.Equal(new[] { true, true, false, false },
            res.Data.Flags.Select(f => f.Enabled).ToArray());
        Assert.Equal(2000, res.Data.LabMaxMessages);
        Assert.Equal(8000, res.Data.LabMaxTextChars);
    }

    [Fact]
    public void ParseScoreText_parses_score_flags_rule_features_and_placeholder_null()
    {
        const string factJson = """
        {
          "ok": true,
          "scorer": {"kind": "heuristic", "version": 0, "model_path": "/data/models/info_scorer.npz", "model_file_exists": false},
          "result": {
            "score": 0.784,
            "flags": 9,
            "flag_names": ["NUMBER", "PHONE_EMAIL"],
            "version": 0,
            "kind": "heuristic",
            "normalized": "my new phone number is 09121234567",
            "top_features": [
              {"feature": "flag_phone_email", "weight": 2.0},
              {"feature": "is_bot", "weight": -0.35}
            ],
            "rule": "fact_floor"
          },
          "elapsed_ms": 1.42
        }
        """;

        var res = SearchLabTabViewModel.ParseScoreText(factJson);
        Assert.True(res.Ok);
        var d = res.Data!;
        Assert.Equal(0.784, d.Score!.Value, 3);
        Assert.Equal("0.78", d.ScoreText);
        Assert.Equal(LabScoreTier.High, d.Tier);
        Assert.True(d.IsScoreHigh);
        Assert.Equal(new[] { "NUMBER", "PHONE_EMAIL" }, d.FlagNames);
        Assert.Equal("fact_floor", d.Rule);
        Assert.Equal(2, d.TopFeatures.Count);
        Assert.Equal("+2.000", d.TopFeatures[0].WeightText);
        Assert.True(d.TopFeatures[0].IsPositive);
        Assert.Equal("-0.350", d.TopFeatures[1].WeightText);
        Assert.True(d.TopFeatures[1].IsNegative);
        Assert.Equal("1.42 ms", d.ElapsedText);

        const string placeholderJson = """
        {
          "ok": true,
          "result": {
            "score": null,
            "flags": 512,
            "flag_names": ["PLACEHOLDER"],
            "top_features": [],
            "rule": "placeholder"
          },
          "elapsed_ms": 0.15
        }
        """;

        var ph = SearchLabTabViewModel.ParseScoreText(placeholderJson);
        Assert.True(ph.Ok);
        Assert.Null(ph.Data!.Score);
        Assert.Equal("—", ph.Data.ScoreText);
        Assert.Equal(0.0, ph.Data.BarValue);
        Assert.Equal(LabScoreTier.Unscored, ph.Data.Tier);
        Assert.Equal("placeholder", ph.Data.Rule);
    }

    [Fact]
    public void Score_tier_thresholds_match_spec()
    {
        Assert.Equal(LabScoreTier.Unscored, SearchLabTabViewModel.GetScoreTier(null));
        Assert.Equal(LabScoreTier.Low, SearchLabTabViewModel.GetScoreTier(0.0));
        Assert.Equal(LabScoreTier.Low, SearchLabTabViewModel.GetScoreTier(0.199));
        Assert.Equal(LabScoreTier.Medium, SearchLabTabViewModel.GetScoreTier(0.2));
        Assert.Equal(LabScoreTier.Medium, SearchLabTabViewModel.GetScoreTier(0.449));
        Assert.Equal(LabScoreTier.High, SearchLabTabViewModel.GetScoreTier(0.45));
        Assert.Equal(LabScoreTier.High, SearchLabTabViewModel.GetScoreTier(0.95));
    }

    [Fact]
    public void ParseChatScores_parses_items_summary_and_explain_features()
    {
        const string json = """
        {
          "ok": true,
          "scorer": {"kind": "heuristic", "version": 0, "model_path": "/data/m.npz", "model_file_exists": false},
          "chat_id": -100555,
          "items": [
            {
              "row_id": 10, "message_id": 1, "user_id": 5, "sender": "Ali", "is_bot": false, "ts": 1764089000,
              "text": "خخخخ", "score": 0.03, "flags": 9216, "flag_names": ["LAUGH_ONLY", "HARD_RULE"],
              "rule": "laugh_only", "top_features": []
            },
            {
              "row_id": 11, "message_id": 2, "user_id": 1, "sender": "Nox", "is_bot": true, "ts": 1764089010,
              "text": "Meeting tomorrow\nat 5pm", "score": 0.38, "flags": 2, "flag_names": ["DATETIME"],
              "rule": null, "top_features": [{"feature": "flag_datetime", "weight": 1.4}]
            },
            {
              "row_id": 12, "message_id": 3, "user_id": 6, "sender": "Sara", "is_bot": false, "ts": 1764089020,
              "text": "my new phone number is 09121234567", "score": 0.85, "flags": 9, "flag_names": ["NUMBER", "PHONE_EMAIL"]
            }
          ],
          "summary": {
            "messages": 3, "scored": 3, "unscored": 0, "mean": 0.42, "kept": 2, "info_mass": 1.23,
            "keep_threshold": 0.35, "bot_keep_threshold": 0.55
          },
          "elapsed_ms": 3.5
        }
        """;

        var res = SearchLabTabViewModel.ParseChatScores(json);
        Assert.True(res.Ok);
        var d = res.Data!;
        Assert.Equal(-100555, d.ChatId);
        Assert.Equal(3, d.Items.Count);

        Assert.Equal(LabScoreTier.Low, d.Items[0].Tier);
        Assert.Equal("0.03", d.Items[0].ScoreText);
        Assert.Equal("LAUGH_ONLY, HARD_RULE", d.Items[0].FlagsSummary);

        Assert.True(d.Items[1].IsBot);
        Assert.Equal(LabScoreTier.Medium, d.Items[1].Tier);
        Assert.Equal("Meeting tomorrow at 5pm", d.Items[1].PreviewText);
        Assert.Single(d.Items[1].TopFeatures);
        Assert.Equal("flag_datetime", d.Items[1].TopFeatures[0].Feature);

        Assert.Equal(LabScoreTier.High, d.Items[2].Tier);
        Assert.Empty(d.Items[2].TopFeatures);

        Assert.Equal(3, d.Summary.Messages);
        Assert.Equal(2, d.Summary.Kept);
        Assert.Equal(1.23, d.Summary.InfoMass, 3);
        Assert.Contains("Messages: 3 (3 scored, 0 unscored)", d.Summary.SummaryLine);
        Assert.Contains("Mean: 0.420", d.Summary.SummaryLine);
        Assert.Contains("Kept: 2", d.Summary.SummaryLine);
        Assert.Contains("user≥0.35, bot≥0.55", d.Summary.SummaryLine);
    }

    [Fact]
    public void ParseSegmentsPreview_parses_kinds_and_segment_cards()
    {
        const string json = """
        {
          "ok": true,
          "chat_id": -100555,
          "messages": 10,
          "segments": [
            {
              "first_row_id": 1, "last_row_id": 6, "start_ts": 1764089000, "end_ts": 1764089050,
              "kind": "skipped", "close_reason": "gap", "info_mass": 0.12,
              "sender_ids": [5], "is_archived": false, "text_hash": "",
              "owned": [1, 2, 3, 4, 5, 6], "context": [], "rendered": ""
            },
            {
              "first_row_id": 7, "last_row_id": 10, "start_ts": 1764089100, "end_ts": 1764089200,
              "kind": "normal", "close_reason": "final", "info_mass": 2.912,
              "sender_ids": [6], "is_archived": false, "text_hash": "deadbeef",
              "owned": [7, 8, 9, 10], "context": [6], "rendered": "Sara: moved to Berlin"
            }
          ],
          "kinds": {"skipped": 1, "normal": 1},
          "cursor_row_id": 10,
          "pending_row_ids": [],
          "elapsed_ms": 5.2
        }
        """;

        var res = SearchLabTabViewModel.ParseSegmentsPreview(json);
        Assert.True(res.Ok);
        var d = res.Data!;
        Assert.Equal(10, d.Messages);
        Assert.Equal(10, d.CursorRowId);
        Assert.Equal(2, d.Kinds.Count);
        Assert.Equal(2, d.Segments.Count);

        var s0 = d.Segments[0];
        Assert.True(s0.IsSkipped);
        Assert.False(s0.HasRendered);
        Assert.Equal("rows 1..6", s0.RowsRangeText);
        Assert.Equal("owned 6 · ctx 0", s0.CountsText);

        var s1 = d.Segments[1];
        Assert.True(s1.IsNormal);
        Assert.True(s1.HasRendered);
        Assert.Equal("final", s1.CloseReason);
        Assert.Equal("mass 2.912", s1.InfoMassText);
        Assert.Equal("owned 4 · ctx 1", s1.CountsText);
        Assert.Equal("Sara: moved to Berlin", s1.Rendered);
    }

    [Fact]
    public void ParseMembership_parses_counts_groups_and_events()
    {
        const string json = """
        {
          "ok": true,
          "counts": {"member": 5, "left": 1, "kicked": 2},
          "event_counts": {"join": 9, "leave": 3},
          "groups": [
            {"chat_id": -100555, "title": "Berlin Crew", "bot_status": "member", "bot_status_at": "2026-11-30T10:00:00+00:00"},
            {"chat_id": -100999, "title": null, "bot_status": "kicked", "bot_status_at": "2026-11-29T08:00:00+00:00"}
          ],
          "events": [
            {"id": 12, "chat_id": -100555, "user_id": 7, "kind": "join", "at_row_id": 42, "at_ts": "2026-11-30T10:05:00+00:00", "source": "service"}
          ]
        }
        """;

        var res = SearchLabTabViewModel.ParseMembership(json);
        Assert.True(res.Ok);
        var d = res.Data!;
        Assert.Equal(3, d.BotStatusCounts.Count);
        Assert.Equal(2, d.EventCounts.Count);
        Assert.Equal(2, d.Groups.Count);
        Assert.Equal("Berlin Crew", d.Groups[0].DisplayTitle);
        Assert.True(d.Groups[0].IsMember);
        Assert.Equal("-100999", d.Groups[1].DisplayTitle);
        Assert.True(d.Groups[1].IsKicked);

        Assert.Single(d.Events);
        var ev = d.Events[0];
        Assert.Equal(-100555, ev.ChatId);
        Assert.Equal(7, ev.UserId);
        Assert.Equal("join", ev.Kind);
        Assert.Equal("service", ev.Source);
        Assert.Equal(42, ev.AtRowId);
    }

    [Fact]
    public void ParseEvalStatus_handles_absent_array_stages_and_object_stages()
    {
        const string absentJson = """{"ok": true, "present": false, "path": "/data/eval_status.json"}""";
        var absent = SearchLabTabViewModel.ParseEvalStatus(absentJson);
        Assert.True(absent.Ok);
        Assert.False(absent.Data!.Present);
        Assert.Equal("Evaluation not started (no eval_status.json)", absent.Data.Message);
        Assert.Empty(absent.Data.Stages);
        Assert.Equal(string.Empty, absent.Data.PrettyStatusJson);

        const string arrayStagesJson = """
        {
          "ok": true,
          "present": true,
          "path": "/data/eval_status.json",
          "updated_at": 1764089000.0,
          "status": {
            "stages": [
              {"name": "label", "done": 120, "total": 300, "state": "running"},
              {"name": "train", "done": 0, "total": 1, "state": "pending"}
            ]
          }
        }
        """;
        var withArray = SearchLabTabViewModel.ParseEvalStatus(arrayStagesJson, localTimeZone: TimeZoneInfo.Utc);
        Assert.True(withArray.Ok);
        Assert.True(withArray.Data!.Present);
        Assert.Equal("2025-11-25 16:43:20", withArray.Data.UpdatedAtLocal);
        Assert.Equal(2, withArray.Data.Stages.Count);
        Assert.Equal("label", withArray.Data.Stages[0].Name);
        Assert.Equal(0.4, withArray.Data.Stages[0].ProgressFraction, 3);
        Assert.Equal("120 / 300 (40%)", withArray.Data.Stages[0].ProgressText);
        Assert.Equal("running", withArray.Data.Stages[0].State);
        Assert.Contains("\"stages\"", withArray.Data.PrettyStatusJson);

        const string objStagesJson = """
        {
          "ok": true,
          "present": true,
          "path": "/data/eval_status.json",
          "updated_at": 1764089000.0,
          "status": {
            "stages": {
              "extract": {"done": 50, "total": 50, "status": "done"},
              "score": {"done": 25, "total": 100, "status": "running"}
            }
          }
        }
        """;
        var withObj = SearchLabTabViewModel.ParseEvalStatus(objStagesJson, localTimeZone: TimeZoneInfo.Utc);
        Assert.True(withObj.Ok);
        Assert.Equal(2, withObj.Data!.Stages.Count);
        Assert.Equal("extract", withObj.Data.Stages[0].Name);
        Assert.Equal(1.0, withObj.Data.Stages[0].ProgressFraction, 3);
        Assert.Equal("score", withObj.Data.Stages[1].Name);
        Assert.Equal(0.25, withObj.Data.Stages[1].ProgressFraction, 3);
    }

    [Fact]
    public void Parse_methods_report_ok_false_transport_and_json_errors()
    {
        const string okFalse = """{"ok": false, "error": "Give text or chat_id"}""";
        var err1 = SearchLabTabViewModel.ParseScoreText(okFalse);
        Assert.False(err1.Ok);
        Assert.Equal("Give text or chat_id", err1.Error);

        var err2 = SearchLabTabViewModel.ParseMembership("""{"ok": true}""", transportError: "unknown lab method");
        Assert.False(err2.Ok);
        Assert.Equal("unknown lab method", err2.Error);

        var err3 = SearchLabTabViewModel.ParseEvalStatus("{broken");
        Assert.False(err3.Ok);
        Assert.Contains("Invalid JSON", err3.Error);
    }

    // The shape eval/chat_search/status.py really writes: one object per step, labels nested per backend.
    [Fact]
    public void ParseEvalStatus_maps_real_eval_steps_to_rows()
    {
        const string json = """
        {
          "ok": true, "present": true, "path": "/srv/nox/data/eval_status.json", "updated_at": 1764089000.0,
          "status": {
            "snapshot": {"host": "tp1", "message_count": 232658, "taken_at": "2026-11-30T10:19:40Z"},
            "sample": {"total": 5000, "chats": 206, "by_split": {"train": 3133, "test": 1264}},
            "labels": {
              "claude": {"done": 1250, "total": 5000, "invalid": 0, "cost_calls": 25, "model": "sonnet"},
              "gemini": {"done": 5000, "total": 5000, "invalid": 2, "cost_calls": 100, "model": "Gemini 4 Neon"}
            },
            "updated_at": "2026-11-30T10:30:00Z"
          }
        }
        """;
        var parsed = SearchLabTabViewModel.ParseEvalStatus(json, localTimeZone: TimeZoneInfo.Utc);
        Assert.True(parsed.Ok);
        var rows = parsed.Data!.Stages.ToDictionary(r => r.Name);
        Assert.Equal(new[] { "labels/claude", "labels/gemini", "sample", "snapshot" }, rows.Keys.OrderBy(k => k).ToArray());
        Assert.Equal("1250 / 5000 (25%)", rows["labels/claude"].ProgressText);
        Assert.Equal(1.0, rows["labels/gemini"].ProgressFraction, 3);
        Assert.Equal("complete", rows["snapshot"].State);
        Assert.Equal(string.Empty, rows["snapshot"].ProgressText);
        // "sample" has a total (its size) but no done counter: a finished step, not "0 / 5000".
        Assert.Equal("complete", rows["sample"].State);
        Assert.Equal(string.Empty, rows["sample"].ProgressText);
    }
}
