using System.Security.Cryptography;
using System.Text;
using Dms.Core;
using Konscious.Security.Cryptography;

namespace Dms.Services;

public static class Passwords
{
    // معاملات OWASP لخوارزمية Argon2id: ذاكرة 19 ميغابايت، دورتان، مسار واحد
    const int Memory = 19456, Iterations = 2, Lanes = 1, SaltLen = 16, HashLen = 32;

    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltLen);
        return $"$argon2id$v=19$m={Memory},t={Iterations},p={Lanes}${Convert.ToBase64String(salt)}${Convert.ToBase64String(Compute(password, salt, Memory, Iterations, Lanes))}";
    }

    public static bool Verify(string password, string encoded)
    {
        var p = encoded.Split('$');
        if (p.Length != 6 || p[1] != "argon2id") return false;
        var o = p[3].Split(',').Select(x => int.Parse(x[2..])).ToArray();
        return CryptographicOperations.FixedTimeEquals(Compute(password, Convert.FromBase64String(p[4]), o[0], o[1], o[2]), Convert.FromBase64String(p[5]));
    }

    static byte[] Compute(string password, byte[] salt, int m, int t, int lanes)
    {
        using var a = new Argon2id(Encoding.UTF8.GetBytes(password)) { Salt = salt, MemorySize = m, Iterations = t, DegreeOfParallelism = lanes };
        return a.GetBytes(HashLen);
    }

    public static void CheckPolicy(string? password, string username)
    {
        if (password is null || password.Length < 10) throw AppException.Invalid("كلمة المرور يجب ألا تقل عن 10 أحرف");
        if (password.Length > 128) throw AppException.Invalid("كلمة المرور طويلة جداً");
        if (!password.Any(char.IsLetter) || !password.Any(char.IsDigit)) throw AppException.Invalid("كلمة المرور يجب أن تحتوي على أحرف وأرقام");
        if (password.Distinct().Count() < 5) throw AppException.Invalid("كلمة المرور بسيطة جداً");
        if (ArabicText.Normalize(password).Contains(ArabicText.Normalize(username))) throw AppException.Invalid("كلمة المرور يجب ألا تحتوي على اسم القسم");
    }

    /// <summary>كلمة مرور عشوائية سهلة الإملاء (بلا أحرف متشابهة).</summary>
    public static string Generate()
    {
        const string letters = "abcdefghjkmnpqrstuvwxyz", digits = "23456789";
        string Part(string set, int n) => RandomNumberGenerator.GetString(set, n);
        return $"{Part(letters, 4)}-{Part(digits, 4)}-{Part(letters, 4)}";
    }
}

public static class Tokens
{
    public static string New() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
