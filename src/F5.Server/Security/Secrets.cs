using System.Security.Cryptography;
using System.Text;

/// <summary>Сравнение предъявленных токенов по отпечатку без хранения исходного значения.</summary>
internal static class Secrets
{
    /// <summary>Вычисляет отпечаток токена в формате хранилища.</summary>
    public static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));

    /// <summary>Сравнивает отпечатки за время, независимое от их содержимого.</summary>
    public static bool Match(string supplied, string expected) => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(supplied)), Encoding.ASCII.GetBytes(expected));
}
