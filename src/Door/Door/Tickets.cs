using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Online.Contract;
using Online.Shell;

namespace Online.Door;

/// <summary>Exactly what Store's encrypted app ticket gives (store header), no more: "borrowed" is a yes or no, the lender is not named.</summary>
public sealed record Ticket(string Store, uint App, DateTimeOffset At, bool Owns, bool Borrowed, string Said);

public interface ITicketOpener { Ticket? Open(string text); }

/// <summary>Stands in for the store's library: same idea (sealed with a key only we have), own form. Does not exist where the program runs for real.</summary>
public sealed class StandInTickets(byte[] key) : ITicketOpener
{
    public Ticket? Open(string text)
    {
        var b = text.Length > 4096 ? null : Paper.Bytes(text);
        if (b == null || b.Length < 29) return null;
        var plain = new byte[b.Length - 28];
        try { using var a = new AesGcm(key, 16); a.Decrypt(b.AsSpan(0, 12), b.AsSpan(28), b.AsSpan(12, 16), plain); return JsonSerializer.Deserialize<Ticket>(plain); }
        catch (Exception e) when (e is CryptographicException or JsonException) { return null; }
    }
}

/// <summary>For the real place until the store's library is in: opens nothing.</summary>
public sealed class NoTickets : ITicketOpener { public Ticket? Open(string text) => null; }

/// <summary>One-time numbers for tickets. Making one costs no database: it carries its end and our seal. The number of the restore is in the seal:
/// a restore forgets which ones were used, so it makes all from before worthless.</summary>
public sealed class Challenges(KeyFolder keys, Chance chance, Gate gate)
{
    byte[] Seal(ReadOnlySpan<byte> open)
    {
        Span<byte> b = stackalloc byte[32]; open.CopyTo(b); BinaryPrimitives.WriteInt64BigEndian(b[24..], gate.Life); return HMACSHA256.HashData(keys.Challenge, b)[..16];
    }
    public static readonly TimeSpan Life = TimeSpan.FromMinutes(5);
    public ChallengeAnswer Make(DateTimeOffset now)
    {
        var b = new byte[40]; var until = now + Life;
        BinaryPrimitives.WriteInt64BigEndian(b, until.ToUnixTimeSeconds()); chance.Bytes(16).CopyTo(b, 8);
        Seal(b.AsSpan(0, 24)).CopyTo(b, 24);
        return new(Paper.Text(b), until);
    }
    /// <summary>null = not ours.</summary>
    public DateTimeOffset? Until(string text)
    {
        var b = text.Length > 100 ? null : Paper.Bytes(text);
        if (b is not { Length: 40 } || !CryptographicOperations.FixedTimeEquals(Seal(b.AsSpan(0, 24)), b.AsSpan(24))) return null;
        return DateTimeOffset.FromUnixTimeSeconds(BinaryPrimitives.ReadInt64BigEndian(b));
    }
    public static byte[] Hash(string text) => SHA256.HashData(Encoding.ASCII.GetBytes(text));
}
