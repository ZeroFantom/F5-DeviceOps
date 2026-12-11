using System.Diagnostics;
using System.Security.Principal;
using F5.Shared;
namespace F5.AgentInternal;

// Steam's own launcher. No keyboard injection, arbitrary command strings or RCON.
internal static class GuestSteamLan {
    internal static string[]? JoinArgs(GuestLanJoin? join){
        if(join==null||join.Game!="cs2"||!GuestLanGames.PrivateIPv4(join.Address)||!GuestLanGames.Valid(join.Game,join.Port))return null;
        return ["-applaunch","730","+connect",join.Address+":"+join.Port];
    }
    internal static string[]? HostArgs(GuestGamePreset preset,int port){
        if(!GuestGamePresets.Valid("cs2",preset)||!GuestLanGames.Valid("cs2",port))return null;
        var c=preset.Cs2!;var mode=GuestGamePresets.Cs2Mode(c);
        var args=new List<string>{"-applaunch","730","-console","-port",port.ToString(System.Globalization.CultureInfo.InvariantCulture),"+game_type",mode[0],"+game_mode",mode[1],"+sv_lan","1","+map",c.Maps[0]};
        // Best effort startup commands. Game mode configuration may override values on map load.
        foreach(var command in GuestGamePresets.Cs2Settings(c)){
            var parts=command.Split(' ',2);args.Add("+"+parts[0]);if(parts.Length==2)args.Add(parts[1]);
        }
        return args.ToArray();
    }
    internal static GuestActionResult Join(GuestLanJoin? join,Func<bool> allowed)=>Launch(JoinArgs(join),allowed);
    internal static GuestActionResult Host(GuestGamePreset preset,int port,Func<bool> allowed)=>Launch(HostArgs(preset,port),allowed);
    static GuestActionResult Launch(string[]? args,Func<bool> allowed){
        if(args==null||!allowed()||!OperatingSystem.IsWindows())return new(false,"Действие недоступно.");
        try{
            using var identity=WindowsIdentity.GetCurrent();if(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)||!Automation.Program.DesktopReady())return new(false,"Нужен обычный разблокированный сеанс Windows.");
            using var self=Process.GetCurrentProcess();int session=self.SessionId;
            bool Running(string name){var all=Process.GetProcessesByName(name);try{return all.Any(p=>p.SessionId==session);}finally{foreach(var p in all)p.Dispose();}}
            if(Running("cs2"))return new(false,"CS2 уже открыта. Не перезапускаем игру: используйте готовую команду в консоли.");
            var steam=Process.GetProcessesByName("steam");
            string? executable=null;
            try{var paths=steam.Where(p=>p.SessionId==session).Select(p=>p.MainModule?.FileName).Where(p=>p!=null&&Path.GetFileName(p).Equals("steam.exe",StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();if(paths.Length==1)executable=paths[0];}finally{foreach(var p in steam)p.Dispose();}
            if(executable==null||!File.Exists(executable))return new(false,"Сначала откройте Steam и войдите в свой аккаунт.");
            var roots=new[]{Path.GetDirectoryName(executable)!,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"Steam"),@"C:\SteamLibrary",@"D:\SteamLibrary",@"C:\Steam",@"D:\Steam",@"D:\Games\Steam",@"D:\Games"};
            if(!roots.Any(root=>File.Exists(Path.Combine(root,"steamapps","appmanifest_730.acf"))&&File.Exists(Path.Combine(root,"steamapps","common","Counter-Strike Global Offensive","game","bin","win64","cs2.exe"))))return new(false,"Установка CS2 не подтверждена в стандартных папках Steam.");
            if(!allowed()||Running("cs2"))return new(false,"Состояние изменилось. Запуск отменён.");
            var start=new ProcessStartInfo(executable){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(executable)!};foreach(var arg in args)start.ArgumentList.Add(arg);
            using var process=Process.Start(start);if(process==null)return new(false,"Запуск не подтверждён.");
            return new(true,"Запрос передан Steam. Проверьте запуск и подключение в игре; результат не подтверждён.");
        }catch{return new(false,"Не удалось передать запрос Steam. Используйте консоль игры.");}
    }
    internal static void SelfTest(){
        var args=JoinArgs(new("cs2","192.168.1.20",27015));
        if(args==null||!args.SequenceEqual(new[]{"-applaunch","730","+connect","192.168.1.20:27015"})||JoinArgs(new("cs2","192.168.1.20;quit",27015))!=null||JoinArgs(new("minecraft","192.168.1.20",25565))!=null||JoinArgs(new("cs2","8.8.8.8",27015))!=null||HostArgs(GuestGamePresets.Default("minecraft"),27015)!=null||HostArgs(GuestGamePresets.Default("cs2"),27015)==null)throw new InvalidOperationException("Steam LAN launch contract failed");
        var host=HostArgs(GuestGamePresets.Default("cs2"),27015)!;
        if(Array.IndexOf(host,"+mp_maxrounds")<=Array.IndexOf(host,"+map")||!host.Contains("+mp_startmoney")||!host.Contains("+bot_quota")||!host.Contains("+mp_free_armor"))throw new InvalidOperationException("CS2 startup settings missing");
        Console.WriteLine("PASS: fixed Steam app 730 launch arguments, private endpoints and validated host preset");
    }
}
