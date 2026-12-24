using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using SeemanchalOutreach.Api.Controllers;
using SeemanchalOutreach.Domain.Entities;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    public class GameRulesTests
    {
        private static GameQuestionDto Q(string q, int answer, params string[] o) => new() { Q = q, Options = o.ToList(), Answer = answer, Explain = "e", Scene = "salt" };

        [Fact]
        public void Links_are_plain_lowercase()
        {
            Assert.Equal("stone-quiz", GameRules.Slug("  Stone Quiz! "));
            Assert.Equal("", GameRules.Slug("पथरी"));
        }

        [Fact]
        public void Ten_digit_whatsapp_numbers_get_india_code()
        {
            Assert.Equal("919234606330", GameRules.WhatsApp("92346 06330"));
            Assert.Equal("919234606330", GameRules.WhatsApp("+91 92346-06330"));
        }

        [Fact]
        public void Dropping_blank_answers_keeps_the_right_one()
        {
            var q = GameRules.Clean(new[] { Q("a?", 2, "x", "", "y") }).Single();
            Assert.Equal(new[] { "x", "y" }, q.Options);
            Assert.Equal(1, q.Answer);
            var blankRight = GameRules.Clean(new[] { Q("a?", 1, "x", " ", "y") }).Single();
            Assert.Equal(-1, blankRight.Answer);
        }

        [Fact]
        public void Unknown_drawings_fall_back_to_the_doctor_sign()
        {
            var q = Q("a?", 0, "x", "y"); q.Scene = "nope";
            Assert.Equal("doctor", GameRules.Clean(new[] { q }).Single().Scene);
        }

        [Fact]
        public void A_game_needs_three_questions_and_a_whatsapp_number()
        {
            var g = new Game { Title = "t", Slug = "tt", WhatsApp = "" };
            var p = GameRules.Problems(g, GameRules.Clean(new[] { Q("a?", 0, "x", "y") }));
            Assert.Contains(p, x => x.Contains("3 questions"));
            Assert.Contains(p, x => x.Contains("WhatsApp"));
            g.WhatsApp = "919234606330";
            Assert.Empty(GameRules.Problems(g, GameRules.Clean(new[] { Q("a?", 0, "x", "y"), Q("b?", 1, "x", "y"), Q("c?", 0, "x", "y") })));
        }

        [Fact]
        public void Claims_and_prices_are_flagged_but_ordinary_words_are_not()
        {
            var g = new Game { Title = "सबसे अच्छा इलाज", WhatsAppText = "best doctor, free check-up" };
            var w = GameRules.Words(g, new List<GameQuestionDto> { Q("is it curable?", 0, "x", "y") });
            Assert.Contains("सबसे अच्छा", w);
            Assert.Contains("best", w);
            Assert.Contains("free", w);
            Assert.DoesNotContain("cure", w);
        }

        [Fact]
        public void Villages_are_tidied_and_symbols_removed()
        {
            Assert.Equal("Rizwanpur", GameRules.Village("  rizwanpur!! "));
            Assert.Equal("कदवा", GameRules.Village(" कदवा 123 "));
            Assert.Equal("", GameRules.Village("123"));
        }

        [Fact]
        public void The_published_copy_keeps_hindi_readable()
        {
            var g = new Game { Slug = "sehat", Title = "सेहत", WhatsApp = "919234606330" };
            var json = GameRules.PublishedJson(g, GameRules.Clean(new[] { Q("पानी?", 0, "हाँ", "नहीं") }));
            Assert.Contains("सेहत", json);
            using var doc = JsonDocument.Parse(json);
            Assert.Equal(0, doc.RootElement.GetProperty("questions")[0].GetProperty("answer").GetInt32());
        }

        [Fact]
        public void The_starter_game_has_seven_valid_questions()
        {
            var qs = JsonSerializer.Deserialize<List<GameQuestionDto>>(StarterGames.SehatQuestions, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
            Assert.Equal(7, qs.Count);
            Assert.All(GameRules.Clean(qs), q => Assert.InRange(q.Answer, 0, q.Options!.Count - 1));
        }

        [Fact]
        public void The_new_year_game_has_six_questions_with_resolutions_and_no_flagged_words()
        {
            var qs = GameRules.Clean(JsonSerializer.Deserialize<List<GameQuestionDto>>(StarterGames.NayaSaalQuestions, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!);
            Assert.Equal(6, qs.Count);
            Assert.All(qs, q => { Assert.InRange(q.Answer, 0, q.Options!.Count - 1); Assert.False(string.IsNullOrWhiteSpace(q.Tip)); });
            Assert.Empty(GameRules.Words(new Game { Title = "नए साल का सेहत चेकअप" }, qs));
            Assert.Contains("\"tip\"", GameRules.PublishedJson(new Game { Slug = "naya-saal" }, qs));
        }
    }
}
