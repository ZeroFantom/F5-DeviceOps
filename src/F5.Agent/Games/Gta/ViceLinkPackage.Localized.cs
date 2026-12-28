using F5.Shared;
using System.Reflection;
using System.Security.Cryptography;

namespace F5.AgentInternal;

internal static partial class ViceLinkPackage
{
    // A separate cache keeps the unmodified client and its settings available for rollback.
    static readonly Lazy<(int Size, string Digest)> Localized = new(CheckEmbeddedClient);

    static Stream OpenClient() => typeof(ViceLinkPackage).Assembly.GetManifestResourceStream("F5.ViceLink.ru.dll")
        ?? throw new InvalidDataException("Отсутствует комплект русского меню Vice Link.");

    static (int Size, string Digest) CheckEmbeddedClient()
    {
        var digest = typeof(ViceLinkPackage).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .SingleOrDefault(attr => attr.Key == "F5.ViceLink.Sha256")?.Value?.ToUpperInvariant();
        using var stream = OpenClient();
        if (stream.Length is < 1 or > 64 * 1024 * 1024 || digest?.Length != 64 ||
            Convert.ToHexString(SHA256.HashData(stream)) != digest)
            throw new InvalidDataException("Не совпадает SHA-256 клиента с русским меню Vice Link.");
        return ((int)stream.Length, digest);
    }

    /// <summary>Проверяет встроенную сборку отдельно от оригинального архива, сервера и таблицы адресов.</summary>
    static (int Size, string Digest) Expected(string entry, int originalSize, string originalHash) =>
        ViceLinkEdition.Russian && entry == "mods/ViceLink.dll" ? Localized.Value : (originalSize, originalHash);
}
