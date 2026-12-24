using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Avalonia.Threading;
using F5.Shared;

namespace F5.AgentInternal;

// Vice Link 0.25.1 dedicated server only. No installer, service, firewall changes
// or in-game hosting. A guest's authenticated room lease owns a single child.
internal sealed class ViceLinkHost : IDisposable {
    readonly object gate=new();
    CancellationTokenSource? active;
    bool disposed,running;
    internal bool Running {get{lock(gate)return running&&active is {IsCancellationRequested:false};}}

    internal static string NewPassword(){
        string value;
        do{value=RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789",18);}
        while(!GuestLanGames.ValidGtaPassword(value));
        return value;
    }

    internal Task<bool> Start(string password,Func<bool> allowed,CancellationToken ct){
        lock(gate){
            if(disposed||active!=null||!GuestLanGames.ValidGtaPassword(password)||ct.IsCancellationRequested)
                return Task.FromResult(false);
            var lease=CancellationTokenSource.CreateLinkedTokenSource(ct);
            active=lease;
            var ready=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _=Task.Run(()=>Run(password,allowed,lease,ready));
            return ready.Task;
        }
    }

    internal void Stop(){
        lock(gate)active?.Cancel();
    }
    public void Dispose(){
        lock(gate){disposed=true;active?.Cancel();}
    }

    static string SessionFolder(){
        var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if(!LocalGameCache.LocalDirectory(local))throw new IOException();
        using var owner=WindowsIdentity.GetCurrent();
        var user=owner.User??throw new InvalidDataException();
        var acl=new DirectorySecurity();
        acl.SetAccessRuleProtection(true,false);
        acl.AddAccessRule(new FileSystemAccessRule(user,FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        var dir=new DirectoryInfo(Path.Combine(local,"F5-ViceLink-"+Guid.NewGuid().ToString("N")));
        dir.Create(acl);
        if(!LocalGameCache.LocalDirectory(dir.FullName)||dir.EnumerateFileSystemInfos().Any())throw new IOException();
        return dir.FullName;
    }

    // --private suppresses public listing. The separate INI flag enforces a
    // password. A fresh directory prevents loading an existing server's data.
    static string Settings(string password){
        if(!GuestLanGames.ValidGtaPassword(password))throw new InvalidDataException();
        return "name = F5 Club\nprivate = true\npublic = false\nupnp = false\ntunnel = false\n"+
            "scripts =\nlog_days = 0\npassword = "+password+"\n";
    }

    static ProcessStartInfo Command(string server,string folder){
        var info=new ProcessStartInfo(server){
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=folder,
            RedirectStandardInput=true,StandardInputEncoding=new UTF8Encoding(false),
            RedirectStandardOutput=true,RedirectStandardError=true
        };
        // Do not inherit MP_MASTER_URL, MP_PUBLIC_ADDRESS, PATH or a
        // supervisor from the desktop. No password on the command line.
        info.Environment.Clear();
        info.Environment["SystemRoot"]=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        info.Environment["PATH"]=Environment.SystemDirectory;
        info.Environment["TEMP"]=info.Environment["TMP"]=folder;
        foreach(var arg in new[]{"--config",Path.Combine(folder,"server.ini"),"--port","27460",
            "--private","--no-upnp","--no-tunnel"})info.ArgumentList.Add(arg);
        return info;
    }

    static void CheckServer(string path,FileStream file){
        LauncherWorkflow.RequireOrdinaryFile(path);
        if(!LocalGameCache.SingleLink(file.SafeFileHandle)||
           Directory.EnumerateFiles(Path.GetDirectoryName(path)!,"*.dll").Any())throw new InvalidDataException();
    }

    // The pinned build can stay running on IPv6 when IPv4 failed to bind.
    // Require its LAN endpoint, the private 'who' reply and no public listing.
    static async Task<bool> Ready(TextReader output,CancellationToken ct){
        bool named=false,ipv4=false,locked=false;
        for(int i=0;i<128;i++){
            if(await output.ReadLineAsync(ct) is not {} line||line.Length>4096)return false;
            var text=line.Trim();
            if(text=="Vice Link v0.25.1 (proto v7) server \"F5 Club\" is ready.")named=true;
            if(text.StartsWith("LAN UDP:",StringComparison.Ordinal)&&text.EndsWith(":27460",StringComparison.Ordinal))
                ipv4=GuestLanGames.PrivateIPv4(text["LAN UDP:".Length..^6].Trim());
            if(text.StartsWith("Who can join now:",StringComparison.Ordinal))
                locked=text.StartsWith("Who can join now: players who have the address AND the join password (",StringComparison.Ordinal);
            if(text=="Not in the public server browser: only people you give the address to.")return named&&ipv4&&locked;
        }
        return false;
    }

    static async Task<bool> Current(Func<bool> allowed)=>await Dispatcher.UIThread.InvokeAsync(allowed);
    static async Task Drain(Stream stream){
        try{await stream.CopyToAsync(Stream.Null);}
        catch(Exception e) when(e is IOException or ObjectDisposedException){/* Child stopped. */}
    }

    async Task Run(string password,Func<bool> allowed,CancellationTokenSource lease,TaskCompletionSource<bool> ready){
        var ct=lease.Token;
        async Task<bool> Permitted()=>!ct.IsCancellationRequested&&GuestUiAutomation.GuestDesktop()&&
            await Current(allowed).WaitAsync(TimeSpan.FromSeconds(4),ct);
        string? folder=null;
        try{
            if(!await Permitted()||LocalGameLaunch.TrustedViceLink() is not {} app)return;
            var server=Path.Combine(ViceLinkPackage.Root(app),"vicelink-server.exe");
            LauncherWorkflow.RequireOrdinaryFile(server);
            using var held=new FileStream(server,FileMode.Open,FileAccess.Read,FileShare.Read);
            CheckServer(server,held);
            if(held.Length is <=0 or >128*1024*1024||
               Convert.ToHexString(await SHA256.HashDataAsync(held,ct))!=ViceLinkPackage.Server)return;
            folder=SessionFolder();
            // The upstream server polls console.cmd and auto-loads resources.
            // Keep those names occupied exclusively throughout this lease.
            FileStream Reserve(string name,FileShare share=FileShare.None)=>new(Path.Combine(folder,name),
                FileMode.CreateNew,FileAccess.ReadWrite,share,4096,FileOptions.DeleteOnClose);
            using var commands=Reserve("console.cmd");
            using var resources=Reserve("resources");
            using var scripts=Reserve("scripts");
            using var ini=Reserve("server.ini",FileShare.Read);
            ini.Write(Encoding.UTF8.GetBytes(Settings(password)));
            ini.Flush(true);
            using var job=new OwnedProcessJob();
            var start=Command(server,folder);
            if(!await Permitted())return;
            CheckServer(server,held);
            ct.ThrowIfCancellationRequested();
            using var child=job.Start(start);
            using var stop=ct.Register(job.Dispose);
            try{
                _=Drain(child.StandardError.BaseStream);
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(TimeSpan.FromSeconds(8));
                await child.StandardInput.WriteLineAsync("who");
                child.StandardInput.Close();
                if(!await Ready(child.StandardOutput,limit.Token))return;
                ini.Dispose(); // The server keeps the password in memory only.
                _=Drain(child.StandardOutput.BaseStream);
                if(!await Permitted()||child.HasExited)return;
                lock(gate){
                    ct.ThrowIfCancellationRequested();
                    running=true;
                    ready.TrySetResult(true);
                }
                while(!child.HasExited){
                    await Task.Delay(1000,ct);
                    if(!await Permitted())return;
                }
            }finally{
                job.Dispose();
                child.WaitForExit(3000);
            }
        }catch(Exception e) when(e is not OutOfMemoryException){
            // Treat uncertainty as a failed host. Never expose a password,
            // server output or local paths to the lobby or the job history.
        }finally{
            lock(gate){running=false;active=null;}
            lease.Dispose();
            ready.TrySetResult(false);
            if(folder!=null){
                try{if(LocalGameCache.LocalDirectory(folder))Directory.Delete(folder,true);}
                catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException){
                    // The private directory is never reused, even if a file is busy.
                }
            }
        }
    }

    internal static void SelfTest(){
        var password=NewPassword();
        var info=Command("server.exe","test");
        if(!GuestLanGames.ValidGtaPassword(password)||!Settings(password).Contains("private = true\n")||
           !Settings(password).Contains("password = "+password+"\n")||info.UseShellExecute||
           !info.ArgumentList.SequenceEqual(new[]{"--config",Path.Combine("test","server.ini"),"--port","27460",
            "--private","--no-upnp","--no-tunnel"})||info.Environment.Keys.Any(key=>key.StartsWith("MP_")))
            throw new InvalidOperationException("Vice Link private configuration");
        const string output="Vice Link v0.25.1 (proto v7) server \"F5 Club\" is ready.\r\n"+
            "  LAN UDP:     192.168.0.5:27460\r\n"+
            "Who can join now: players who have the address AND the join password (0/8 players, 8 free slots)\r\n"+
            "  Not in the public server browser: only people you give the address to.\r\n";
        static bool Accept(string text)=>Ready(new StringReader(text),default).GetAwaiter().GetResult();
        if(!Accept(output)||Accept(output.Replace("27460","27461"))||Accept(output.Replace("192.168","8.8"))||
           Accept(output.Replace("Not in","Listed in"))||Accept(output.Replace("AND the join password","")))
            throw new InvalidOperationException("Vice Link readiness checks");
        using var host=new ViceLinkHost();
        if(host.Start(password+"\npublic=true",()=>true,default).Result||host.Start(password,()=>true,new(true)).Result||host.Running)
            throw new InvalidOperationException("Vice Link admission");
        host.Dispose();
        if(host.Start(password,()=>true,default).Result)throw new InvalidOperationException("Vice Link disposal");
    }
}
