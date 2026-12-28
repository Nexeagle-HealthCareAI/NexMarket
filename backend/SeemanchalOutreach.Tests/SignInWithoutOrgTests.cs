using SeemanchalOutreach.Api.Services;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>Sign-in with a mobile number or email and no organisation box: what a typed sign-in matches.</summary>
    public class SignInWithoutOrgTests
    {
        [Theory]
        [InlineData("9876543210")]
        [InlineData("98765 43210")]
        [InlineData("+91 98765 43210")]
        [InlineData("+91-98765-43210")]
        [InlineData("919876543210")]
        [InlineData("09876543210")]
        public void A_mobile_number_typed_any_common_way_matches_the_stored_ten_digits(string typed)
        {
            var (_, phone, email) = SignInFinder.Ids(typed);
            Assert.Equal("9876543210", phone);
            Assert.Null(email);
        }

        [Fact]
        public void An_email_is_matched_in_small_letters()
        {
            var (t, phone, email) = SignInFinder.Ids("  Asha.Rao@CityLab.in ");
            Assert.Equal("Asha.Rao@CityLab.in", t);
            Assert.Null(phone);
            Assert.Equal("asha.rao@citylab.in", email);
        }

        [Theory]
        [InlineData("MKT-1001")]
        [InlineData("admin")]
        public void A_user_id_stays_as_typed_and_is_not_read_as_a_phone(string typed)
        {
            var (t, phone, email) = SignInFinder.Ids(typed);
            Assert.Equal(typed, t);
            Assert.Null(phone);
            Assert.Null(email);
        }

        [Fact]
        public void A_short_number_is_not_turned_into_a_mobile_number()
        {
            Assert.Null(SignInFinder.Ids("12345").Phone);
            Assert.Equal("", SignInFinder.Ids("   ").Typed);
        }
    }
}
