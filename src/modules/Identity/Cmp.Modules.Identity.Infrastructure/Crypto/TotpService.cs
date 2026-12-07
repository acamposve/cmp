using System.Security.Cryptography;
using System.Text;
using Cmp.Modules.Identity.Application;

namespace Cmp.Modules.Identity.Infrastructure;

/// <summary>
/// TOTP RFC 6238 (Doc 04 §6.4): HMAC-SHA1, 6 dígitos, paso de 30 s, ventana de
/// tolerancia ±1 paso. Semilla aleatoria de 20 bytes codificada Base32.
/// </summary>
public sealed class TotpService : ITotpService
{
    private const int StepSeconds = 30;
    private const int Digits = 6;
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public string GenerateSecret()
    {
        var bytes = RandomNumberGenerator.GetBytes(20);
        return Base32Encode(bytes);
    }

    public bool Verify(string secretBase32, string code, DateTimeOffset nowUtc)
    {
        if (string.IsNullOrWhiteSpace(secretBase32) || code is null || code.Length != Digits || !code.All(char.IsDigit))
        {
            return false;
        }

        var secret = Base32Decode(secretBase32);
        var step = nowUtc.ToUnixTimeSeconds() / StepSeconds;

        // Ventana de tolerancia ±1 paso (RFC 6238 §5.2).
        return Enumerable.Range(-1, 3).Any(offset => Compute(secret, step + offset) == code);
    }

    private static string Compute(byte[] secret, long step)
    {
        Span<byte> counter = stackalloc byte[8];
        var value = (ulong)step;
        for (var i = 7; i >= 0; i--)
        {
            counter[i] = (byte)(value & 0xFF);
            value >>= 8;
        }

        // HMAC-SHA1 es el algoritmo OBLIGATORIO de RFC 6238 (compatibilidad con
        // todas las apps autenticadoras); no es una debilidad en este contexto.
#pragma warning disable CA5350 // HMAC-SHA1: algoritmo obligatorio de RFC 6238 para TOTP.
        using var hmac = new HMACSHA1(secret);
#pragma warning restore CA5350
        var hash = hmac.ComputeHash(counter.ToArray());
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24)
                     | ((hash[offset + 1] & 0xFF) << 16)
                     | ((hash[offset + 2] & 0xFF) << 8)
                     | (hash[offset + 3] & 0xFF);

        return (binary % 1_000_000).ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(Digits, '0');
    }

    private static string Base32Encode(ReadOnlySpan<byte> data)
    {
        var sb = new StringBuilder();
        var current = 0;
        var bitCount = 0;
        foreach (var b in data)
        {
            current = (current << 8) | b;
            bitCount += 8;
            while (bitCount >= 5)
            {
                sb.Append(Base32Alphabet[(current >> (bitCount - 5)) & 31]);
                bitCount -= 5;
            }
        }

        return sb.ToString();
    }

    private static byte[] Base32Decode(string input)
    {
        var bits = 0;
        var current = 0;
        var output = new List<byte>();
        foreach (var c in input.ToUpperInvariant())
        {
            var index = Base32Alphabet.IndexOf(c);
            if (index < 0)
            {
                throw new FormatException("La semilla TOTP no es Base32 válida.");
            }

            current = (current << 5) | index;
            bits += 5;
            if (bits >= 8)
            {
                output.Add((byte)((current >> (bits - 8)) & 0xFF));
                bits -= 8;
            }
        }

        return [.. output];
    }
}
