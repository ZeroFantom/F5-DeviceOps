using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;

namespace F5.Shared;

/// <summary>Exact Chrome for Testing releases approved for Windows x64. No remote manifest controls installed binaries.</summary>
public static class BrowserAutomation
{
    /// <summary>Проверка запуска Chrome и совместимости с ChromeDriver.</summary>
    public const string Verify = CommandId.ChromeCheck;
    /// <summary>Проверка доступности Steam в браузере.</summary>
    public const string Steam = CommandId.ChromeCheckSteam;
    /// <summary>Проверка веб-интерфейса Discord в Chrome.</summary>
    public const string Discord = CommandId.ChromeCheckDiscord;
    /// <summary>Проверка доступности YouTube в Chrome.</summary>
    public const string YouTube = CommandId.ChromeCheckYoutube;

    /// <summary>Распознаёт поддерживаемые проверки Chrome и целевых веб-сервисов.</summary>
    public static bool Command(string? kind) => kind is Verify or Steam or Discord or YouTube;

    /// <summary>Путь к системному экземпляру Chrome в каталоге установленных программ.</summary>
    public static string Chrome =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Google", "Chrome", "Application",
        "chrome.exe");

    /// <summary>Базовый каталог изолированных версий ChromeDriver на станции.</summary>
    public static string Root =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "F5", "BrowserPilot");

    /// <summary>Закреплённая версия ChromeDriver с отдельными контрольными суммами архива и исполняемого файла.</summary>
    public sealed record Package(string Version, string Archive, string Executable)
    {
        /// <summary>Каталог только этой версии драйвера.</summary>
        public string Folder => Path.Combine(Root, "cft-" + Version);

        /// <summary>Официальный адрес архива ChromeDriver для Windows x64 выбранной версии.</summary>
        public string Url =>
            "https://storage.googleapis.com/chrome-for-testing-public/" + Version + "/win64/chromedriver-win64.zip";

        /// <summary>Проверяет размер и хеш уже установленного драйвера без его запуска.</summary>
        public bool Installed()
        {
            try
            {
                var file = Path.Combine(Folder, "chromedriver.exe");
                if (!File.Exists(file) || new FileInfo(file).Length > 48 * 1024 * 1024)
                    return false;
                using var driver = File.OpenRead(file);
                return Convert.ToHexStringLower(SHA256.HashData(driver)) == Executable;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>Проверяет архив и возвращает байты только ожидаемого файла драйвера после сверки контрольных сумм.</summary>
        public byte[] Read(byte[] data)
        {
            if (Convert.ToHexStringLower(SHA256.HashData(data)) != Archive)
                throw new InvalidDataException("Unexpected ChromeDriver archive");
            using var zip = new ZipArchive(new MemoryStream(data));
            var entry = zip.GetEntry("chromedriver-win64/chromedriver.exe");
            if (entry == null || entry.Length is <= 0 or > 48 * 1024 * 1024)
                throw new InvalidDataException("Unexpected ChromeDriver member");
            using var input = entry.Open();
            var exe = new byte[entry.Length];
            input.ReadExactly(exe);
            if (input.ReadByte() != -1 || Convert.ToHexStringLower(SHA256.HashData(exe)) != Executable)
                throw new InvalidDataException("Unexpected ChromeDriver digest");
            return exe;
        }
    }

    // Official stable win64 archives. Match MAJOR.MINOR.BUILD, never just the major version.
    static readonly Package[] Releases = [
        new("159.0.8154.112", "5fdd353de54a18eb904c0c5df5d98184e7db6725cc95bbfd1848cb2e6bf8c269",
            "113c88e1b093021b4d03018012167a25209538208fad69f9b5f8f42e9aef8a38"),
        new("158.0.8127.107", "5367ef533d22c7ea7ce0e1f57ca557e9d165286313afe8f3e8e84ebbdb91fde1",
            "755dd8b097fd38d98d943e1804e5d5e3335b96578bd0b085afd91478dfb11787"),
        new("157.0.8103.78", "1aef985d02c9118d0034c23bb627e380b05a46950f9e17bb060a4b171056f8f0",
            "e32106adb49b38ed290b89a9e5b039f48a1fb652c0bd94dd880b8d896ee0c966"),
        new("156.0.8078.80", "d9e6ac0f49ead56069e4809384e21e024baaa924b6c8bfe0e593506499c57364",
            "95ae04aebd7daf845dce58d42139f0acbf1a5172fd480db328ea70bdc6301790"),
        new("155.0.8059.84", "0e629a3ef7f2be8562b857253053ebb0f871f55240f80124cd31974380ad1f3a",
            "2d9a190089ec8546e955479b4ba6866eaea5d63e1afb050b5b97662f4dbad41b"),
        new("154.0.8037.92", "3f41a7d5d70cba88ce66bd39b47174f6f8662ca45530b41054d6e64da2e11516",
            "10396edca82a0e3e13a8e8cd97909d8d16fc5a23ca62ffd2b3cc7e3d99325994"),
        new("153.0.8010.52", "cadc8582e8f3166040654f19c9cbc396a948990980f38dbff16522993efdf4bf",
            "9c84ba87b198fa033399aa65b05f90e7fde3be63867fc3c063ee37eb9662dc2a"),
        new("152.0.7977.82", "c315f5671a36210c00024dbd3ba68500b2fe368350fa28aacdcd23772420a438",
            "e76096c16f1478d3d3a30fceafd172186ffe3aa00c77627275df28b21d0d165a"),
        new("151.0.7922.138", "31e264dfcc36435ae7f7a4711ce78caa5674f60ffa2c793b6b3e66378fabc32d",
            "8a12bb4448f463c39c8233b332e200d3c518eebf6f06e86d9c4d11ec1fc424f1"),
        new("150.0.7871.124", "efaad86697e9cae04aea24b8a49db49605e276f5b308c8ad903868977dcee793",
            "845d72ef988ec6649ec7802112c2988a1a84b4bbb38fdb93049b3d9c73489cd3"),
        new("149.0.7827.155", "f09112ec4d49e0509102724cbe5a4ba7b10f033f00bf73c90ad686a6d734d019",
            "ed9ebe872a91b4f58f5732350f507b5bd480210030912119e1de9a238c6121fd"),
    ];

    /// <summary>Ищет закреплённый драйвер по первым трём компонентам версии Chrome.</summary>
    public static Package? Match(Version v) => v.Build < 0 ? null : Releases.FirstOrDefault(x =>
        x.Version.StartsWith(v.ToString(3) + ".", StringComparison.Ordinal));
    static readonly object gate = new();
    static DateTime lastWrite;
    static Version? installed;

    /// <summary>Читает версию установленного браузера и обновляет кеш при смене времени записи файла.</summary>
    public static Version? VersionOnDisk()
    {
        lock (gate)
        {
            try
            {
                if (!File.Exists(Chrome))
                    return null;
                var stamp = File.GetLastWriteTimeUtc(Chrome);
                if (lastWrite == stamp && installed != null)
                    return installed;
                var info = FileVersionInfo.GetVersionInfo(Chrome);
                installed = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
                lastWrite = stamp;
                return installed;
            }
            catch (Exception e)when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                return null;
            }
        }
    }

    /// <summary>Пакет драйвера, совместимый с установленной сборкой Chrome, если он имеется в каталоге.</summary>
    public static Package? Current => VersionOnDisk()is { } v ? Match(v) : null;
}
