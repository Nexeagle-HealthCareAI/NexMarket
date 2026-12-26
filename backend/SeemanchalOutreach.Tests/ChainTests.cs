using System.Collections.Generic;
using SeemanchalOutreach.Api.Services;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>Chains of centres: the new-centre form's rules and the renaming of copied text.</summary>
    public class ChainTests
    {
        private static ChainService.NewCentre Good() => new() { Name = "Glisan Lab Araria", Kind = "lab", Town = "Araria", Address = "Station Road, Araria" };

        [Fact]
        public void A_good_new_centre_gets_a_sign_in_name_from_its_name()
        {
            var bad = ChainService.Check(Good(), "main", out var key);
            Assert.Empty(bad);
            Assert.Equal("glisan-lab-araria", key);
        }

        [Fact]
        public void Wrong_kinds_names_and_parts_are_refused()
        {
            var d = Good(); d.Kind = "spa"; d.Town = "A"; d.Copy = new List<string> { "patients" }; d.Key = "main";
            var bad = ChainService.Check(d, "main", out _);
            Assert.Contains("kind", bad.Keys);
            Assert.Contains("town", bad.Keys);
            Assert.Contains("copy", bad.Keys);
            Assert.Contains("key", bad.Keys);
        }

        [Fact]
        public void Copied_rules_take_the_new_centres_names()
        {
            var src = PracticeProfile.First();
            var text = "You answer WhatsApp messages at Glisan Akbari Super Speciality Hospital, Purnia. Address: Glisan Akbari Super Speciality Hospital, Dharamshala Road, Line Bazar, Purnia, Bihar 854301.";
            var t = ChainService.Rename(text, src, "Glisan Lab Araria", "Araria", "Station Road, Araria");
            Assert.DoesNotContain("Super Speciality", t);
            Assert.DoesNotContain("Purnia", t);
            Assert.Contains("Address: Station Road, Araria.", t);
            Assert.Contains("at Glisan Lab Araria, Araria.", t);
        }
    }
}
