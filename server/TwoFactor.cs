using System.Security.Cryptography;

static class TwoFactor
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static string GenerateSecret(int byteLength = 20)
    {
        var bytes = RandomNumberGenerator.GetBytes(byteLength);
        return ToBase32(bytes);
    }

    public static string BuildOtpAuthUri(string login, string secret, string issuer = "CRM")
    {
        string label = Uri.EscapeDataString($"{issuer}:{login}");
        string iss = Uri.EscapeDataString(issuer);
        return $"otpauth://totp/{label}?secret={secret}&issuer={iss}&digits=6&period=30";
    }

    public static bool VerifyCode(string? secret, string? code, DateTimeOffset? now = null)
    {
        if (string.IsNullOrWhiteSpace(secret) || string.IsNullOrWhiteSpace(code))
            return false;

        string normalized = code.Trim().Replace(" ", "");
        if (normalized.Length != 6 || !normalized.All(char.IsAsciiDigit))
            return false;

        byte[] key = FromBase32(secret);
        if (key.Length == 0)
            return false;

        long step = (now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds() / 30;
        for (long offset = -1; offset <= 1; offset++)
        {
            if (ComputeTotp(key, step + offset) == normalized)
                return true;
        }
        return false;
    }

    private static string ComputeTotp(byte[] key, long counter)
    {
        Span<byte> counterBytes = stackalloc byte[8];
        for (int i = 7; i >= 0; i--)
        {
            counterBytes[i] = (byte)(counter & 0xff);
            counter >>= 8;
        }

        using var hmac = new HMACSHA1(key);
        byte[] hash = hmac.ComputeHash(counterBytes.ToArray());
        int offset = hash[^1] & 0x0f;
        int binary = ((hash[offset] & 0x7f) << 24)
                   | ((hash[offset + 1] & 0xff) << 16)
                   | ((hash[offset + 2] & 0xff) << 8)
                   | (hash[offset + 3] & 0xff);
        int otp = binary % 1_000_000;
        return otp.ToString("D6");
    }

    private static string ToBase32(byte[] data)
    {
        var chars = new List<char>((data.Length * 8 + 4) / 5);
        int buffer = 0, bitsLeft = 0;
        foreach (byte b in data)
        {
            buffer = (buffer << 8) | b;
            bitsLeft += 8;
            while (bitsLeft >= 5)
            {
                chars.Add(Alphabet[(buffer >> (bitsLeft - 5)) & 0x1f]);
                bitsLeft -= 5;
            }
        }
        if (bitsLeft > 0)
            chars.Add(Alphabet[(buffer << (5 - bitsLeft)) & 0x1f]);
        return new string(chars.ToArray());
    }

    private static byte[] FromBase32(string input)
    {
        var bytes = new List<byte>();
        int buffer = 0, bitsLeft = 0;
        foreach (char c in input.Trim().ToUpperInvariant())
        {
            if (c == '=' || char.IsWhiteSpace(c)) continue;
            int val = Alphabet.IndexOf(c);
            if (val < 0) return Array.Empty<byte>();
            buffer = (buffer << 5) | val;
            bitsLeft += 5;
            if (bitsLeft >= 8)
            {
                bytes.Add((byte)((buffer >> (bitsLeft - 8)) & 0xff));
                bitsLeft -= 8;
            }
        }
        return bytes.ToArray();
    }
}
