using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using F5.Shared;

namespace F5.AgentInternal;
internal sealed class GuestModel {
    const string Name="qwen2.5-1.5b-instruct", Download="Qwen/Qwen2.5-1.5B-Instruct-GGUF@q4_k_m", Identifier="f5-guest-support";
    static readonly HttpClient Http=new(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){BaseAddress=new Uri("http://127.0.0.1:12344/"),Timeout=TimeSpan.FromSeconds(90)};
    readonly SemaphoreSlim gate=new(1,1);
    bool prepared,mayBeLoaded;
    GuestProfile? loadedProfile;
    internal bool Prepared=>prepared;
    internal bool MayBeLoaded=>mayBeLoaded;
    static string? Cli(){var p=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".lmstudio","bin","lms.exe");return File.Exists(p)?p:null;}
    static async Task<string> Run(string exe,string[] args,TimeSpan timeout,CancellationToken ct){
        var info=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};foreach(var a in args)info.ArgumentList.Add(a);
        using var p=Process.Start(info)??throw new IOException("Не удалось запустить локальный инструмент.");p.StandardInput.Close();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);limit.CancelAfter(timeout);
        var output=p.StandardOutput.ReadToEndAsync(limit.Token);var errors=p.StandardError.ReadToEndAsync(limit.Token);
        try{await p.WaitForExitAsync(limit.Token);var result=await output;await errors;if(p.ExitCode!=0)throw new IOException("Локальная операция завершилась с ошибкой "+p.ExitCode);return result;}
        catch{try{if(!p.HasExited)p.Kill(true);}catch{}throw;}
    }
    static Task<string> Lms(string[] args,TimeSpan timeout,CancellationToken ct)=>Run(Cli()??throw new IOException("LM Studio CLI не обнаружен. Требуется первый запуск LM Studio."),args,timeout,ct);
    public async Task Prepare(Action<string> status,CancellationToken ct){
        await gate.WaitAsync(ct);try{if(prepared)return;
            if(Cli()==null){
                status("Установка LM Studio…");var winget=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Microsoft","WindowsApps","winget.exe");
                if(!File.Exists(winget))throw new IOException("WinGet недоступен. Сообщите администратору.");
                await Run(winget,["install","--id","ElementLabs.LMStudio","--exact","--source","winget","--scope","user","--silent","--disable-interactivity","--accept-package-agreements","--accept-source-agreements"],TimeSpan.FromMinutes(20),ct);
                if(Cli()==null){var app=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","LM Studio","LM Studio.exe");if(File.Exists(app))Process.Start(new ProcessStartInfo(app){UseShellExecute=true});for(var i=0;i<20&&Cli()==null;i++)await Task.Delay(1000,ct);}
            }
            status("Проверка локальной модели…");var models=await Lms(["ls","--json"],TimeSpan.FromSeconds(45),ct);
            if(!models.Contains(Name,StringComparison.OrdinalIgnoreCase)){status("Загрузка модели · около 1 ГБ…");await Lms(["get",Download,"--gguf"],TimeSpan.FromMinutes(40),ct);}
            prepared=true;status("Модель на диске · не загружена");
        }finally{gate.Release();}
    }
    async Task<bool> Loaded(CancellationToken ct){
        var data=await Lms(["ps","--json"],TimeSpan.FromSeconds(20),ct);using var doc=JsonDocument.Parse(data);
        return HasIdentifier(doc.RootElement);
    }
    static bool HasIdentifier(JsonElement element)=>element.ValueKind switch{
        JsonValueKind.String=>element.GetString()==Identifier,
        JsonValueKind.Array=>element.EnumerateArray().Any(HasIdentifier),
        JsonValueKind.Object=>element.EnumerateObject().Any(x=>HasIdentifier(x.Value)),
        _=>false};
    async Task<GuestProfile> Resolve(GuestProfile profile,Action<string> status,CancellationToken ct){
        if(profile.Model==Name)return profile;
        if(GuestResources.GameRunning()||GuestResources.FreeRamMiB()<profile.MinimumRamMiB||await GuestResources.FreeVramMiB(ct)<10240||Cli()==null){status("Повышенный профиль недоступен · стандартный");return GuestProfile.Desktop;}
        try{var list=await Lms(["ls","--json"],TimeSpan.FromSeconds(15),ct);using var json=JsonDocument.Parse(list);if(HasModel(json.RootElement,profile.Model))return profile;}
        catch(OperationCanceledException){throw;}catch{}
        status("Повышенная модель не подготовлена · стандартный профиль");return GuestProfile.Desktop;
    }
    static bool HasModel(JsonElement e,string name)=>e.ValueKind switch{
        JsonValueKind.String=>e.GetString() is {} s&&s.Contains(name,StringComparison.OrdinalIgnoreCase)&&s.Contains("q4_k_m",StringComparison.OrdinalIgnoreCase),
        JsonValueKind.Array=>e.EnumerateArray().Any(x=>HasModel(x,name)),
        JsonValueKind.Object=>e.EnumerateObject().Any(x=>HasModel(x.Value,name)),
        _=>false};
    public async Task Resume(GuestProfile profile,Action<string> status,CancellationToken ct)=>await ResumeCore(await Resolve(profile,status,ct),status,ct);
    async Task ResumeCore(GuestProfile profile,Action<string> status,CancellationToken ct){
        if(profile.Gaming&&!prepared)throw new IOException("Подготовка модели доступна только после выхода из игры.");
        if(!profile.CanLoad(GuestResources.FreeRamMiB())&&(!mayBeLoaded||profile.MustStop(GuestResources.FreeRamMiB())))throw new IOException("Недостаточно свободной оперативной памяти.");
        await Prepare(status,ct);await gate.WaitAsync(ct);try{
            if(!profile.CanLoad(GuestResources.FreeRamMiB())&&(!mayBeLoaded||profile.MustStop(GuestResources.FreeRamMiB())))throw new IOException("Недостаточно свободной оперативной памяти.");
            var already=await Loaded(ct);
            if(already&&loadedProfile!=profile){await Lms(["unload",Identifier],TimeSpan.FromSeconds(25),ct);if(await Loaded(ct))throw new IOException("Выгрузка прежнего профиля не подтверждена.");already=false;mayBeLoaded=false;loadedProfile=null;}
            status("Загрузка модели · "+profile.Name+"…");
            if(!already){
                if(!profile.CanLoad(GuestResources.FreeRamMiB()))throw new IOException("Недостаточно свободной оперативной памяти.");
                var freeVram=profile.Gaming?0:await GuestResources.FreeVramMiB(ct);
                if(profile.Model!=Name&&(GuestResources.GameRunning()||freeVram<10240))throw new IOException("Повышенный профиль больше не безопасен; повторите запрос.");
                var gpu=profile.Gaming?"off":profile.Gpu(freeVram);
                ct.ThrowIfCancellationRequested();mayBeLoaded=true;
                await Lms(["load",profile.Model==Name?Name:profile.Model+"-q4_k_m","--identifier",Identifier,"--gpu",gpu,"--context-length",profile.Context.ToString(System.Globalization.CultureInfo.InvariantCulture),"--ttl",profile.Ttl.ToString(System.Globalization.CultureInfo.InvariantCulture)],TimeSpan.FromMinutes(2),ct);
                loadedProfile=profile;
            }else mayBeLoaded=true;
            if(!await Loaded(ct))throw new IOException("LM Studio не подтвердила загрузку модели.");
            await Lms(["server","start","--bind","127.0.0.1","--port","12344"],TimeSpan.FromSeconds(45),ct);
            using var response=await Http.GetAsync("v1/models",ct);response.EnsureSuccessStatusCode();
            status("Готов к вопросам · "+profile.Name);
        }finally{gate.Release();}
    }
    public async Task Pause(Action<string> status){
        using var ct=new CancellationTokenSource(TimeSpan.FromSeconds(55));await gate.WaitAsync(ct.Token);try{
            if(Cli()!=null&&(mayBeLoaded||prepared)){status("Выгружаем модель…");if(await Loaded(ct.Token))await Lms(["unload",Identifier],TimeSpan.FromSeconds(25),ct.Token);
                if(await Loaded(ct.Token))throw new IOException("Выгрузка не подтверждена.");mayBeLoaded=false;loadedProfile=null;}
            status("Пауза · модель не загружена");
        }finally{gate.Release();}
    }
    public async Task<string> Ask(string question,GuestKnowledge knowledge,GuestProfile profile,Action<string> status,CancellationToken ct){
        profile=await Resolve(profile,status,ct);
        if(question.Length>profile.QuestionChars)return "Пожалуйста, сократите вопрос до "+profile.QuestionChars+" символов.";
        if(GuestPrompt.IsInternal(question))return GuestPrompt.PrivateReply;
        if(GuestPrompt.IsGreeting(question))return GuestPrompt.Greeting;
        var fragments=profile.Fit(GuestPrompt.System,question,Find(question,knowledge));if(fragments.Length==0)return GuestPrompt.UnknownReply;
        await ResumeCore(profile,status,ct);await gate.WaitAsync(ct);try{
            var context=string.Join("\n\n",fragments);
            using var result=await Http.PostAsJsonAsync("v1/chat/completions",new{model=Identifier,temperature=0.1,max_tokens=profile.Output,stream=false,messages=new[]{new{role="system",content=GuestPrompt.System},new{role="user",content="Материалы:\n"+context+"\n\nВопрос: "+question}}},ct);
            result.EnsureSuccessStatusCode();using var doc=JsonDocument.Parse(await result.Content.ReadAsStringAsync(ct));var answer=doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
            return GuestPrompt.CleanAnswer(answer);
        }finally{gate.Release();}
    }
    static string[] Find(string question,GuestKnowledge knowledge){
        static string[] Words(string text)=>Regex.Matches(text.ToLowerInvariant(),@"[\p{L}\p{N}]{4,}").Select(m=>m.Value[..Math.Min(5,m.Length)]).Distinct().Where(x=>x is not ("можно" or "какие" or "какой" or "чтобы" or "почему")).ToArray();
        var tokens=Words(question);
        var chunks=knowledge.Sources.Where(s=>GuestSources.Known(s.Url)&&DateTimeOffset.UtcNow-s.Fetched<TimeSpan.FromHours(48)).SelectMany(s=>s.Text.Split('\n').Where(x=>x.Length>=20).Select(x=>new{source=s.Url,text=x[..Math.Min(650,x.Length)],score=Words(x).Count(w=>tokens.Contains(w))})).Where(x=>x.score>0).OrderByDescending(x=>x.score).Take(20).Select(x=>x.source+"\n"+x.text).ToArray();
        return chunks;
    }
}
