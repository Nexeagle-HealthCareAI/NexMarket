using System.Text.Json.Nodes;
using SeemanchalOutreach.Api.Controllers;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Domain.Entities;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>Sprints that are forgotten (never started, run past their end), velocity, and the connector's sprint tools.</summary>
    public class SprintRhythmTests
    {
        private static readonly DateOnly Day = new(2026, 12, 27);

        private static WorkSprint S(string status, string start, string end) => new()
        {
            Name = "Sprint 1", Status = status, StartDate = DateOnly.Parse(start), EndDate = DateOnly.Parse(end),
        };

        [Fact]
        public void A_planned_sprint_whose_start_day_passed_is_late()
        {
            Assert.Equal("not_started", WorkBoardController.SprintLate(S("planned", "2026-12-20", "2027-01-02"), Day));
            Assert.Equal("dates_over", WorkBoardController.SprintLate(S("planned", "2026-12-14", "2026-12-26"), Day));
            Assert.Null(WorkBoardController.SprintLate(S("planned", "2026-12-28", "2027-01-10"), Day));
            Assert.Null(WorkBoardController.SprintLate(S("planned", "2026-12-27", "2027-01-09"), Day));
        }

        [Fact]
        public void A_running_sprint_past_its_last_day_is_late()
        {
            Assert.Equal("not_completed", WorkBoardController.SprintLate(S("active", "2026-12-14", "2026-12-26"), Day));
            Assert.Null(WorkBoardController.SprintLate(S("active", "2026-12-14", "2026-12-27"), Day));
            Assert.Null(WorkBoardController.SprintLate(S("closed", "2026-12-01", "2026-12-14"), Day));
        }

        [Fact]
        public void Over_commit_warns_only_well_above_velocity()
        {
            Assert.Null(WorkBoardController.OverCommitWarning(37, null));
            Assert.Null(WorkBoardController.OverCommitWarning(25, 22));
            Assert.Contains("37 points", WorkBoardController.OverCommitWarning(37, 22));
        }

        private static JsonObject Args(string json) => JsonNode.Parse(json)!.AsObject();

        [Fact]
        public void Backlog_word_becomes_the_empty_sprint_id()
        {
            var t = McpCatalog.Find("work_card_update")!;
            var (_, path, body, err) = McpCatalog.Build(t, Args("{\"id\":\"8e5dc106-f877-4272-be3e-b6dfb4bcb746\",\"sprintId\":\"backlog\"}"));
            Assert.Null(err);
            Assert.EndsWith("/work/cards/8e5dc106-f877-4272-be3e-b6dfb4bcb746", path);
            Assert.Contains(Guid.Empty.ToString(), body);
            (_, _, body, _) = McpCatalog.Build(t, Args("{\"id\":\"8e5dc106-f877-4272-be3e-b6dfb4bcb746\",\"sprintId\":\"\"}"));
            Assert.Contains(Guid.Empty.ToString(), body);
            var real = "655e216e-b644-44c4-9e62-3ddaf82a139d";
            (_, _, body, _) = McpCatalog.Build(t, Args($"{{\"id\":\"x\",\"sprintId\":\"{real}\"}}"));
            Assert.Contains(real, body);
        }

        [Fact]
        public void Complete_tool_sends_backlog_as_no_target()
        {
            var t = McpCatalog.Find("work_sprint_complete")!;
            var (method, path, body, _) = McpCatalog.Build(t, Args("{\"id\":\"c9d5df75-b475-46ef-843b-dcb5d29617f3\",\"moveTo\":\"backlog\"}"));
            Assert.Equal("POST", method);
            Assert.EndsWith("/work/sprints/c9d5df75-b475-46ef-843b-dcb5d29617f3/complete", path);
            Assert.DoesNotContain("moveTo", body);
            (_, _, body, _) = McpCatalog.Build(t, Args("{\"id\":\"s\",\"moveTo\":\"655e216e-b644-44c4-9e62-3ddaf82a139d\"}"));
            Assert.Contains("655e216e", body);
        }

        [Fact]
        public void Board_can_be_read_one_sprint_at_a_time()
        {
            var (_, path, _, _) = McpCatalog.Build(McpCatalog.Find("work_board")!, Args("{\"sprint\":\"current\"}"));
            Assert.EndsWith("/api/v1/work?sprint=current", path);
        }
    }
}
