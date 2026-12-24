using System.Security.Cryptography;

namespace Cmp.IntegrationTests;

/// <summary>
/// W4-T7b: generador TOTP RFC 6238 de prueba (HMAC-SHA1, 6 dígitos, paso 30 s),
/// independiente de la implementación del host: simula la app autenticadora
/// del usuario a partir de la semilla Base32 mostrada en el QR.
/// </summary>
internal static class TestTotp
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static string Code(string secretBase32, DateTimeOffset nowUtc)
    {
        var counter = nowUtc.ToUnixTimeSeconds() / 30;
        Span<byte> message = stackalloc byte[8];
        for (var i = 7; i >= 0; i--)
        {
            message[i] = (byte)(counter & 0xFF);
            counter >>= 8;
        }

#pragma warning disable CA5350 // HMAC-SHA1: algoritmo obligatorio de RFC 6238 para TOTP.
        var hash = HMACSHA1.HashData(Decode(secretBase32), message);
#pragma warning restore CA5350
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (binary % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static byte[] Decode(string input)
    {
        var output = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in input.TrimEnd('=').ToUpperInvariant())
        {
            buffer = (buffer << 5) | Alphabet.IndexOf(c, StringComparison.Ordinal);
            bits += 5;
            if (bits >= 8)
            {
                output.Add((byte)((buffer >> (bits - 8)) & 0xFF));
                bits -= 8;
            }
        }

        return [.. output];
    }
}
