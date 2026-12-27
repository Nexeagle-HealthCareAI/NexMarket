using System;
using System.Collections.Generic;
using System.Linq;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Domain.Entities;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>The Content tracker on Today: columns, cell states, who marked it, what is late, the 7 pm message.</summary>
    public class ContentTrackerTests
    {
        // Thursday 31 Dec 2026, 12:00 noon IST.
        private static readonly DateTime Noon = new(2026, 12, 31, 6, 30, 0, DateTimeKind.Utc);

        [Fact]
        public void There_are_eight_columns_and_every_platform_has_one()
        {
            Assert.Equal(new[] { "instagram", "facebook", "youtube", "x", "linkedin", "google", "whatsapp", "others" }, ContentTracker.Columns.Select(c => c.Key));
            foreach (var p in ContentTracker.PlatformLabels.Keys) Assert.NotNull(ContentTracker.ColumnOf(p));
            Assert.Equal("whatsapp", ContentTracker.ColumnOf("wachannel"));
            Assert.Equal("others", ContentTracker.ColumnOf("sharechat"));
            Assert.Equal("google", ContentTracker.ColumnOf("gbp"));
        }

        [Fact]
        public void Due_times_are_read_in_india_time()
        {
            Assert.Equal(new DateTime(2026, 12, 31, 13, 0, 0, DateTimeKind.Utc), ContentTracker.DueUtc("2026-12-31", "18:30"));
            Assert.Equal("due", ContentTracker.Timing(ContentTracker.DueUtc("2026-12-31", "18:30"), Noon));
            Assert.Equal("late", ContentTracker.Timing(ContentTracker.DueUtc("2026-12-28", "18:30"), Noon));
            Assert.Equal("ready", ContentTracker.Timing(ContentTracker.DueUtc("2027-01-01", "09:00"), Noon));
        }

        private static ContentTracker.Part P(string platform, string state, string? via = null, string? by = null) =>
            new() { Platform = platform, Label = platform, State = state, Via = via, By = by };

        [Fact]
        public void A_cell_is_posted_only_when_every_platform_in_it_is()
        {
            var c = ContentTracker.CellOf("whatsapp", new() { P("wachannel", "posted"), P("wastatus", "due") });
            Assert.Equal("due", c.State);
            Assert.Equal("1 of 2 out", c.Note);
            Assert.Equal("posted", ContentTracker.CellOf("whatsapp", new() { P("wachannel", "posted"), P("wastatus", "posted") }).State);
            Assert.Equal("none", ContentTracker.CellOf("x", new()).State);
        }

        [Fact]
        public void The_most_urgent_state_wins()
        {
            Assert.Equal("late", ContentTracker.CellOf("others", new() { P("quora", "ready"), P("substack", "late"), P("snapchat", "scheduled") }).State);
            Assert.Equal("failed", ContentTracker.CellOf("others", new() { P("quora", "failed"), P("substack", "due") }).State);
        }

        [Fact]
        public void A_cell_says_who_posted_it()
        {
            Assert.Equal("by Claude", ContentTracker.CellOf("instagram", new() { P("instagram", "posted", "claude", "admin") }).Note);
            Assert.Equal("by NexMarket", ContentTracker.CellOf("facebook", new() { P("facebook", "posted", "system") }).Note);
            Assert.Equal("DMS-1001", ContentTracker.CellOf("x", new() { P("x", "posted", "crm", "DMS-1001") }).Note);
        }

        private static ContentTracker.Row R(string id, params ContentTracker.Part[] parts) =>
            new() { Source = "post", Id = id, Kind = "Post", Title = "Kidney stone: what the size means", Day = "2026-12-28", Owner = "DMS-1001", Cells = ContentTracker.Cells(parts) };

        [Fact]
        public void A_row_is_done_late_or_due_from_its_cells()
        {
            Assert.Equal("done", ContentTracker.RowState(R("a", P("instagram", "posted"), P("gbp", "scheduled")), Noon));
            Assert.Equal("late", ContentTracker.RowState(R("b", P("instagram", "posted"), P("linkedin", "late")), Noon));
            Assert.Equal("due", ContentTracker.RowState(R("c", P("instagram", "due"), P("x", "ready")), Noon));
            Assert.Equal("writing", ContentTracker.RowState(R("d", P("instagram", "writing")), Noon));
        }

        [Fact]
        public void Late_lines_name_the_day_and_the_platforms()
        {
            var r = R("a", P("instagram", "posted"), P("linkedin", "late"), P("quora", "late"));
            r.State = "late";
            var line = Assert.Single(ContentTracker.LateLines(new[] { r }));
            Assert.Equal("Monday's post \"Kidney stone: what the size means\" isn't out on LinkedIn, Others yet", line);
        }

        [Fact]
        public void A_shoot_with_no_platforms_is_late_by_its_own_time()
        {
            var t = new ContentTask { Kind = "shoot", Title = "Record 2 clips with Dr Noori", DueAt = ContentTracker.DueUtc("2026-12-30", "17:00"), Owner = "FAG-1002" };
            var row = ContentTracker.TaskRow(t, Noon);
            Assert.Equal("late", row.State);
            Assert.All(row.Cells, c => Assert.Equal("none", c.State));
            Assert.Equal("Shoot", row.Kind);
            Assert.Equal(1, ContentTracker.Counts(new[] { row })["late"]);
            t.DoneAt = Noon;
            Assert.Equal("done", ContentTracker.TaskRow(t, Noon).State);
        }

        [Fact]
        public void A_task_with_platforms_counts_its_marks()
        {
            var t = new ContentTask { Kind = "camp", Title = "Banmankhi camp photos", DueAt = ContentTracker.DueUtc("2027-01-03", "18:00"), PlatformsJson = "[\"instagram\",\"facebook\"]" };
            ContentTracker.SetMarks(t, new List<PubMark> { new() { Platform = "instagram", Url = "https://instagram.com/p/x", By = "admin", Via = "claude" } });
            var row = ContentTracker.TaskRow(t, Noon);
            Assert.Equal("posted", row.Cells.First(c => c.Column == "instagram").State);
            Assert.Equal("ready", row.Cells.First(c => c.Column == "facebook").State);
            Assert.Equal("by Claude", row.Cells.First(c => c.Column == "instagram").Note);
        }

        [Fact]
        public void Unknown_platforms_in_a_task_are_left_out()
        {
            var t = new ContentTask { PlatformsJson = "[\"instagram\",\"myspace\",\"instagram\"]" };
            Assert.Equal(new[] { "instagram" }, ContentTracker.PlatformsOf(t));
        }

        [Fact]
        public void The_week_starts_on_monday()
        {
            Assert.Equal(new DateOnly(2026, 12, 28), ContentTracker.WeekStart(new DateOnly(2026, 12, 31)));
            Assert.Equal(new DateOnly(2026, 12, 28), ContentTracker.WeekStart(new DateOnly(2027, 1, 3)));
            Assert.Equal(new DateOnly(2026, 12, 28), ContentTracker.WeekStart(new DateOnly(2026, 12, 28)));
        }

        [Fact]
        public void The_7pm_message_goes_to_each_owner_once_and_never_to_claude()
        {
            var late = R("a", P("linkedin", "late")); late.State = "late";
            var due = R("b", P("instagram", "due")); due.State = "due"; due.Title = "Prostate";
            var mine = R("c", P("x", "late")); mine.State = "late"; mine.Owner = "claude";
            var task = new ContentTracker.Row { Source = "task", Id = "t1", Kind = "Shoot", Title = "Record 2 clips", Day = "2027-01-01", Time = "17:00", Owner = "FAG-1002", State = "upcoming" };
            var digests = ContentReminders.Digests(new[] { late, due, mine, task }, new List<string> { "t1" });
            Assert.Equal(2, digests.Count);
            var talha = digests.Single(d => d.Owner == "DMS-1001");
            Assert.Equal("Content: 1 late, 1 still to post today", talha.Title);
            Assert.Contains("Today: Prostate", talha.Body);
            Assert.Equal("Content: 1 for tomorrow", digests.Single(d => d.Owner == "FAG-1002").Title);
        }
    }
}
