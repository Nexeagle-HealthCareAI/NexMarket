using System.Linq;
using System.Text.Json.Nodes;
using SeemanchalOutreach.Api.Services;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>Claude reading the reports patients send: what is saved, and that the picture reaches Claude.</summary>
    public class ReportReaderTests
    {
        [Fact]
        public void Saves_kind_date_name_then_the_values()
        {
            var a = JsonNode.Parse("""{"kind":"USG KUB","date":"19 Dec 2026","patient":"Mohd Yunus, 66, M","values":["Left kidney: calculus 7.2 mm","Prostate: 38 g",""],"note":"USG report hai, saaf padh gaya"}""")!.AsObject();
            var (data, note) = ReportReader.Compose(a);
            Assert.Equal("USG KUB, 19 Dec 2026, Mohd Yunus, 66, M\nLeft kidney: calculus 7.2 mm\nProstate: 38 g", data);
            Assert.Equal("USG report hai, saaf padh gaya", note);
        }

        [Fact]
        public void A_picture_that_is_not_a_report_saves_no_values()
        {
            var (data, _) = ReportReader.Compose(JsonNode.Parse("""{"kind":"Not a medical document","values":[],"note":"Selfie hai"}""")!.AsObject());
            Assert.Equal("Not a medical document", data);
        }

        [Fact]
        public void The_instructions_forbid_advice()
        {
            Assert.Contains("never diagnose", ReportReader.Instructions);
            Assert.Contains("never suggest a medicine", ReportReader.Instructions);
        }

        [Fact]
        public void The_photo_is_passed_to_claude_as_an_image_block()
        {
            var messages = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = "Read it." },
                new JsonObject { ["role"] = "user", ["content"] = new JsonArray(
                    new JsonObject { ["type"] = "image", ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = "image/jpeg", ["data"] = "AAAA" } },
                    new JsonObject { ["type"] = "text", ["text"] = "Read this document." }) },
            };
            var body = AiClient.ToClaude(messages, null, new JsonObject { ["type"] = "json_object" });
            var blocks = body["messages"]![0]!["content"]!.AsArray().Select(b => b!["type"]!.ToString()).ToList();
            Assert.Equal(new[] { "image", "text" }, blocks);
        }
    }
}
