using F5.Shared;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace F5.Network;

// Only the hash-pinned release is consumed. Read its named sections as data, never invoke
// a BAT file, shell, installer or service manager. Keep the scope to the two requested sites.
internal static partial class MediaNetwork {
    static readonly string Root=Path.Combine(Operations.Root,"media",ZapretPackageStage.Version);
    static readonly string[] Profiles=AltCheck.Profiles.ToArray();
    const string Discord="discord.com,discord.gg,discordapp.com,discordapp.net,discord.media,discordcdn.com";
    const string YouTube="youtube.com,youtu.be,googlevideo.com,ytimg.com,youtube-nocookie.com,youtubei.googleapis.com";
    static volatile OwnedProcess? current;
    internal static string? ActiveName=>current is {Alive:true} running?running.Settings.Name:null;
    internal readonly record struct Profile(string Name,bool DiscordVoice){
        internal bool Covers(string kind)=>kind!=DesktopApps.Discord||DiscordVoice;
    }
    internal static Profile? OwnedProfile(int pid)=>current is {Alive:true} running&&running.Id==pid?running.Settings:null;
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

    const string VoiceSection="Discord Voice", VoicePorts="19294-19344,50000-50100";
    const string VoiceUdp="--filter-udp="+VoicePorts, VoiceProtocol="--filter-l7=discord,stun";
    // Voice discovery has no HTTP host. Keep the pinned release's bounded
    // UDP + protocol filters together, never a global STUN or game range.
    static void CheckVoice(List<string> section){
        if(section.Count<4||section[0]!=VoiceUdp||section[1]!=VoiceProtocol)
            throw new InvalidDataException("Проверьте фильтры Discord Voice в пакете Zapret.");
        var payloads=new List<string>();
        bool needsAction=false;
        foreach(var option in section.Skip(2)){
            if(option.StartsWith("--payload=",StringComparison.Ordinal)&&!needsAction){
                payloads.AddRange(option["--payload=".Length..].Split(','));
                needsAction=true;
            }else if(option.StartsWith("--lua-desync=",StringComparison.Ordinal)&&option.Length>"--lua-desync=".Length&&payloads.Count>0)
                needsAction=false;
            else throw new InvalidDataException("Неожиданный параметр Discord Voice.");
        }
        if(needsAction||!payloads.SequenceEqual(["discord_ip_discovery","stun"]))
            throw new InvalidDataException("Неполный раздел Discord Voice.");
    }

