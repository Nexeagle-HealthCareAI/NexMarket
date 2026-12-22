using System.Text.Json;
using SeemanchalOutreach.Api.Services;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>The instant reply with Memo's welcome picture on top of the "Appointment lein" button.</summary>
    public class WelcomePictureTests
    {
        private static JsonElement Json(object o) => JsonDocument.Parse(JsonSerializer.Serialize(o)).RootElement;

        [Theory]
        [InlineData("https://nexmarket.nexeagle.com/brand/memo-welcome.jpg", true)]
        [InlineData("https://example.com/a/Memo.PNG", true)]
        [InlineData("https://example.com/memo.jpeg?v=2", true)]
        [InlineData("http://example.com/memo.jpg", false)]
        [InlineData("https://example.com/memo.webp", false)]
        [InlineData("/brand/memo-welcome.jpg", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void Only_public_https_jpg_or_png_links(string? url, bool ok) => Assert.Equal(ok, WaBookingBot.IsImageLink(url));

        [Fact]
        public void Picture_rides_on_top_of_the_button()
        {
            var j = Json(WaBookingBot.StartButton("Namaste! Main Memo hoon.", "https://nexmarket.nexeagle.com/brand/memo-welcome.jpg"));
            Assert.Equal("button", j.GetProperty("type").GetString());
            Assert.Equal("image", j.GetProperty("header").GetProperty("type").GetString());
            Assert.Equal("https://nexmarket.nexeagle.com/brand/memo-welcome.jpg", j.GetProperty("header").GetProperty("image").GetProperty("link").GetString());
            Assert.Equal("Namaste! Main Memo hoon.", j.GetProperty("body").GetProperty("text").GetString());
            var b = j.GetProperty("action").GetProperty("buttons")[0].GetProperty("reply");
            Assert.Equal("bk_start", b.GetProperty("id").GetString());
            Assert.Equal(WaBookingBot.StartLabel, b.GetProperty("title").GetString());
        }

        [Fact]
        public void No_or_bad_picture_means_the_plain_button()
        {
            Assert.False(Json(WaBookingBot.StartButton("Hi", null)).TryGetProperty("header", out _));
            Assert.False(Json(WaBookingBot.StartButton("Hi", "http://x.com/a.jpg")).TryGetProperty("header", out _));
            Assert.Equal(JsonSerializer.Serialize(WaBookingBot.StartButton("Hi")), JsonSerializer.Serialize(WaBookingBot.StartButton("Hi", "")));
        }
    }
}
