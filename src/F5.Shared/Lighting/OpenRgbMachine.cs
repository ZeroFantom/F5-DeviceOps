using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Security.Cryptography;

namespace F5.Shared;

// Fixed, versioned station installation. The local service is the only writer.
// A station job can only carry a colour. No URLs, executable paths or arguments.
public static class OpenRgbMachine {
    public const string Command=CommandId.RgbOpenrgbPc;
    public const string Board=CommandId.RgbOpenrgbBoard;
    public const string Ram=CommandId.RgbOpenrgbDram,Both=CommandId.RgbOpenrgbBoth;
    public static bool RequiresRam(string? kind)=>kind is Ram or Both;
    public static bool PcType(int type)=>type is 0 or 1 or 2 or 3 or 4 or 14 or 15;
    public static bool ColorJob(string? kind)=>kind is Command or Board or Ram or Both;
    public static bool PcWritten(string? kind,string summary)=>kind is Board or Both||kind==Command&&summary.StartsWith("OpenRGB · ПК",StringComparison.Ordinal);
    public static bool RamWritten(string? kind,string summary)=>RequiresRam(kind)||
        kind==CommandId.RgbPc&&summary.StartsWith("OpenRGB · MB и DRAM ·",StringComparison.Ordinal)||
        kind==Command&&(summary.StartsWith("OpenRGB · ПК и DRAM ·",StringComparison.Ordinal)||summary.StartsWith("OpenRGB · DRAM ·",StringComparison.Ordinal));
    public const string ExeHash="E26AE71162795A8ABCFB90C05C1572A00BA06CA63B886ACA57392A0138963B1E";
    public static string Root=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-RGB");
    public static string Folder=>Path.Combine(Root,"OpenRGB-1.1-x64");
    public static string Exe=>Path.Combine(Folder,"OpenRGB.exe");
    public static string PausedFile=>Path.Combine(Root,"rgb-stopped-msi.json");
    public static string StatusFile=>Path.Combine(Root,"package-state.txt");
    // Installers and firmware updaters may run from within MSI Center itself.
    // Block the handoff instead of interrupting them, even for nested helpers.
    static readonly string[] MaintenanceMarkers=[
        "setup","install","unins","msiexec","update","upgrade","patch","hotfix","repair","rollback",
        "maintenance","bootstrap","deploy","redist","firmware","flash","squirrel","обновлен","установщ"
    ];
    public static bool IsMsiMaintenance(string path)=>MaintenanceMarkers.Any(marker=>
        path.Contains(marker,StringComparison.OrdinalIgnoreCase));
    public static bool Installed(){
        try{
            LauncherWorkflow.RequireOrdinaryFile(Exe);
            using var file=File.OpenRead(Exe);
            return Convert.ToHexString(SHA256.HashData(file))==ExeHash;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException){return false;}
    }
    public static string Status(){
        try{
            if(new FileInfo(StatusFile) is {Exists:true,Length:<=64}){
                var value=File.ReadAllText(StatusFile);
                if(value is "ready" or "reboot" or "driver" or "failed")return value;
            }
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        return "preparing";
    }
    public static bool Valid(PcLightingReport? report)=>report==null||
        report.Mode is "msi" or "openrgb"&&report.Package is "ready" or "reboot" or "driver" or "failed" or "preparing";
    public static bool IsSwitch(LocalAgentRequest r)=>r.Path is "msi" or "openrgb" or "prepare"&&
        r==new LocalAgentRequest("","","RGB",r.Path,null);

}
public record PcLightingReport(string Mode,string Package);