    internal static string[] Arguments(string definition,string lua,bool discordVoice){
        var lines=definition.Split('\n').Select(x=>x.Trim().TrimEnd('^').TrimEnd()).ToArray();
        var result=new List<string>{"--wf-tcp-out=443,2053,2083,2087,2096,8443",discordVoice?"--wf-udp-out=443,"+VoicePorts:"--wf-udp-out=443"};
        foreach(var file in new[]{"blobs.lua","zapret-lib.lua","zapret-antidpi.lua"})
            result.Add("--lua-init=@"+Path.Combine(lua,file));
        foreach(var line in lines.Where(x=>x.StartsWith("--blob=",StringComparison.Ordinal)))
            result.Add(line.Replace("\"",""));
        var sections=new Dictionary<string,List<string>>();
        List<string>? selected=null,voice=null;
        foreach(var line in lines){
            if(line.StartsWith("--name=",StringComparison.Ordinal)){
                var label=line[7..].Trim('"');
                selected=null;
                if(label==VoiceSection&&discordVoice){
                    if(voice!=null)throw new InvalidDataException("Повторный раздел Discord Voice.");
                    sections[label]=selected=voice=[];
                }else if(label is "Domain Quic" or "Discord Media" or "Googlevideo" or "Youtube" or "Domain TLS")
                    sections[label]=selected=[];
            }else if(line=="--new")selected=null;
            else if(selected!=null&&line.Length>0&&(selected==voice||line.StartsWith("--payload=",StringComparison.Ordinal)||line.StartsWith("--lua-desync=",StringComparison.Ordinal)))
                selected.Add(line.Replace("\"",""));
        }
        if(!sections.ContainsKey("Domain TLS")||!sections.ContainsKey("Domain Quic"))throw new InvalidDataException("Нет раздела веб-профиля.");
        if(discordVoice)CheckVoice(voice??throw new InvalidDataException("Нет раздела Discord Voice в пакете Zapret."));
        foreach(var (name,options) in sections){
            if(options.Count==0)throw new InvalidDataException("Пустой раздел профиля.");
            if(result.Any(x=>x.StartsWith("--filter-",StringComparison.Ordinal)))result.Add("--new");
            if(name==VoiceSection){result.AddRange(options);continue;}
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
    static string Label(string kind)=>kind==DesktopApps.Discord?"API и сервер обновлений Discord":"Страница YouTube";
    readonly record struct Check(string Kind,bool HttpOk,bool? Gateway=null){
        internal bool Ok=>HttpOk&&Gateway!=false;
    }
    // Wait for every request to finish before changing profiles. Results obtained
    // on different profiles must never be combined into a successful check.
    static Task<Check[]> Probe(string[] targets,CancellationToken ct,Func<string,CancellationToken,Task<bool>> reach,
        Func<CancellationToken,Task<bool>>? gateway=null)=>
        Task.WhenAll(targets.Select(async kind=>{
            var http=reach(kind,ct);
            if(kind!=DesktopApps.Discord||gateway==null)return new Check(kind,await http);
            var results=await Task.WhenAll(http,gateway(ct));
            return new Check(kind,results[0],results[1]);
        }));
    static Task<Check[]> CheckTargets(string[] targets,bool joint,CancellationToken ct)=>
        Probe(targets,ct,Reachable,joint?MediaProbes.GatewayReady:null);
    static bool Passed(Check[] checks)=>checks.Length>0&&checks.All(x=>x.Ok);
    static string Report(Check[] checks,bool joint,bool voiceEnabled=false){
        var rows=new List<string>();
        foreach(var check in checks){
            rows.Add(Label(check.Kind)+" · "+(check.HttpOk?"доступ подтверждён":"доступ не подтверждён"));
            if(check.Gateway is bool ok)rows.Add("Шлюз Discord (WebSocket) · "+(ok?"получен HELLO":"ответ HELLO не получен"));
        }
        if(joint)rows.AddRange(Media.Except(checks.Select(x=>x.Kind)).Select(kind=>Label(kind)+" · пропущено по правилам клуба"));
        var report=string.Join(". ",rows)+".";
        if(!checks.Any(x=>x.Kind==DesktopApps.Discord))return report;
        return report+(voiceEnabled?" Профиль Discord Voice включён.":"")+(joint?" Вход в аккаунт не проверялся.":"")+" Голосовой канал RTC не проверялся.";
    }
    // An approved Windows service can itself own one winws process. Do not
    // start it over a manual ALT or credit two profiles for one result.
    static int[] ApprovedProcesses(bool running){
        if(ActiveName!=null)throw new InvalidOperationException("Перед запуском утверждённой службы Zapret остановите профиль F5.");
        var ids=ForeignIds();
        if(ids.Length>(running?1:0))
            throw new InvalidOperationException("Обнаружен сторонний профиль Zapret. Остановите его перед запуском утверждённой службы.");
        return ids;
    }
    internal static void BeforeApprovedStart(bool running)=>ApprovedProcesses(running);
    internal static async Task<string> VerifyApproved(string[] targets,CancellationToken ct,Func<bool> allowed){
        ApexNetwork.RequireRegion(allowed);
        CheckPolicy(targets,true);
        var before=ApprovedProcesses(true);
        var checks=await CheckTargets(targets,true,ct);
        ApexNetwork.RequireRegion(allowed);
        CheckPolicy(targets,true);
        if(!before.SequenceEqual(ApprovedProcesses(true)))
            throw new InvalidOperationException("Профиль Zapret изменился во время проверки. Повторите команду.");
        var report=Report(checks,true);
        if(!Passed(checks))throw new InvalidOperationException("Утверждённый профиль Zapret. "+report);
        return "Утверждённый профиль Zapret. "+report;
    }
    static (string? Saved,string[] Preferred) Ranking(string[] targets,AltPlan plan,Func<string,string?> cached){
        var first=cached(targets[0]);
        var left=plan.Preferred(targets[0]);
        if(targets.Length==1)return (first,left);
        var right=plan.Preferred(targets[1]);
        var second=cached(targets[1]);
        var saved=first!=null&&first==second?first:null;
        // Prefer a local match, then joint club hints. If the two shortcuts
        // picked different profiles, still retry both before single-site hints.
        var local=new[]{first,second}.OfType<string>();
        var common=left.Intersect(right);
        if(saved!=null)common=common.Prepend(saved);
        return (saved,common.Concat(local).Concat(left).Concat(right).Distinct().ToArray());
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
    internal readonly record struct ManagedStop(bool WasRunning,bool Cleaned);

    /// <summary>Ожидает выхода процесса, запущенного службой, перед очисткой его пакета. Не завершает процессы по имени или PID.</summary>
    internal static ManagedStop StopManaged(){
        var running=current is {Alive:true};
        End();
        return new(running,ReleasePackage(ref directory,path=>Directory.Delete(path,true)));
    }

    // A loaded driver can keep a file locked after the process has exited. Even a partially
    // removed package must never be reused by the next launch.
    static bool ReleasePackage(ref string? package,Action<string> delete){
        if(package==null)return true;
        var session=Path.GetDirectoryName(package)!;
        package=null;
        try{delete(session);return true;}
        catch(DirectoryNotFoundException){return true;}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException){return false;}
    }

    internal static int OtherProcessCount()=>ForeignIds().Length;
    internal static string Stop()=>NetworkStop.StopProfile();
    static bool VoiceRequired(string[] targets,bool warp)=>!warp&&targets.Contains(DesktopApps.Discord);
    static bool VoiceMode(bool requested,Profile? previous,Func<string,bool> allowed)=>
        requested||previous is {DiscordVoice:true}&&allowed(DesktopApps.Discord);
    static OwnedProcess Start(Profile profile,Func<bool> zapretAllowed){
        var name=profile.Name;
        if(!Profiles.Contains(name)||directory==null)throw new InvalidDataException("Неизвестный профиль.");
        var file=Path.Combine(directory,"general ("+name+").bat");
        var bin=Path.Combine(directory,"bin");
        var info=new ProcessStartInfo(Path.Combine(bin,"winws2.exe")){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=bin};
        foreach(var arg in Arguments(File.ReadAllText(file),Path.Combine(directory,"lua"),profile.DiscordVoice))info.ArgumentList.Add(arg);
        ApexNetwork.RequireRegion(zapretAllowed);
        if(profile.DiscordVoice&&!WebsitePolicyAgent.AllowsMedia(DesktopApps.Discord))
            throw new InvalidOperationException("Discord ограничен правилами клуба.");
        return new(profile,info);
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
        // WARP sometimes probes Discord as a prerequisite. That alone must
        // never enable voice. Preserve an active Discord session on YouTube.
        var previous=current is {Alive:true} active?active.Settings:(Profile?)null;
        bool requested=VoiceRequired(targets,plan.ForWarp);
        bool voice=VoiceMode(requested,previous,WebsitePolicyAgent.AllowsMedia);
        void Guard(){
            cancel.ThrowIfCancellationRequested();
            ct.ThrowIfCancellationRequested();
            ApexNetwork.RequireRegion(zapretAllowed);
            CheckPolicy(targets,joint);
            if(voice&&!requested&&!WebsitePolicyAgent.AllowsMedia(DesktopApps.Discord))
                throw new InvalidOperationException("Изменились правила доступа к Discord.");
            if(!available())throw new InvalidOperationException("Сеанс закрыт, подбор прекращён.");
        }
        Check[] best=[];
        string? bestName=null;
        async Task<bool> Test(OwnedProcess profile){
            Guard();
            if(!profile.Alive||profile.Settings.DiscordVoice!=voice)return false;
            var checks=await CheckTargets(targets,joint,ct);
            Guard();
            if(Foreign())throw new InvalidOperationException("Появился другой профиль. Проверка остановлена.");
            if(!profile.Alive||current!=profile)return false;
            foreach(var check in checks)if(profile.Settings.Covers(check.Kind))plan.Checked(check.Kind,profile.Settings.Name,check.Ok);
            if(bestName==null||checks.Count(x=>x.Ok)>best.Count(x=>x.Ok)){
                best=checks;
                bestName=profile.Settings.Name;
            }
            return Passed(checks);
        }
        string Success(string name){
            foreach(var kind in targets)if(kind!=DesktopApps.Discord||voice)Remember(kind,name);
            return name+" · "+Report(best,joint,voice);
        }
        Guard();
        var target=string.Join(", ",targets.Select(Label));
        progress("Проверка доступа · "+target);
        var foreign=ForeignIds();
        if(foreign.Length>0){
            if(restart)throw new InvalidOperationException("Внешний профиль можно перезапустить только через утверждённую службу.");
            if(joint&&(foreign.Length>1||ActiveName!=null))throw new InvalidOperationException("Активно несколько профилей Zapret. Подбор остановлен.");
            var checks=await CheckTargets(targets,joint,ct);
            Guard();
            if(!foreign.SequenceEqual(ForeignIds()))throw new InvalidOperationException("Внешний профиль изменился во время проверки.");
            var report="Внешний профиль Zapret. "+Report(checks,joint);
            if(Passed(checks))return report;
            throw new InvalidOperationException(report+" Остановите его вручную перед подбором. F5 не изменял его.");
        }
        if(!restart&&current is {Alive:true} running&&await Test(running))return Success(running.Settings.Name);
        if(directory==null){
            using var download=CancellationTokenSource.CreateLinkedTokenSource(ct,cancel);
            try{directory=await ZapretPackageStage.MediaPackage(Root,progress,download.Token);}
            catch(OperationCanceledException) when(cancel.IsCancellationRequested){throw new OperationCanceledException(cancel);}
        }
        Guard();
        var (cached,preferred)=Ranking(targets,plan,Cached);
        if(restart&&previous is {} prior)preferred=preferred.Prepend(prior.Name).Distinct().ToArray();
        bool changing=false;
        try{
            var match=await Select(cached,async name=>{
                Guard();
                if(Foreign())throw new InvalidOperationException("Запущен сторонний сетевой профиль.");
                changing=true;
                End();
                Guard();
                if(Foreign())throw new InvalidOperationException("Появился другой профиль. Проверка остановлена.");
                progress("Проверка · "+target+" · "+name+(restart&&name==previous?.Name?" · перезапуск":cached==name?" · сохранённый профиль":preferred.Contains(name)?" · по результатам клуба":""));
                current=Start(new(name,voice),zapretAllowed);
                await Task.Delay(900,ct);
                return await Test(current);
            },ct,preferred);
            if(match==null)throw new InvalidOperationException("Подходящий профиль Zapret не найден. "+
                (bestName==null?"Не удалось проверить "+target+".":"При проверке "+bestName+" · "+Report(best,joint)));
            return Success(match);
        }catch{
            if(!changing)throw;
            End();
            if(previous is {} restore&&zapretAllowed()&&!Foreign()&&targets.All(WebsitePolicyAgent.AllowsMedia)&&
                (!restore.DiscordVoice||WebsitePolicyAgent.AllowsMedia(DesktopApps.Discord)))current=Start(restore,zapretAllowed);
            else StopManaged();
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
        internal Profile Settings{get;}
        internal int Id=>p.Id;
        internal bool Alive=>!p.HasExited;
        internal OwnedProcess(Profile settings,ProcessStartInfo info){
            Settings=settings;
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
        foreach(var error in new Exception[]{new UnauthorizedAccessException(),new IOException()}){
            string? package=Path.Combine("session-test","package");
            if(ReleasePackage(ref package,_=>throw error)||package!=null||
               !ReleasePackage(ref package,_=>throw new Exception("Retried a discarded package")))
                throw new Exception("Locked profile package was retained");
        }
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
        var separate=Ranking(both,paired,kind=>kind==DesktopApps.Discord?"ALT4":"ALT5");
        if(!ranking.Preferred.SequenceEqual(["ALT6","ALT2","ALT3","ALT8","ALT7"])||
           separate.Saved!=null||!separate.Preferred.SequenceEqual(["ALT2","ALT3","ALT4","ALT5","ALT8","ALT7"]))
            throw new Exception("Joint profile priorities");
        tried.Clear();
        var match=await Select(ranking.Saved,async name=>{
            tried.Add(name);
            var checks=await Probe(both,CancellationToken.None,
                (kind,_)=>Task.FromResult(kind==DesktopApps.Discord||name!="ALT6"),_=>Task.FromResult(name!="ALT2"));
            if(name=="ALT2"&&(checks.Any(x=>!x.HttpOk)||checks.Single(x=>x.Kind==DesktopApps.Discord).Ok||
                !Report(checks,true).Contains("HELLO не получен")))throw new Exception("Gateway failure hidden by updater");
            if(name=="ALT3"&&!Report(checks,true).Contains("получен HELLO"))throw new Exception("Gateway success missing");
            return Passed(checks);
        },CancellationToken.None,ranking.Preferred);
        if(match!="ALT3"||!tried.SequenceEqual(["ALT6","ALT2","ALT3"]))throw new Exception("Partial joint result accepted");
        var split=await Select(null,async name=>Passed(await Probe(both,CancellationToken.None,
            (kind,_)=>Task.FromResult(kind==DesktopApps.Discord?name=="ALT2":name=="ALT3"))),CancellationToken.None);
        if(split!=null)throw new Exception("Results from different profiles were combined");
        var permitted=AllowedTargets(kind=>kind==DesktopApps.Youtube);
        var one=await Probe(permitted,CancellationToken.None,(kind,_)=>kind==DesktopApps.Youtube?
            Task.FromResult(true):throw new Exception("Blocked site probed"),_=>throw new Exception("Blocked Gateway probed"));
        if(!Passed(one)||!Report(one,true).Contains("пропущено")||Report(one,false).Contains("Discord"))
            throw new Exception("Joint policy or individual report");
        try{AllowedTargets(_=>false);throw new Exception("No permitted target");}catch(InvalidOperationException){}
        Console.WriteLine("PASS: same-profile media checks, partial results, shared ranking and club policy");
        const string fixture="call shell\n--name=\"Domain Quic\" ^\n--payload=test ^\n--new ^\n--name=\"Domain TLS\" ^\n--hostlist=untrusted ^\n--payload=test ^\n--new ^\n--name=\"IP TLS\" ^\n--payload=unrelated";
        VoiceSelfTest(fixture);
        var args=Arguments(fixture,"lua",false);
        if(args.Any(x=>x.Contains("shell")||x.Contains("unrelated")||x.Contains("untrusted"))||
            args.Count(x=>x.StartsWith("--hostlist-domains=",StringComparison.Ordinal))!=2)throw new Exception("Media scope");
    }
}
