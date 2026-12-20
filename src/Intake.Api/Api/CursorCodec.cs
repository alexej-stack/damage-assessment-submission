using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using Intake.Api.Domain;
using Microsoft.AspNetCore.WebUtilities;

namespace Intake.Api.Api;

internal sealed class CursorCodec
{
    private const byte FormatVersion = 1;
    private const int HashSize = 32;
    private const int PayloadSize = 1 + 4 * sizeof(long) + HashSize;
    private const int TokenSize = PayloadSize + HashSize;
    private readonly byte[] _key;

    public CursorCodec(IConfiguration configuration)
    {
        var value = configuration["Pagination:SigningKey"];
        if (string.IsNullOrEmpty(value))
        {
            // Development and single-host tests may omit the key. Replicas use the same configured key.
            _key = RandomNumberGenerator.GetBytes(HashSize);
            return;
        }

        try
        {
            _key = Convert.FromBase64String(value);
        }
        catch (FormatException)
        {
            throw new InvalidOperationException("Pagination:SigningKey must be a Base64-encoded key.");
        }

        if (_key.Length < HashSize)
            throw new InvalidOperationException("Pagination:SigningKey must contain at least 32 bytes.");
    }

    public string Encode(long corporationId, ListFilter filters, long upperIntakeSeq, PageKey after)
    {
        Span<byte> token = stackalloc byte[TokenSize];
        token[0] = FormatVersion;
        BinaryPrimitives.WriteInt64BigEndian(token[1..], corporationId);
        BinaryPrimitives.WriteInt64BigEndian(token[9..], upperIntakeSeq);
        BinaryPrimitives.WriteInt64BigEndian(token[17..], after.CreatedAtUtc.UtcTicks);
        BinaryPrimitives.WriteInt64BigEndian(token[25..], after.IntakeSeq);
        Fingerprint(filters).CopyTo(token[33..PayloadSize]);
        HMACSHA256.HashData(_key, token[..PayloadSize], token[PayloadSize..]);
        return WebEncoders.Base64UrlEncode(token.ToArray());
    }

    public bool TryDecode(string cursor, long corporationId, ListFilter filters, out long upperIntakeSeq, out PageKey? after)
    {
        upperIntakeSeq = 0;
        after = null;
        if (cursor.Length != (TokenSize * 8 + 5) / 6 ||
            cursor.Any(c => c is not (>= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_')))
            return false;

        byte[] decoded;
        try
        {
            decoded = WebEncoders.Base64UrlDecode(cursor);
        }
        catch (FormatException)
        {
            return false;
        }

        ReadOnlySpan<byte> token = decoded;
        if (token.Length != TokenSize)
            return false;

        Span<byte> signature = stackalloc byte[HashSize];
        HMACSHA256.HashData(_key, token[..PayloadSize], signature);
        if (!CryptographicOperations.FixedTimeEquals(signature, token[PayloadSize..]) ||
            cursor != WebEncoders.Base64UrlEncode(decoded) ||
            token[0] != FormatVersion ||
            BinaryPrimitives.ReadInt64BigEndian(token[1..]) != corporationId ||
            !CryptographicOperations.FixedTimeEquals(Fingerprint(filters), token[33..PayloadSize]))
            return false;

        long upper = BinaryPrimitives.ReadInt64BigEndian(token[9..]);
        long ticks = BinaryPrimitives.ReadInt64BigEndian(token[17..]);
        long lastSeq = BinaryPrimitives.ReadInt64BigEndian(token[25..]);
        if (lastSeq <= 0 || lastSeq > upper || ticks < 0 || ticks > DateTimeOffset.MaxValue.UtcTicks)
            return false;

        upperIntakeSeq = upper;
        after = new(new DateTimeOffset(ticks, TimeSpan.Zero), lastSeq);
        return true;
    }

    private static byte[] Fingerprint(ListFilter filters) =>
        SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(filters));
}
