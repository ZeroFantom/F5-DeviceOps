using System.Text.RegularExpressions;

namespace F5.Shared;

/// <summary>Указывает источник пакета или описывает уже переданный файл размером и контрольной суммой.</summary>
public record PackageRequest(string Url, string? Sha256 = null, long? Size = null)
{
    /// <summary>Проверяет, что пакет лаунчера передаётся локально, имеет контрольную сумму и допустимый размер.</summary>
    public bool IsLauncherPackage(string kind) =>
        LauncherWorkflow.FromKind(kind) != null && Url == "" && CentralAssets.HashValid(Sha256) &&
        Size is> 0 and <= CentralAssets.MaxPackage;
}

/// <summary>Селектор кнопки установщика по заголовку окна, подписи и идентификатору автоматизации.</summary>
public record RecordedStep(string Window, string Name, string AutomationId);

/// <summary>Последовательность шагов для конкретной операции и проверенного файла установщика.</summary>
public record RecordedScenario(int Schema, string Kind, string Sha256, RecordedStep[] Steps);

/// <summary>Общие ограничения на расположение установщиков и допустимые шаги их интерфейса.</summary>
public static class CentralAssets
{
    /// <summary>Предельный размер одного пакета в байтах.</summary>
    public const long MaxPackage = 2L * 1024 * 1024 * 1024;

    /// <summary>Проверяет формат SHA-256 в виде 64 шестнадцатеричных цифр.</summary>
    public static bool HashValid(string? s) => s is { Length: 64 } && s.All(Uri.IsHexDigit);

    /// <summary>Определяет, поддерживает ли операция обновление из централизованного пакета.</summary>
    public static bool KindValid(string? kind) =>
        kind is "update-ghub" or "update-nvidia-app" or "update-nvidia-driver" or "update-steam" ||
        LauncherWorkflow.FromKind(kind) != null;

    /// <summary>Сопоставляет вид обновления с HTTPS-адресом издателя, включая хост, путь и формат имени файла.</summary>
    public static bool AllowedUrl(string kind, Uri? u)
    {
        if (u == null || !u.IsAbsoluteUri || u.Scheme != "https" || !u.IsDefaultPort || u.UserInfo.Length != 0 ||
            u.Fragment.Length != 0 || u.Query.Length != 0)
            return false;
        if (LauncherWorkflow.FromKind(kind) != null)
            return false;
        if (kind == "update-steam")
            return u.IdnHost == "cdn.fastly.steamstatic.com" && u.AbsolutePath == "/client/installer/SteamSetup.exe";
        if (kind == "update-ghub")
            return (u.IdnHost is "download01.logi.com" or "download02.logi.com") &&
                u.AbsolutePath == "/web/ftp/pub/techsupport/gaming/lghub_installer.exe";
        if (u.IdnHost is not ("us.download.nvidia.com" or "international.download.nvidia.com" or "download.nvidia.com"))
            return false;
        return kind switch
        {
            "update-nvidia-driver" =>
                Regex.IsMatch(u.AbsolutePath,
                @"^/Windows/(\d{3}\.\d{2})/\1-desktop-(?:win10-win11|win10|win11)-64bit-(?:international|english)-dch-whql\.exe$", RegexOptions.IgnoreCase),
            "update-nvidia-app" =>
                Regex.IsMatch(u.AbsolutePath, @"^/(?:[A-Za-z0-9_.-]+/)*NVIDIA[_-]app[A-Za-z0-9_.-]*\.exe$",
                RegexOptions.IgnoreCase) && !Regex.IsMatch(u.AbsolutePath, @"arm64|aarch64|arm[_-]", RegexOptions.IgnoreCase),
            _ => false
        };
    }

    /// <summary>Проверяет длину и отсутствие управляющих символов в подписи элемента интерфейса.</summary>
    static bool Safe(string? s, int max, bool empty = false) => s != null && s.Length <= max && (empty ||
        !string.IsNullOrWhiteSpace(s)) && !s.Any(char.IsControl);

    /// <summary>Отсекает действия перезагрузки, удаления и сброса настроек при установке.</summary>
    static bool Forbidden(string s) => new[]
    {
        "restart",
        "reboot",
        "перезагруз",
        "uninstall",
        "удалить",
        "remove",
        "clean install",
        "чистая установка",
        "reset",
        "сброс"
    }.Any(x => s.Contains(x, StringComparison.OrdinalIgnoreCase));

    /// <summary>Сверяет заголовок окна со списком допустимых заголовков установщика нужного продукта.</summary>
    public static bool AllowedTitle(string kind, string title)
    {
        if (LauncherWorkflow.FromKind(kind)is { } launcher)
            return launcher.InstallerTitles.Contains(title, StringComparer.OrdinalIgnoreCase);
        string[] names = kind switch
        {
            "update-steam" => ["Steam Setup", "Steam Installer", "Установка Steam", "Программа установки Steam"],
            "update-ghub" => ["Logitech G HUB", "Logitech G HUB Installer", "G HUB", "G HUB Installer"],
            "update-nvidia-app" => ["NVIDIA App", "NVIDIA app Installer", "NVIDIA Installer", "Программа установки NVIDIA"],
            _ => ["NVIDIA Display Driver", "NVIDIA Graphics Driver", "NVIDIA Installer", "Программа установки NVIDIA"]
        };
        return names.Contains(title, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Исключает переходы к учётным записям, библиотеке, запуску игры и удалению данных.</summary>
    static bool LauncherForbidden(string s) => new[]
    {
        "sign in",
        "log in",
        "login",
        "password",
        "account",
        "войти",
        "пароль",
        "аккаунт",
        "play",
        "играть",
        "launch game",
        "launch now",
        "запустить игру",
        "install game",
        "update game",
        "библиотек",
        "library",
        "delete",
        "удален",
        "remove",
        "reset",
        "clean",
        "очист"
    }.Any(x => s.Contains(x, StringComparison.OrdinalIgnoreCase));

    /// <summary>Разрешает только известные подписи кнопок установки и завершения мастера лаунчера.</summary>
    static bool LauncherInstallButton(string s) => new[]
    {
        "Next",
        "Install",
        "Repair",
        "Finish",
        "Close",
        "Done",
        "OK",
        "I Agree",
        "Accept",
        "Далее",
        "Установить",
        "Восстановить",
        "Готово",
        "Закрыть",
        "ОК",
        "Принимаю",
        "Принять"
    }.Contains(s.Trim(), StringComparer.OrdinalIgnoreCase);

    /// <summary>Отклоняет неподдерживаемую схему, некорректный хеш или недопустимый селектор до исполнения сценария.</summary>
    public static void ValidateScenario(RecordedScenario s)
    {
        if (s.Schema != 1 || !KindValid(s.Kind) || !HashValid(s.Sha256) || s.Steps is not { Length: >= 1 and <= 40 })
            throw new InvalidDataException("Invalid scenario format");
        foreach (var x in s.Steps)
            if (x == null || !Safe(x.Window, 160) || !AllowedTitle(s.Kind, x.Window) || !Safe(x.Name, 160) ||
                !Safe(x.AutomationId, 256, true) || Forbidden(x.Name) || Forbidden(x.AutomationId) ||
                LauncherWorkflow.FromKind(s.Kind) != null && (!LauncherInstallButton(x.Name) || LauncherForbidden(x.Name) ||
                LauncherForbidden(x.AutomationId)))
                throw new InvalidDataException("Invalid or disallowed button selector");
    }
}
