using F5.Shared;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace F5.Network;

// Only the hash-pinned release is consumed. Read its named sections as data, never invoke
// a BAT file, shell, installer or service manager. Keep the scope to the two requested sites.
internal static class MediaNetwork {
    static readonly string Root=Path.Combine(Operations.Root,"media",ZapretPackageStage.Version);
    static readonly string[] Profiles=AltCheck.Profiles.ToArray();
    const string Discord="discord.com,discord.gg,discordapp.com,discordapp.net,discord.media,discordcdn.com";
    const string YouTube="youtube.com,youtu.be,googlevideo.com,ytimg.com,youtube-nocookie.com,youtubei.googleapis.com";
    static volatile OwnedProcess? current;
    internal static string? ActiveName=>current is {Alive:true} running?running.Name:null;
    internal static string? OwnedName(int pid)=>current is {Alive:true} running&&running.Id==pid?running.Name:null;
    static string? directory;

    static string Cache(string kind)=>Path.Combine(Root,kind==DesktopApps.Discord?"discord.alt":"youtube.alt");
    static string? Cached(string kind){
        var path=Cache(kind);
        if(!File.Exists(path)||new FileInfo(path).Length>12)return null;
        var name=File.ReadAllText(path).Trim();
        return Profiles.Contains(name)?name:null;
    }
    static void Remember(string kind,string name){
        var path=Cache(kind);
        var temp=path+"."+Guid.NewGuid().ToString("N");
        try{File.WriteAllText(temp,name);File.Move(temp,path,true);}finally{File.Delete(temp);}
    }

    static async Task<string?> Select(string? saved,Func<string,Task<bool>> test,CancellationToken ct,string[]? preferred=null){
        // Hints only reorder this version's fixed catalog. Always verify on this station.
        var order=(preferred??[]).Where(Profiles.Contains).Concat(Profiles.OrderByDescending(x=>x==saved)).Distinct();
        foreach(var name in order){
            ct.ThrowIfCancellationRequested();
            if(await test(name))return name;
        }
        return null;
    }

    // Only the release's named web sections are applicable. Exclude general IP sets, game
    // ranges, STUN, user lists and global profiles. Fixed domain filters replace all lists.
    internal static string[] Arguments(string definition,string lua){
        var lines=definition.Split('\n').Select(x=>x.Trim().TrimEnd('^').TrimEnd()).ToArray();
        var result=new List<string>{"--wf-tcp-out=443,2053,2083,2087,2096,8443","--wf-udp-out=443"};
        foreach(var file in new[]{"blobs.lua","zapret-lib.lua","zapret-antidpi.lua"})
            result.Add("--lua-init=@"+Path.Combine(lua,file));
        foreach(var line in lines.Where(x=>x.StartsWith("--blob=",StringComparison.Ordinal)))
            result.Add(line.Replace("\"",""));
        var sections=new Dictionary<string,List<string>>();
        List<string>? selected=null;
        foreach(var line in lines){
            if(line.StartsWith("--name=",StringComparison.Ordinal)){
                var label=line[7..].Trim('"');
                selected=null;
                if(label is "Domain Quic" or "Discord Media" or "Googlevideo" or "Youtube" or "Domain TLS")
                    sections[label]=selected=[];
            }else if(line=="--new")selected=null;
            else if(selected!=null&&(line.StartsWith("--payload=",StringComparison.Ordinal)||line.StartsWith("--lua-desync=",StringComparison.Ordinal)))
                selected.Add(line.Replace("\"",""));
        }
        if(!sections.ContainsKey("Domain TLS")||!sections.ContainsKey("Domain Quic"))throw new InvalidDataException("Нет раздела веб-профиля.");
        foreach(var (name,options) in sections){
            if(options.Count==0)throw new InvalidDataException("Пустой раздел профиля.");
            if(result.Any(x=>x.StartsWith("--filter-",StringComparison.Ordinal)))result.Add("--new");
            result.Add(name switch{"Domain Quic"=>"--filter-udp=443","Discord Media"=>"--filter-tcp=2053,2083,2087,2096,8443",_=>"--filter-tcp=443"});
            var domains=name switch{
                "Discord Media"=> "discord.media",
                "Googlevideo"=>"googlevideo.com",
                "Youtube"=>YouTube,
                "Domain TLS" when sections.ContainsKey("Youtube")=>Discord,
                _=>Discord+","+YouTube
            };
            result.Add("--hostlist-domains="+domains);
            result.AddRange(options);
        }
        if(result.Any(x=>x.Length>2048||x.Any(char.IsControl)||x.Contains('%')||x.Contains('^')))throw new InvalidDataException("Недопустимый формат профиля.");
        return result.ToArray();
    }

