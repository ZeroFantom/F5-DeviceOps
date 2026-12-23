using F5.Shared;
using System.Diagnostics;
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

    internal static Task<bool> Reachable(string kind,CancellationToken ct)=>MediaProbes.Reachable(kind,ct);
    static readonly string[] Media=[DesktopApps.Discord,DesktopApps.Youtube];
    internal static string[] AllowedTargets(Func<string,bool> allows){
        var targets=Media.Where(allows).ToArray();
        if(targets.Length==0)throw new InvalidOperationException("Оба сайта проверки ограничены правилами клуба.");
        return targets;
    }
    internal static void CheckPolicy(string[] targets,bool joint){
        var allowed=joint?targets.SequenceEqual(AllowedTargets(WebsitePolicyAgent.AllowsMedia)):targets.All(WebsitePolicyAgent.AllowsMedia);
        if(!allowed)
            throw new InvalidOperationException("Проверка остановлена. Проверьте правила доступа клуба.");
    }
    static string Label(string kind)=>kind==DesktopApps.Discord?"Discord и сервер обновлений":"Страница YouTube";
    readonly record struct Check(string Kind,bool Ok);
    // Wait for every request to finish before changing profiles. Results obtained
    // on different profiles must never be combined into a successful check.
    static Task<Check[]> Probe(string[] targets,CancellationToken ct,Func<string,CancellationToken,Task<bool>> reach)=>
        Task.WhenAll(targets.Select(async kind=>new Check(kind,await reach(kind,ct))));
    static bool Passed(Check[] checks)=>checks.Length>0&&checks.All(x=>x.Ok);
    static string Report(Check[] checks,bool joint){
        var rows=checks.Select(x=>Label(x.Kind)+" · "+(x.Ok?"доступ подтверждён":"доступ не подтверждён"));
        if(joint)rows=rows.Concat(Media.Except(checks.Select(x=>x.Kind)).Select(kind=>Label(kind)+" · пропущено по правилам клуба"));
        return string.Join(". ",rows)+".";
    }
    internal static async Task<string> VerifyApproved(string[] targets,CancellationToken ct,Func<bool> allowed){
        ApexNetwork.RequireRegion(allowed);
        CheckPolicy(targets,true);
        var checks=await Probe(targets,ct,Reachable);
        ApexNetwork.RequireRegion(allowed);
        CheckPolicy(targets,true);
        var report=Report(checks,true);
        if(!Passed(checks))throw new InvalidOperationException("Утверждённый профиль Zapret. "+report);
        return "Утверждённый профиль Zapret. "+report;
    }
    static (string? Saved,string[] Preferred) Ranking(string[] targets,AltPlan plan,Func<string,string?> cached){
        var first=cached(targets[0]);
        var left=plan.Preferred(targets[0]);
        if(targets.Length==1)return (first,left);
        var right=plan.Preferred(targets[1]);
        var saved=first!=null&&first==cached(targets[1])?first:null;
        // Prioritize evidence for both sites over hints for just one of them.
        var common=left.Intersect(right);
        if(saved!=null)common=common.Append(saved);
        return (saved,common.Concat(left).Concat(right).Distinct().ToArray());
    }

    static int[] ForeignIds(){
        var ids=new List<int>();
        foreach(var name in new[]{"winws","winws2"}){
            var rows=Process.GetProcessesByName(name);
            try{ids.AddRange(rows.Where(x=>x.Id!=current?.Id).Select(x=>x.Id));}
            finally{foreach(var p in rows)p.Dispose();}
        }
        return ids.Order().ToArray();
    }
    static bool Foreign()=>ForeignIds().Length!=0;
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
    internal static Task<string> PrepareProfile(bool restart,Action<string> progress,CancellationToken ct,Func<bool> zapretAllowed,CancellationToken cancel,AltPlan plan,string[]? common){
        cancel.ThrowIfCancellationRequested();
        ApexNetwork.RequireRegion(zapretAllowed);
        // The WARP prerequisite retains the first permitted target.
        var targets=common??[AllowedTargets(WebsitePolicyAgent.AllowsMedia)[0]];
        return Prepare(targets,common!=null,restart,progress,()=>true,ct,zapretAllowed,cancel,plan);
    }
    internal static Task<string> Prepare(string kind,Action<string> progress,Func<bool> available,CancellationToken ct,Func<bool> zapretAllowed,CancellationToken cancel,AltPlan plan){
        if(!DesktopApps.Media(kind))throw new InvalidOperationException("Неизвестное приложение.");
        return Prepare([kind],false,false,progress,available,ct,zapretAllowed,cancel,plan);
    }
    static async Task<string> Prepare(string[] targets,bool joint,bool restart,Action<string> progress,Func<bool> available,CancellationToken ct,Func<bool> zapretAllowed,CancellationToken cancel,AltPlan plan){
        void Guard(){
            cancel.ThrowIfCancellationRequested();
            ct.ThrowIfCancellationRequested();
            ApexNetwork.RequireRegion(zapretAllowed);
            CheckPolicy(targets,joint);
            if(!available())throw new InvalidOperationException("Сеанс закрыт, подбор прекращён.");
        }
        Check[] best=[];
        string? bestName=null;
        async Task<bool> Test(OwnedProcess profile){
            Guard();
            if(!profile.Alive)return false;
            var checks=await Probe(targets,ct,Reachable);
            Guard();
            if(Foreign())throw new InvalidOperationException("Появился другой профиль. Проверка остановлена.");
            if(!profile.Alive||current!=profile)return false;
            foreach(var check in checks)plan.Checked(check.Kind,profile.Name,check.Ok);
            if(bestName==null||checks.Count(x=>x.Ok)>best.Count(x=>x.Ok)){
                best=checks;
                bestName=profile.Name;
            }
            return Passed(checks);
        }
        string Success(string name){
            foreach(var kind in targets)Remember(kind,name);
            return name+" · "+Report(best,joint);
        }
        Guard();
        var target=string.Join(", ",targets.Select(Label));
        progress("Проверка доступа · "+target);
        var foreign=ForeignIds();
        if(foreign.Length>0){
            if(restart)throw new InvalidOperationException("Внешний профиль можно перезапустить только через утверждённую службу.");
            if(joint&&(foreign.Length>1||ActiveName!=null))throw new InvalidOperationException("Активно несколько профилей Zapret. Подбор остановлен.");
            var checks=await Probe(targets,ct,Reachable);
            Guard();
            if(!foreign.SequenceEqual(ForeignIds()))throw new InvalidOperationException("Внешний профиль изменился во время проверки.");
            var report="Внешний профиль Zapret. "+Report(checks,joint);
            if(Passed(checks))return report;
            throw new InvalidOperationException(report+" Остановите его вручную перед подбором. F5 не изменял его.");
        }
        var previous=ActiveName;
        if(!restart&&current is {Alive:true} running&&await Test(running))return Success(running.Name);
        if(directory==null){
            using var download=CancellationTokenSource.CreateLinkedTokenSource(ct,cancel);
            try{directory=await ZapretPackageStage.MediaPackage(Root,progress,download.Token);}
            catch(OperationCanceledException) when(cancel.IsCancellationRequested){throw new OperationCanceledException(cancel);}
        }
        Guard();
        var (cached,preferred)=Ranking(targets,plan,Cached);
        if(restart&&previous!=null)preferred=preferred.Prepend(previous).Distinct().ToArray();
        bool changing=false;
        try{
            var match=await Select(cached,async name=>{
                Guard();
                if(Foreign())throw new InvalidOperationException("Запущен сторонний сетевой профиль.");
                changing=true;
                End();
                Guard();
                if(Foreign())throw new InvalidOperationException("Появился другой профиль. Проверка остановлена.");
                progress("Проверка · "+target+" · "+name+(restart&&name==previous?" · перезапуск":cached==name?" · сохранённый профиль":preferred.Contains(name)?" · по результатам клуба":""));
                current=Start(name,zapretAllowed);
                await Task.Delay(900,ct);
                return await Test(current);
            },ct,preferred);
            if(match==null)throw new InvalidOperationException("Подходящий профиль Zapret не найден. "+
                (bestName==null?"Не удалось проверить "+target+".":"При проверке "+bestName+" · "+Report(best,joint)));
            return Success(match);
        }catch{
            if(!changing)throw;
            End();
            if(previous!=null&&zapretAllowed()&&!Foreign()&&targets.All(WebsitePolicyAgent.AllowsMedia))current=Start(previous,zapretAllowed);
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
        await MediaProbes.SelfTest();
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
        var both=AllowedTargets(_=>true);
        var paired=new AltPlan(new(),new(AltCheck.Catalog,["ALT8","ALT2","ALT3"],["ALT7","ALT2","ALT3"],[]),false);
        var ranking=Ranking(both,paired,_=>"ALT6");
        if(!ranking.Preferred.SequenceEqual(["ALT2","ALT3","ALT6","ALT8","ALT7"])||
           Ranking(both,paired,kind=>kind==DesktopApps.Discord?"ALT2":"ALT3").Saved!=null)
            throw new Exception("Joint profile priorities");
        tried.Clear();
        var match=await Select(ranking.Saved,async name=>{
            tried.Add(name);
            var checks=await Probe(both,CancellationToken.None,(kind,_)=>Task.FromResult(kind==DesktopApps.Discord||name=="ALT3"));
            return Passed(checks);
        },CancellationToken.None,ranking.Preferred);
        if(match!="ALT3"||!tried.SequenceEqual(["ALT2","ALT3"]))throw new Exception("Discord alone satisfied a joint request");
        var split=await Select(null,async name=>Passed(await Probe(both,CancellationToken.None,
            (kind,_)=>Task.FromResult(kind==DesktopApps.Discord?name=="ALT2":name=="ALT3"))),CancellationToken.None);
        if(split!=null)throw new Exception("Results from different profiles were combined");
        var permitted=AllowedTargets(kind=>kind==DesktopApps.Youtube);
        var one=await Probe(permitted,CancellationToken.None,(kind,_)=>kind==DesktopApps.Youtube?
            Task.FromResult(true):throw new Exception("Blocked site probed"));
        if(!Passed(one)||!Report(one,true).Contains("пропущено")||Report(one,false).Contains("Discord"))
            throw new Exception("Joint policy or individual report");
        try{AllowedTargets(_=>false);throw new Exception("No permitted target");}catch(InvalidOperationException){}
        Console.WriteLine("PASS: same-profile media checks, partial results, shared ranking and club policy");
        const string fixture="call shell\n--name=\"Domain Quic\" ^\n--payload=test ^\n--new ^\n--name=\"Domain TLS\" ^\n--hostlist=untrusted ^\n--payload=test ^\n--new ^\n--name=\"IP TLS\" ^\n--payload=unrelated";
        var args=Arguments(fixture,"lua");
        if(args.Any(x=>x.Contains("shell")||x.Contains("unrelated")||x.Contains("untrusted"))||
            args.Count(x=>x.StartsWith("--hostlist-domains=",StringComparison.Ordinal))!=2)throw new Exception("Media scope");
    }
}
