using System.Buffers.Binary;
using System.Security.Cryptography;

namespace TaskFlow.SharedKernel.Ids;

/// <summary>
/// Creates time-ordered GUIDs in the version 7 layout (48-bit Unix milliseconds, then random bits).
/// </summary>
/// <remarks>
/// Ids that grow over time keep B-tree inserts at the end of the index instead of scattering them, and
/// they can be generated before the row is written, which lets the audit log record the id of a new
/// entity in the same save.
/// </remarks>
public static class SequentialGuid
{
    public static Guid NewGuid() => NewGuid(DateTimeOffset.UtcNow);

    public static Guid NewGuid(DateTimeOffset timestamp)
    {
        Span<byte> bytes = stackalloc byte[16];
        RandomNumberGenerator.Fill(bytes);

        var milliseconds = timestamp.ToUnixTimeMilliseconds();
        Span<byte> time = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(time, milliseconds);
        time[2..].CopyTo(bytes);

        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x70); // version 7
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC 4122 variant

        return new Guid(bytes, bigEndian: true);
    }
}