    internal static async Task<bool> Reachable(string kind,CancellationToken ct){
        // A new connection per probe. Never reuse a previous profile's pool, cookies or sessions.
        using var http=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){Timeout=TimeSpan.FromSeconds(4)};
        http.DefaultRequestHeaders.UserAgent.ParseAdd("F5-DeviceOps/1.0");
        var discord=kind==DesktopApps.Discord;
        try{
            using var response=await http.GetAsync(discord?"https://discord.com/api/v10/gateway":"https://www.youtube.com/",HttpCompletionOption.ResponseHeadersRead,ct);
            if(response.StatusCode!=HttpStatusCode.OK)return false;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(3));
            await using var input=await response.Content.ReadAsStreamAsync(timeout.Token);
            var buffer=new byte[32768];
            int length=await input.ReadAtLeastAsync(buffer,buffer.Length,false,timeout.Token);
            var body=System.Text.Encoding.UTF8.GetString(buffer,0,length);
            return discord?body.Contains("gateway.discord.gg",StringComparison.OrdinalIgnoreCase):
                body.Contains("youtube",StringComparison.OrdinalIgnoreCase)&&body.Contains("<html",StringComparison.OrdinalIgnoreCase);
        }catch(HttpRequestException){return false;}catch(IOException){return false;}
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){return false;}
    }

    static bool Foreign(){
        foreach(var name in new[]{"winws","winws2"}){
            var rows=Process.GetProcessesByName(name);
            try{if(rows.Any(x=>x.Id!=current?.Id))return true;}
            finally{foreach(var p in rows)p.Dispose();}
        }
        return false;
    }
    static void End(){current?.Dispose();current=null;}
    // The job handle belongs to this service. Never terminate a process by name or by PID.
    internal static bool StopManaged(){
        var running=current is {Alive:true};
        End();
        if(directory!=null){Directory.Delete(Path.GetDirectoryName(directory)!,true);directory=null;}
        return running;
    }
    internal static bool OtherProfileActive()=>Foreign();
    internal static string Stop(){
        var running=StopManaged();
        return running?"Профиль F5 остановлен.":"Активного профиля F5 нет. Другие процессы не изменены.";
    }
    static OwnedProcess Start(string name,Func<bool> zapretAllowed){
        if(!Profiles.Contains(name)||directory==null)throw new InvalidDataException("Неизвестный профиль.");
        var file=Path.Combine(directory,"general ("+name+").bat");
        var bin=Path.Combine(directory,"bin");
        var info=new ProcessStartInfo(Path.Combine(bin,"winws2.exe")){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=bin};
        foreach(var arg in Arguments(File.ReadAllText(file),Path.Combine(directory,"lua")))info.ArgumentList.Add(arg);
        ApexNetwork.RequireRegion(zapretAllowed);
        return new(name,info);
    }
    // A network-only request must not open a browser or start an interactive application.
    internal static async Task<string> PrepareProfile(bool restart,Action<string> progress,CancellationToken ct,Func<bool> zapretAllowed,CancellationToken cancel,AltPlan plan){
        cancel.ThrowIfCancellationRequested();
        ApexNetwork.RequireRegion(zapretAllowed);
        var kind=WebsitePolicyAgent.AllowsMedia(DesktopApps.Discord)?DesktopApps.Discord:DesktopApps.Youtube;
        if(!WebsitePolicyAgent.AllowsMedia(kind))throw new InvalidOperationException("Оба сайта проверки ограничены правилами клуба.");
        if(restart&&Foreign())throw new InvalidOperationException("Внешний профиль можно перезапустить только через утверждённую службу.");
        if(restart&&current is {Alive:true})End();
        return await Prepare(kind,progress,()=>WebsitePolicyAgent.AllowsMedia(kind),ct,zapretAllowed,cancel,plan);
    }
    internal static async Task<string> Prepare(string kind,Action<string> progress,Func<bool> available,CancellationToken ct,Func<bool> zapretAllowed,CancellationToken cancel,AltPlan plan){
        cancel.ThrowIfCancellationRequested();
        ApexNetwork.RequireRegion(zapretAllowed);
        if(!DesktopApps.Media(kind))throw new InvalidOperationException("Неизвестное приложение.");
        if(!WebsitePolicyAgent.AllowsMedia(kind))throw new InvalidOperationException("Сайт ограничен политикой клуба.");
        var target=kind==DesktopApps.Discord?"Discord":"YouTube";
        progress("Проверка соединения с "+target);
        if(Foreign()){
            if(await Reachable(kind,ct))return target+" доступен с действующим сетевым профилем.";
            throw new InvalidOperationException("Обнаружен сторонний Zapret. Остановите его вручную перед подбором. F5 не изменял его.");
        }
        if(current is {Alive:true} running&&await Reachable(kind,ct)&&running.Alive){
            if(!Foreign())plan.Checked(kind,running.Name,true);
            Remember(kind,running.Name);return target+" доступен · "+running.Name+".";
        }
        var previous=current is {Alive:true}?current.Name:null;
        if(directory==null){
            using var download=CancellationTokenSource.CreateLinkedTokenSource(ct,cancel);
            try{directory=await ZapretPackageStage.MediaPackage(Root,progress,download.Token);}
            catch(OperationCanceledException) when(cancel.IsCancellationRequested){throw new OperationCanceledException(cancel);}
        }
        cancel.ThrowIfCancellationRequested();
        ApexNetwork.RequireRegion(zapretAllowed);
        var cached=Cached(kind);var preferred=plan.Preferred(kind);
        bool changing=false;
        try{
            var match=await Select(cached,async name=>{
                cancel.ThrowIfCancellationRequested();
                ApexNetwork.RequireRegion(zapretAllowed);
                if(!WebsitePolicyAgent.AllowsMedia(kind)||!available())throw new InvalidOperationException("Сеанс закрыт, подбор прекращён.");
                if(Foreign())throw new InvalidOperationException("Запущен сторонний сетевой профиль.");
                changing=true;
                End();
                progress("Проверка "+target+" · "+name+(preferred.Contains(name)?" · по результатам клуба":cached==name?" · сохранённый профиль":""));
                current=Start(name,zapretAllowed);
                await Task.Delay(900,ct);
                var ok=current.Alive&&await Reachable(kind,ct)&&current.Alive;
                cancel.ThrowIfCancellationRequested();
                ApexNetwork.RequireRegion(zapretAllowed);
                if(Foreign())throw new InvalidOperationException("Появился другой профиль. Проверка остановлена.");
                plan.Checked(kind,name,ok);
                return ok;
            },ct,preferred);
            if(match==null)throw new InvalidOperationException("Профиль для "+target+" не найден. Проверьте сеть и системные требования Zapret.");
            Remember(kind,match);return target+" доступен · "+match+".";
        }catch{
            if(!changing)throw;
            End();
            if(previous!=null&&zapretAllowed()&&!Foreign())current=Start(previous,zapretAllowed);
            else Stop();
            throw;
        }
    }

    // A kill-on-close job prevents a detached network helper surviving service shutdown.
    sealed class OwnedProcess:IDisposable {
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern SafeFileHandle CreateJobObjectW(IntPtr attributes,string? name);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool SetInformationJobObject(SafeFileHandle job,int infoClass,ref ExtendedLimits data,uint length);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool AssignProcessToJobObject(SafeFileHandle job,IntPtr process);
        [StructLayout(LayoutKind.Sequential)] struct BasicLimits {
            public long ProcessTime,JobTime;public uint Flags;public nuint Min,Max;public uint Active;public nuint Affinity;public uint Priority,Scheduling;
        }
        [StructLayout(LayoutKind.Sequential)] struct ExtendedLimits {
            public BasicLimits Basic;public ulong Read,Write,Other,ReadBytes,WriteBytes,OtherBytes;public nuint Process,Job,PeakProcess,PeakJob;
        }
        readonly SafeFileHandle lease=CreateJobObjectW(IntPtr.Zero,null);
        readonly Process p;
        internal string Name{get;}
        internal int Id=>p.Id;
        internal bool Alive=>!p.HasExited;
        internal OwnedProcess(string name,ProcessStartInfo info){
            Name=name;
            try{
                var limits=new ExtendedLimits{Basic=new(){Flags=0x2000}};
                if(lease.IsInvalid||!SetInformationJobObject(lease,9,ref limits,(uint)Marshal.SizeOf<ExtendedLimits>()))
                    throw new IOException("Не удалось ограничить время работы профиля.");
                p=Process.Start(info)??throw new IOException("Запуск не удался.");
                if(!AssignProcessToJobObject(lease,p.Handle)){
                    try{if(!p.HasExited)p.Kill();}finally{p.Dispose();}
                    throw new IOException("Не удалось связать профиль со службой F5.");
                }
            }catch{lease.Dispose();throw;}
        }
        public void Dispose(){
            lease.Dispose();
            if(!p.WaitForExit(5000))throw new TimeoutException("Остановка профиля не подтверждена.");
            p.Dispose();
        }
    }
    internal static async Task SelfTest(){
        AltLearning.SelfTest();
        var plan=new AltPlan(new(),new(AltCheck.Catalog,["ALT7","ALT7","../bad"],["ALT5"],["ALT8"]),true);
        var tried=new List<string>();
        var club=await Select("ALT4",name=>{tried.Add(name);return Task.FromResult(name=="ALT4");},CancellationToken.None,plan.Preferred(DesktopApps.Discord));
        if(club!="ALT4"||!tried.SequenceEqual(["ALT8","ALT7","ALT4"])||
            !plan.Preferred(DesktopApps.Youtube).SequenceEqual(["ALT8","ALT5"]))throw new Exception("Club ALT priorities");
        tried.Clear();
        var winner=await Select("ALT4",name=>{tried.Add(name);return Task.FromResult(name=="ALT2");},CancellationToken.None);
        if(winner!="ALT2"||!tried.SequenceEqual(["ALT4","ALT","ALT2"]))throw new Exception("Profile priority");
        tried.Clear();
        if(await Select("../invalid",name=>{tried.Add(name);return Task.FromResult(false);},CancellationToken.None)!=null||
            !tried.SequenceEqual(Profiles))throw new Exception("Profile exhaustion");
        const string fixture="call shell\n--name=\"Domain Quic\" ^\n--payload=test ^\n--new ^\n--name=\"Domain TLS\" ^\n--hostlist=untrusted ^\n--payload=test ^\n--new ^\n--name=\"IP TLS\" ^\n--payload=unrelated";
        var args=Arguments(fixture,"lua");
        if(args.Any(x=>x.Contains("shell")||x.Contains("unrelated")||x.Contains("untrusted"))||
            args.Count(x=>x.StartsWith("--hostlist-domains=",StringComparison.Ordinal))!=2)throw new Exception("Media scope");
    }
}
