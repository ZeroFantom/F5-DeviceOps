namespace F5.Shared;
public record InstalledComponent(string Key,string State,string? Version,string? Available,string? Activity,string? Evidence);
public record InstalledGame(string Name,string Launcher,string? Drive=null);
public record PcSoftware(DateTimeOffset At,InstalledComponent[] Components,InstalledGame[] Games,string[] Notes,InstalledComponent[]? Launchers=null,InstalledComponent[]? AdditionalLaunchers=null,AntiCheatObservation[]? AntiCheats=null);
public record LiveProcess(int Pid,string Name,string StartedUtcTicks,long MemoryBytes,bool CanClose);
public record ProcessClose(string RequestId,int Pid,string StartedUtcTicks);
public record ProcessLease(string Id,ProcessClose? Close);
public record ProcessReport(string LeaseId,LiveProcess[] Processes,string? RequestId=null,string? Result=null);
public record LeaseRequest(string LeaseId);
public record CloseRequest(string LeaseId,int Pid,string StartedUtcTicks);

public record AntiCheatObservation(string Key,string State);
public static class AntiCheatCatalog {
    public const int Count=7;
    public static bool IsKnownKey(string? key)=>key is "vanguard-service" or "vanguard-driver" or "eac-legacy" or "eac-eos" or "battleye-service" or "battleye-driver" or "ea-javelin-service";
    public static bool IsKnownState(string? state)=>state is "registered" or "not-detected" or "unknown";
    public static string Name(string key)=>key switch {
        "vanguard-service"=>"Riot Vanguard · служба",
        "vanguard-driver"=>"Riot Vanguard · драйвер",
        "eac-legacy"=>"Easy Anti-Cheat",
        "eac-eos"=>"Easy Anti-Cheat EOS",
        "battleye-service"=>"BattlEye · служба",
        "battleye-driver"=>"BattlEye · драйвер",
        "ea-javelin-service"=>"EA Javelin · служба",
        _=>"Неизвестный компонент защиты"
    };
    public static string Label(string state)=>state switch {
        "registered"=>"Запись регистрации обнаружена",
        "not-detected"=>"Известная запись не обнаружена",
        _=>"Не удалось проверить регистрацию"
    };
}
