using TaskFlow.SharedKernel.Paging;

namespace TaskFlow.UnitTests.SharedKernel;

public class TimeCursorTests
{
    [Fact]
    public void Round_trips_through_its_url_safe_encoding()
    {
        var cursor = new TimeCursor(new DateTimeOffset(2026, 11, 30, 12, 34, 56, 789, TimeSpan.FromHours(3.5)), Guid.NewGuid());

        var encoded = cursor.Encode();

        encoded.Should().MatchRegex("^[A-Za-z0-9_-]+$");
        TimeCursor.TryDecode(encoded, out var decoded).Should().BeTrue();
        decoded.Id.Should().Be(cursor.Id);
        decoded.CreatedAt.Should().Be(cursor.CreatedAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not base64 !")]
    [InlineData("MTIzNDU")] // "12345" without an id
    public void Rejects_malformed_cursors(string? value)
    {
        TimeCursor.TryDecode(value, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("-1:0123456789abcdef0123456789abcdef")]
    [InlineData("99999999999999999999:0123456789abcdef0123456789abcdef")]
    [InlineData("638000000000000000:not-a-guid")]
    public void Rejects_cursors_with_invalid_parts(string raw)
    {
        var encoded = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(raw)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        TimeCursor.TryDecode(encoded, out _).Should().BeFalse();
    }

    [Fact]
    public void Rejects_oversized_input()
    {
        TimeCursor.TryDecode(new string('A', 500), out _).Should().BeFalse();
    }
}
