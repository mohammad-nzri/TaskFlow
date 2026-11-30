using System.Buffers.Text;
using System.Globalization;
using System.Text;

namespace TaskFlow.SharedKernel.Paging;

/// <summary>
/// Opaque cursor for feeds ordered by <c>(createdAt desc, id desc)</c>. The id breaks ties between rows
/// written in the same tick.
/// </summary>
public readonly record struct TimeCursor(DateTimeOffset CreatedAt, Guid Id)
{
    public string Encode()
    {
        var raw = string.Create(CultureInfo.InvariantCulture, $"{CreatedAt.UtcTicks}:{Id:N}");
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(raw)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static bool TryDecode(string? value, out TimeCursor cursor)
    {
        cursor = default;
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128)
            return false;

        var base64 = value.Replace('-', '+').Replace('_', '/');
        base64 = base64.PadRight(base64.Length + ((4 - base64.Length % 4) % 4), '=');

        var buffer = new byte[Base64.GetMaxDecodedFromUtf8Length(base64.Length)];
        if (!Convert.TryFromBase64String(base64, buffer, out var written))
            return false;

        var parts = Encoding.UTF8.GetString(buffer, 0, written).Split(':');
        if (parts.Length != 2
            || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            || ticks < DateTimeOffset.MinValue.UtcTicks || ticks > DateTimeOffset.MaxValue.UtcTicks
            || !Guid.TryParseExact(parts[1], "N", out var id))
            return false;

        cursor = new TimeCursor(new DateTimeOffset(ticks, TimeSpan.Zero), id);
        return true;
    }
}
