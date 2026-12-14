using F5.Shared;
using Microsoft.Win32;
using System.Diagnostics;
using System.Security.Cryptography;

namespace F5.Network;

// Only an administrator of this PC can stage and approve an installer.
// Neither the job nor the server supplies installer arguments, paths or hashes.
internal static class NetworkSetup {
    const string Key=@"SOFTWARE\F5\DeviceOps\NetworkProfiles\Apex";
    static string Package(bool warp)=>Path.Combine(Operations.Root,"network-profiles",warp?"warp.msi":"zapret.msi");
    static bool Installed(bool warp)=>warp?WarpFallback.Ready():ApexNetwork.Ready();
    static string Pin(bool warp){
        using var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        using var profile=machine.OpenSubKey(Key);
        var pin=profile?.GetValue(warp?"WarpMsiSha256":"ZapretMsiSha256") as string;
        var target=profile?.GetValue(warp?"WarpFallbackSha256":"ServiceImageSha256") as string;
        using var service=machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\zapret");
        if(warp?File.Exists(WarpFallback.Exe):service!=null)throw new InvalidOperationException("Существующая установка не утверждена. Проверьте конфигурацию станции.");
        if(!CentralAssets.HashValid(pin)||!CentralAssets.HashValid(target)||!warp&&string.IsNullOrWhiteSpace(profile?.GetValue("Name") as string))
            throw new InvalidOperationException("На станции нет утверждённого профиля установки.");
        LauncherWorkflow.RequireOrdinaryFile(Package(warp));
        return pin!;
    }
    internal static bool Ready(bool warp){
        try{if(!Installed(warp))_=Pin(warp);return true;}catch{return false;}
    }
    static async Task Prepare(bool warp,Action<string> progress){
        if(Installed(warp))return;
        var name=warp?"WARP":"Zapret";
        progress(name+" · проверка пакета станции");
        var expected=Pin(warp);
        var file=Package(warp);
        await using var locked=File.OpenRead(file);
        if(locked.Length is <=0 or >CentralAssets.MaxPackage||!ApexNetworkPolicy.Matches(expected,Convert.ToHexString(await SHA256.HashDataAsync(locked))))
            throw new InvalidDataException(name+" · пакет не соответствует утверждённому SHA-256.");
        progress(name+" · установка");
        var si=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"msiexec.exe")){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(file)!};
        foreach(var arg in new[]{"/i",file,"/qn","/norestart"})si.ArgumentList.Add(arg);
        using var p=Process.Start(si)??throw new IOException("Windows Installer недоступен.");
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(8));
        try{await p.WaitForExitAsync(timeout.Token);}
        catch(OperationCanceledException){throw new IOException("Установка ещё не подтверждена. Проверьте Windows Installer перед повтором.");}
        if(p.ExitCode==3010)throw new IOException(name+" · требуется плановая перезагрузка.");
        if(p.ExitCode!=0||!Installed(warp))throw new IOException(name+" · установка или профиль не подтверждены. Код MSI "+p.ExitCode);
    }
    internal static Task<string> Run(string kind,Action<string> progress)=>Execute(kind,progress,Prepare,
        restart=>ApexNetwork.Run(restart,CancellationToken.None),()=>WarpFallback.Run(CancellationToken.None));
    static async Task<string> Execute(string kind,Action<string> progress,Func<bool,Action<string>,Task> prepare,
        Func<bool,string> start,Func<Task<string>> connect){
        if(!MaintenanceJobs.NetworkFix(kind))throw new InvalidOperationException("Неизвестная сетевая операция.");
        await prepare(false,progress);
        progress("Проверка службы Zapret");
        var status=start(kind=="fix-apex-network-restart");
        if(kind!="fix-apex-warp")return status;
        await prepare(true,progress);
        progress("Проверка подключения WARP");
        return status+" "+await connect();
    }
    internal static async Task SelfTest(){
        var calls=new List<string>();
        Task Stage(bool warp,Action<string> log){calls.Add(warp?"warp":"zapret");return Task.CompletedTask;}
        Task<string> Connect(){calls.Add("connect");return Task.FromResult("online");}
        string Start(bool restart){calls.Add(restart?"restart":"start");return "ready";}
        await Execute("fix-apex-warp",_=>{},Stage,Start,Connect);
        if(!calls.SequenceEqual(["zapret","start","warp","connect"]))throw new Exception("WARP order");
        calls.Clear();
        await Execute("fix-apex-network-restart",_=>{},Stage,Start,Connect);
        if(!calls.SequenceEqual(["zapret","restart"]))throw new Exception("Profile restart");
        calls.Clear();
        try{await Execute("fix-apex-warp",_=>{},Stage,_=>throw new IOException(),Connect);throw new Exception("Missing prerequisite accepted");}
        catch(IOException){}
        if(!calls.SequenceEqual(["zapret"]))throw new Exception("WARP attempted after failure");
        Console.WriteLine("PASS: network preparation, start order and failure isolation");
    }
}
