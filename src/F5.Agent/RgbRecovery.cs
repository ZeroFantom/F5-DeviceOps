using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using F5.Shared;
namespace F5.AgentInternal;
internal sealed class RgbRecovery {
    internal sealed record Approved(string Key,string File,string Hash);
    sealed record Saved(string Station,string Key,string Hash,int Attempts,DateTimeOffset Next,bool Changed);
    Approved? approval;DateTimeOffset? absent;DateTimeOffset next;int attempts;
    string? station,settingsPath;bool persistent;
    internal bool Persistent=>persistent;
    static readonly byte[] Entropy=System.Text.Encoding.UTF8.GetBytes("F5.DeviceOps.RGB.Recovery.v1");
    internal void Bind(string folder,string id){
        Disarm();station=id;settingsPath=Path.Combine(folder,"rgb-recovery.dat");
        try{
            if(!File.Exists(settingsPath))return;
            if(new FileInfo(settingsPath).Length>16384||(File.GetAttributes(settingsPath)&FileAttributes.ReparsePoint)!=0)throw new IOException("RGB settings");
            var bytes=ProtectedData.Unprotect(File.ReadAllBytes(settingsPath),Entropy,DataProtectionScope.CurrentUser);
            var saved=System.Text.Json.JsonSerializer.Deserialize<Saved>(bytes);
            if(saved==null||saved.Station!=id||!RgbRecoveryPolicy.Supported(saved.Key)||!OpenRgbCommand.ValidTarget(saved.Hash)||saved.Attempts is <0 or >2)throw new InvalidDataException("RGB settings");
            approval=new(saved.Key,FileFor(saved.Key),saved.Hash);attempts=saved.Attempts;next=saved.Changed?DateTimeOffset.MaxValue:saved.Next;
            persistent=true;State(saved.Changed?"changed":"armed");
        }catch{Disarm();}
    }
    void Save(){
        if(!persistent||approval==null||station==null||settingsPath==null)return;
        var a=approval;
        var data=ProtectedData.Protect(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new Saved(station,a.Key,a.Hash,attempts,next,next==DateTimeOffset.MaxValue)),Entropy,DataProtectionScope.CurrentUser);
        var tmp=settingsPath+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{using(var f=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){f.Write(data);f.Flush(true);}File.Move(tmp,settingsPath,true);}finally{try{File.Delete(tmp);}catch{}}
    }
    internal void Disable(){if(settingsPath!=null)File.Delete(settingsPath);Disarm();}
    internal void Lock(){if(!persistent)Disarm();}

    internal bool Armed=>approval!=null;
    internal RgbRecoveryReport? Report{get;private set;}
    static string FileFor(string key)=>key switch{
        "ghub"=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"LGHUB","lghub.exe"),
        "openrgb"=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"OpenRGB","OpenRGB.exe"),
        _=>throw new InvalidDataException("RGB: неподдерживаемый контроллер")};
    static string[] Names(string key)=>key switch{"ghub"=>["lghub","lghub_agent","lghub_system_tray"],"openrgb"=>["OpenRGB"],"msi"=>["MSI Center","MSICenter","DCv2","MSI.CentralServer","Mystic_Light_Service"],"signalrgb"=>["SignalRgb","SignalRgbLauncher"],"fury-ctrl"=>["FURY CTRL","Kingston FURY CTRL","FURYCTRL"],_=>[]};
    static bool Normal(){using var self=Process.GetCurrentProcess();using var identity=WindowsIdentity.GetCurrent();return self.SessionId!=0&&!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);}
    static void CheckPath(string file){if(!Path.IsPathFullyQualified(file)||!File.Exists(file))throw new IOException("RGB: стандартный EXE не найден");for(string? p=file;p!=null;p=Path.GetDirectoryName(p)){if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new IOException("RGB: перенаправленный путь");}}
    static string Hash(string file){CheckPath(file);using var f=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);if(f.Length<=0||f.Length>512L*1024*1024)throw new IOException("RGB: размер EXE");return Convert.ToHexString(SHA256.HashData(f));}
    static bool Running(string key,bool allSessions){
        using var self=Process.GetCurrentProcess();foreach(var name in Names(key)){var ps=Process.GetProcessesByName(name);try{if(ps.Any(p=>allSessions||p.SessionId==self.SessionId))return true;}finally{foreach(var p in ps)p.Dispose();}}return false;
    }
    static bool ExactRunning(string file){using var self=Process.GetCurrentProcess();var ps=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(file));try{return ps.Any(p=>p.SessionId==self.SessionId&&string.Equals(p.MainModule?.FileName,file,StringComparison.OrdinalIgnoreCase));}finally{foreach(var p in ps)p.Dispose();}}
    static bool AllAbsent()=>RgbControllers.Keys.All(k=>!Running(k,true));
    internal static Approved Approve(string key){
        if(!Normal()||!RgbRecoveryPolicy.Supported(key))throw new InvalidOperationException("RGB: требуется обычный пользовательский сеанс");
        var file=FileFor(key);CheckPath(file);if(!ExactRunning(file)||RgbControllers.Keys.Any(k=>k!=key&&Running(k,true)))throw new InvalidOperationException("RGB: сначала запустите единственный контроллер из стандартного каталога");
        return new(key,file,Hash(file));
    }
    void State(string state){if(approval is {} a&&(Report?.State!=state||Report?.Attempts!=attempts))Report=new(a.Key,state,attempts,DateTimeOffset.UtcNow,persistent);}
    internal void Arm(Approved a,bool remember=false){if(remember&&(station==null||settingsPath==null))throw new InvalidOperationException("Сначала зарегистрируйте ПК");Disable();approval=a;absent=null;next=default;attempts=0;persistent=remember;try{Save();State("armed");}catch{Disarm();throw;}}
    internal void Disarm(){approval=null;absent=null;next=default;attempts=0;Report=null;persistent=false;}
    internal async Task Tick(Func<bool> permitted,CancellationToken ct){
        var a=approval;if(a==null)return;try{
            if(Running(a.Key,false)){absent=null;State("observed");return;}
            if(!AllAbsent()){absent=null;State("blocked");return;}
            var now=DateTimeOffset.UtcNow;absent??=now;
            if(next==DateTimeOffset.MaxValue){State("changed");return;}
            if(attempts>=2){State("limit");return;}
            if(!RgbRecoveryPolicy.Due(absent,now,next,attempts)){State("waiting");return;}
            if(!Normal()||!permitted()){State("blocked");return;}
            var hash=await Task.Run(()=>Hash(a.File),ct);
            if(approval!=a||!permitted()||!AllAbsent()||!Normal())return;
            if(hash!=a.Hash){next=DateTimeOffset.MaxValue;Save();State("changed");return;}
            ct.ThrowIfCancellationRequested();CheckPath(a.File);
            attempts++;next=DateTimeOffset.UtcNow.AddMinutes(10);absent=null;Save();
            using var child=Process.Start(new ProcessStartInfo(a.File){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(a.File)!})??throw new IOException("RGB launch");
            State("started");
        }catch(OperationCanceledException){return;}catch{if(approval==a){if(next!=DateTimeOffset.MaxValue)next=DateTimeOffset.UtcNow.AddMinutes(10);absent=null;State("failed");}}
    }
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;
        if(!RgbRecoveryPolicy.Due(now.AddSeconds(-90),now,now,0)||RgbRecoveryPolicy.Due(now.AddSeconds(-89),now,now,0)||RgbRecoveryPolicy.Due(now.AddMinutes(-3),now,now.AddSeconds(1),0)||RgbRecoveryPolicy.Due(now.AddMinutes(-3),now,now,2)||RgbRecoveryPolicy.Supported("signalrgb")||!RgbRecoveryPolicy.Valid(new("ghub","armed",0,now),now)||RgbRecoveryPolicy.Valid(new("openrgb","armed",3,now),now))throw new Exception("RGB recovery policy");
        Console.WriteLine("PASS: RGB recovery interval, supported controllers and attempt bounds");
    }
}
