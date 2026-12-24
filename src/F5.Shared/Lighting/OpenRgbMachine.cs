using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Security.Cryptography;

namespace F5.Shared;

// Fixed, versioned station installation. The local service is the only writer.
// A station job can only carry a colour. No URLs, executable paths or arguments.
/// <summary>Определяет проверенную установку OpenRGB и правила выбора зон подсветки системного блока.</summary>
public static class OpenRgbMachine {
    /// <summary>Идентификатор общей команды изменения цвета через OpenRGB.</summary>
    public const string Command=CommandId.RgbOpenrgbPc;
    /// <summary>Идентификатор команды для материнской платы.</summary>
    public const string Board=CommandId.RgbOpenrgbBoard;
    /// <summary>Идентификаторы команд для памяти и одновременной настройки платы и памяти.</summary>
    public const string Ram=CommandId.RgbOpenrgbDram,Both=CommandId.RgbOpenrgbBoth;
    /// <summary>Проверяет, необходимо ли для выполнения команды управлять подсветкой памяти.</summary>
    public static bool RequiresRam(string? kind)=>kind is Ram or Both;
    /// <summary>Определяет типы устройств OpenRGB, допустимые для управления подсветкой системного блока.</summary>
    public static bool PcType(int type)=>type is 0 or 1 or 2 or 3 or 4 or 14 or 15;
    /// <summary>Распознаёт команду изменения цвета одной или нескольких зон ПК через OpenRGB.</summary>
    public static bool ColorJob(string? kind)=>kind is Command or Board or Ram or Both;
    /// <summary>По идентификатору и итогу команды определяет, обновлять ли сохранённый цвет платы.</summary>
    public static bool PcWritten(string? kind,string summary)=>kind is Board or Both||kind==Command&&summary.StartsWith("OpenRGB · ПК",StringComparison.Ordinal);
    /// <summary>Определяет, относится ли результат операции к оперативной памяти, включая автоматический переход на OpenRGB.</summary>
    public static bool RamWritten(string? kind,string summary)=>RequiresRam(kind)||
        kind==CommandId.RgbPc&&summary.StartsWith("OpenRGB · MB и DRAM ·",StringComparison.Ordinal)||
        kind==Command&&(summary.StartsWith("OpenRGB · ПК и DRAM ·",StringComparison.Ordinal)||summary.StartsWith("OpenRGB · DRAM ·",StringComparison.Ordinal));
    /// <summary>Ожидаемый SHA-256 исполняемого файла закреплённой версии OpenRGB.</summary>
    public const string ExeHash="E26AE71162795A8ABCFB90C05C1572A00BA06CA63B886ACA57392A0138963B1E";
    /// <summary>Корневой каталог компонентов подсветки, устанавливаемых службой на станции.</summary>
    public static string Root=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-RGB");
    /// <summary>Каталог выбранной версии OpenRGB для Windows x64.</summary>
    public static string Folder=>Path.Combine(Root,"OpenRGB-1.1-x64");
    /// <summary>Абсолютный путь к исполняемому файлу управляемой установки.</summary>
    public static string Exe=>Path.Combine(Folder,"OpenRGB.exe");
    /// <summary>Путь к записи о компонентах MSI, остановленных при передаче управления.</summary>
    public static string PausedFile=>Path.Combine(Root,"rgb-stopped-msi.json");
    /// <summary>Путь к файлу состояния подготовки пакета подсветки.</summary>
    public static string StatusFile=>Path.Combine(Root,"package-state.txt");
    // Installers and firmware updaters may run from within MSI Center itself.
    // Block the handoff instead of interrupting them, even for nested helpers.
    static readonly string[] MaintenanceMarkers=[
        "setup","install","unins","msiexec","update","upgrade","patch","hotfix","repair","rollback",
        "maintenance","bootstrap","deploy","redist","firmware","flash","squirrel","обновлен","установщ"
    ];
    /// <summary>Выявляет установку, обслуживание или обновление MSI по признакам в пути к процессу.</summary>
    public static bool IsMsiMaintenance(string path)=>MaintenanceMarkers.Any(marker=>
        path.Contains(marker,StringComparison.OrdinalIgnoreCase));
    /// <summary>Проверяет обычный файл OpenRGB и совпадение его контрольной суммы с ожидаемой.</summary>
    public static bool Installed(){
        try{
            LauncherWorkflow.RequireOrdinaryFile(Exe);
            using var file=File.OpenRead(Exe);
            return Convert.ToHexString(SHA256.HashData(file))==ExeHash;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException){return false;}
    }
    /// <summary>Читает известное состояние пакета или сообщает о подготовке при отсутствии достоверных данных.</summary>
    public static string Status(){
        try{
            if(new FileInfo(StatusFile) is {Exists:true,Length:<=64}){
                var value=File.ReadAllText(StatusFile);
                if(value is "ready" or "reboot" or "driver" or "failed")return value;
            }
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        return "preparing";
    }
    /// <summary>Проверяет сочетание режима контроллера и состояния пакета в отчёте станции.</summary>
    public static bool Valid(PcLightingReport? report)=>report==null||
        report.Mode is "msi" or "openrgb"&&report.Package is "ready" or "reboot" or "driver" or "failed" or "preparing";
    /// <summary>Распознаёт локальную команду переключения контроллера или подготовки пакета без дополнительных данных.</summary>
    public static bool IsSwitch(LocalAgentRequest r)=>r.Path is "msi" or "openrgb" or "prepare"&&
        r==new LocalAgentRequest("","","RGB",r.Path,null);

}
/// <summary>Выбранный контроллер подсветки ПК и состояние установки пакета OpenRGB.</summary>
public record PcLightingReport(string Mode,string Package);
