using SeemanchalOutreach.Api.Services;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>Leads → Book in 1HMS: the mobile number 1HMS gets.</summary>
    public class HmsTests
    {
        [Theory]
        [InlineData("919609926820", "9609926820")]
        [InlineData("+91 96099 26820", "9609926820")]
        [InlineData("09609926820", "9609926820")]
        [InlineData("9609926820", "9609926820")]
        public void Mobile_is_sent_as_ten_digits(string phone, string expected) => Assert.Equal(expected, HmsService.Mobile10(phone));

        [Theory]
        [InlineData("5609926820")]
        [InlineData("12345")]
        [InlineData("")]
        [InlineData(null)]
        public void Bad_numbers_are_refused(string? phone) => Assert.Null(HmsService.Mobile10(phone));
    }
}
