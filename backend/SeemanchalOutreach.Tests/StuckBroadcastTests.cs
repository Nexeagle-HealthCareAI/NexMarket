using System;
using SeemanchalOutreach.Api.Controllers;
using SeemanchalOutreach.Domain.Entities;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    public class StuckBroadcastTests
    {
        private static readonly DateTime Now = new(2026, 12, 22, 14, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void SendingForDaysIsStuck() =>
            Assert.True(BroadcastsController.IsStuck(new Broadcast { Status = "sending", ScheduledAt = Now.AddDays(-5) }, Now));

        [Fact]
        public void SendingJustNowIsNotStuck() =>
            Assert.False(BroadcastsController.IsStuck(new Broadcast { Status = "sending", ScheduledAt = Now.AddMinutes(-10) }, Now));

        [Fact]
        public void UnscheduledUsesCreatedAt() =>
            Assert.True(BroadcastsController.IsStuck(new Broadcast { Status = "sending", ScheduledAt = null, CreatedAt = Now.AddHours(-3) }, Now));

        [Theory]
        [InlineData("scheduled")]
        [InlineData("sent")]
        [InlineData("failed")]
        public void OnlySendingCanBeStuck(string status) =>
            Assert.False(BroadcastsController.IsStuck(new Broadcast { Status = status, ScheduledAt = Now.AddDays(-5) }, Now));
    }
}
