using F5.Shared;
using Microsoft.Win32;
using System.Security.Cryptography;
using System.Text;

namespace F5.AgentInternal;

// Mirrors Task Manager for the interactive user's existing entries only.
// No executable, arguments, value names or filesystem paths are accepted from the network.
internal static class StartupInspection {
    const string Run=@"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Approved=@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    static string Section(string source)=>Approved+(source=="run"?"Run":"StartupFolder");
    internal static bool? Enabled(object? value)=>value switch{
        null=>true,
        byte[] {Length:12} b when b[1]==0&&b[2]==0&&b[3]==0=>b[0] switch{2=>true,3=>false,_=>null},
        _=>null
    };
    internal static byte[] State(bool enabled){
        var bytes=new byte[12];
        bytes[0]=(byte)(enabled?2:3);
        if(!enabled)BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(bytes,4);
        return bytes;
    }
    internal static void SelfTest(){
        if(MsiSettings.Inside(new(172,312),new(160,28))||!MsiSettings.Inside(new(172,312),new(1264,768))||
            MsiSettings.Inside(new(-1,20),new(1264,768))||MsiSettings.Inside(new(1264,20),new(1264,768)))
            throw new InvalidDataException("Mystic Light client coordinates");
        foreach(var zone in new[]{MaintenanceJobs.MsiBoard,MaintenanceJobs.MsiRam,MaintenanceJobs.MsiBoth}){
            var background=zone+"-bg";
            if(MaintenanceJobs.MsiBackground(zone)||!MaintenanceJobs.MsiBackground(background)||
                MaintenanceJobs.MsiZone(background)!=zone||!MaintenanceJobs.Valid(background,"#112233")||
                MaintenanceJobs.MsiColor(background+"-bg"))throw new InvalidDataException("MSI mode routing");
        }
        const string app="9426MICRO-STARINTERNATION.MSICenter_kzh8wxbdkxb8p!App";
        if(Enabled(State(true))!=true||Enabled(State(false))!=false||Enabled(null)!=true||
           Enabled(new byte[12])!=null||Enabled(new byte[]{3})!=null||Enabled("2")!=null||
           !LightingSetup.ValidAppId(app)||LightingSetup.ValidAppId(app+" /other")||
           !MaintenanceJobs.Valid("rgb-setup-msi",null)||MaintenanceJobs.Valid("rgb-setup-ghub","#112233"))
            throw new InvalidDataException("Startup and lighting scenario contract");
        Console.WriteLine("PASS: StartupApproved and lighting scenario contracts");
    }
    static bool ValidName(string name)=>!string.IsNullOrWhiteSpace(name)&&name.Length<=160&&!name.Any(char.IsControl);
    static StartupItem Item(string source,string name,string value,RegistryKey? approved){
        var enabled=Enabled(approved?.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames));
        var id=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{source}\0{name}\0{value}\0{enabled}")));
        return new(id,source,name,enabled);
    }
    static StartupItem[] List(){
        var rows=new List<StartupItem>();
        using var run=Registry.CurrentUser.OpenSubKey(Run);
        using var approved=Registry.CurrentUser.OpenSubKey(Section("run"));
        if(run!=null)foreach(var name in run.GetValueNames().Where(ValidName)){
            if(run.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames) is string {Length:>0} value)
                rows.Add(Item("run",name,value,approved));
        }
        var folder=Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        using var links=Registry.CurrentUser.OpenSubKey(Section("folder"));
        if(Directory.Exists(folder))foreach(var file in new DirectoryInfo(folder).EnumerateFiles()){
            if(!ValidName(file.Name)||file.Name.Equals("desktop.ini",StringComparison.OrdinalIgnoreCase)||
               (file.Attributes&FileAttributes.ReparsePoint)!=0)continue;
            rows.Add(Item("folder",file.Name,$"{file.Length}/{file.LastWriteTimeUtc.Ticks}",links));
        }
        return rows.OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).Take(256).ToArray();
    }
    internal static ProcessReport Read(ProcessLease lease,Func<bool> permitted){
        var change=lease.Change;
        ProcessReport Report(StartupItem[]? items,string? message)=>new(lease.Id,[],change?.RequestId,message,Startup:items);
        try{
            var rows=List();
            if(change==null)return Report(rows,null);
            var row=rows.SingleOrDefault(x=>x.Id==change.Id);
            if(row==null||row.Enabled!=!change.Enabled)return Report(rows,"Запись изменилась. Проверьте список.");
            if(!permitted()||!GuestUiAutomation.GuestDesktop())return Report(rows,"Изменение недоступно в текущем сеансе.");
            using var approval=Registry.CurrentUser.CreateSubKey(Section(row.Source));
            if(!permitted()||!List().Contains(row))return Report(List(),"Состояние изменилось. Повторите проверку.");
            approval.SetValue(row.Name,State(change.Enabled),RegistryValueKind.Binary);
            rows=List();
            var ok=rows.Any(x=>x.Source==row.Source&&x.Name==row.Name&&x.Enabled==change.Enabled);
            return Report(rows,ok?"Изменение подтверждено. Вступит в силу при следующем входе.":"Изменение не подтверждено.");
        }catch(Exception e) when(e is not OutOfMemoryException){return Report(null,"Не удалось проверить автозагрузку Windows.");}
    }
}
