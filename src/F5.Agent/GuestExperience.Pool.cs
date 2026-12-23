using F5.Shared;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience {
    const string PoolAlias="f5-pool-support";
    const string PoolUnavailable="Свободный помощник клуба сейчас недоступен. Попробуйте позже или позовите администратора.";
    static readonly HttpClient poolModel=new(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){
        BaseAddress=new Uri("http://127.0.0.1:1234/"),Timeout=TimeSpan.FromSeconds(60),MaxResponseContentBufferSize=1024*1024
    };
    bool poolEnabled,poolHost,minecraftHost;
    CancellationTokenSource? hostLoop;
    bool PolicyFresh=>!stopping&&DateTimeOffset.UtcNow-policyAt<TimeSpan.FromSeconds(30);
    bool HostAvailable()=>PolicyFresh&&desktopSessionAvailable&&!adminMode&&!GuestSignedIn&&!maintenanceActive&&canAct()&&Automation.Program.DesktopReady();

    void ApplyPool(GuestState state){
        if(poolEnabled!=state.PoolEnabled){
            poolEnabled=state.PoolEnabled;
            active?.Cancel();preparation?.Cancel();extraCancel?.Cancel();attempted=false;
            if(model.MayBeLoaded)_=Suspend();
            if(ask!=null)ask.Content=!AdminChatOpen&&poolEnabled?"В пул клуба":"Отправить";
        }
        if(poolHost!=state.PoolHost||minecraftHost!=state.MinecraftHost)hostLoop?.Cancel();
        poolHost=state.PoolHost;minecraftHost=state.MinecraftHost;
        if((poolHost||minecraftHost)&&hostLoop==null){hostLoop=new();_=RunHost(hostLoop);}
    }

    async Task<string> AskPool(string q,CancellationToken ct){
        if(GuestPrompt.IsInternal(q))return GuestPrompt.PrivateReply;
        if(GuestPrompt.IsGreeting(q))return GuestPrompt.Greeting;
        if(q.Length>500)return "Пожалуйста, сократите вопрос до 500 символов.";
        await RefreshKnowledge();ct.ThrowIfCancellationRequested();
        var ranked=GuestModel.Find(q,knowledge);
        if(GuestPrompt.ConflictingHours(ranked))return GuestPrompt.HoursConflictReply;
        var materials=GuestProfile.Desktop.Fit(GuestPrompt.System,q,ranked);
        if(materials.Length==0)return GuestPrompt.UnknownReply;
        var id=new PoolId(Guid.NewGuid().ToString("N"));
        try{
            using var submitted=await send(HttpMethod.Post,"guest-pool/submit",new PoolQuestion(id.Id,q,materials));
            if(!submitted.IsSuccessStatusCode)return PoolUnavailable;
            var until=DateTimeOffset.UtcNow.AddSeconds(80);
            while(DateTimeOffset.UtcNow<until){
                await Task.Delay(1000,ct);
                using var response=await send(HttpMethod.Post,"guest-pool/read",id);
                if(!response.IsSuccessStatusCode)return PoolUnavailable;
                var reply=await response.Content.ReadFromJsonAsync<PoolReply>(ct);
                if(reply?.State=="completed")return GuestPrompt.CleanAnswer(reply.Answer);
                if(reply?.State is not ("queued" or "running"))return PoolUnavailable;
                if(status!=null)status.Text=reply.State=="queued"?"Ищем свободный ПК клуба…":"Помощник клуба готовит ответ…";
            }
            return PoolUnavailable;
        }finally{
            try{using var cancel=await send(HttpMethod.Post,"guest-pool/cancel",id);}catch(HttpRequestException){}catch(OperationCanceledException){}catch(IOException){}
            if(status!=null&&poolEnabled)status.Text="Помощник клуба";
        }
    }

    async Task RunHost(CancellationTokenSource loop){
        var ct=loop.Token;
        try{
            while(PolicyFresh&&!ct.IsCancellationRequested){
                try{
                    if(minecraftHost){
                        var report=HostAvailable()&&!await Task.Run(GuestResources.GameRunning,ct)?await MinecraftProbe.Observe(ct):null;
                        using var sent=await send(HttpMethod.Post,"pool-worker/minecraft",HostAvailable()&&report!=null?report:new MinecraftStatus("",0,0));
                    }else if(poolHost){
                        var state="occupied";
                        if(HostAvailable()&&!await Task.Run(GuestResources.GameRunning,ct)){
                            state=!GuestProfile.Desktop.CanLoad(GuestResources.FreeRamMiB())?"no-memory":
                                await PoolModelReady(ct)?"ready":"no-model";
                        }
                        ct.ThrowIfCancellationRequested();
                        using var response=await send(HttpMethod.Post,"pool-worker/poll",new PoolWorker(HostAvailable()?state:"occupied"));
                        if(response.StatusCode==HttpStatusCode.OK){
                            var job=await response.Content.ReadFromJsonAsync<PoolAssignment>(ct);
                            if(job!=null&&HostAvailable())await AnswerOnHost(job,ct);
                        }
                    }
                }catch(Exception) when(!ct.IsCancellationRequested){/* A failed probe is retried on the next cycle. */}
                await Task.Delay(minecraftHost?8000:4000,ct);
            }
        }catch(OperationCanceledException){}catch(Exception) when(ct.IsCancellationRequested){}
        finally{loop.Dispose();hostLoop=null;}
    }

    static async Task<bool> PoolModelReady(CancellationToken ct){
        try{
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            using var response=await poolModel.GetAsync("api/v1/models",timeout.Token);
            if(!response.IsSuccessStatusCode)return false;
            using var doc=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token));
            return GuestAiBenchmark.LoadedForSupport(doc.RootElement,PoolAlias);
        }catch(Exception) when(!ct.IsCancellationRequested){return false;}
    }

    async Task AnswerOnHost(PoolAssignment job,CancellationToken ct){
        string? answer=null;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(55));
        var task=GeneratePoolAnswer(job,limit.Token);
        async Task WatchDesktop(){
            while(!limit.IsCancellationRequested){
                await Task.Delay(750,limit.Token);
                if(!HostAvailable()||GuestProfile.Desktop.MustStop(GuestResources.FreeRamMiB())){limit.Cancel();return;}
            }
        }
        var watch=WatchDesktop();
        try{
            while(!task.IsCompleted){
                await Task.WhenAny(task,Task.Delay(4000,limit.Token));
                if(task.IsCompleted)break;
                limit.Token.ThrowIfCancellationRequested();
                if(await Task.Run(GuestResources.GameRunning,ct))break;
                using var response=await send(HttpMethod.Post,"pool-worker/poll",new PoolWorker("running",job.Id));
                if(response.StatusCode!=HttpStatusCode.OK)break;
            }
            if(task.IsCompletedSuccessfully&&HostAvailable()&&!await Task.Run(GuestResources.GameRunning,ct))answer=await task;
        }finally{
            limit.Cancel();try{await watch;}catch(OperationCanceledException){}
            try{await task;}catch{}
            if(!ct.IsCancellationRequested){using var sent=await send(HttpMethod.Post,"pool-worker/result",new PoolResult(job.Id,HostAvailable()?answer:null));}
        }
    }

    static async Task<string?> GeneratePoolAnswer(PoolAssignment job,CancellationToken ct){
        if(GuestPrompt.ConflictingHours(job.Materials))return GuestPrompt.HoursConflictReply;
        var profile=GuestProfile.Desktop;
        var input=GuestProfile.SupportInput(job.Question,job.Materials);
        if(!profile.Fits(GuestPrompt.System,input,profile.Output)||!await PoolModelReady(ct))return null;
        using var response=await poolModel.PostAsJsonAsync("v1/chat/completions",new{
            model=PoolAlias,temperature=0.1,max_tokens=profile.Output,stream=false,
            messages=new[]{new{role="system",content=GuestPrompt.System},new{role="user",content=input}}
        },ct);
        response.EnsureSuccessStatusCode();
        using var doc=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        var answer=GuestModel.CompletionText(doc.RootElement,profile,profile.Output);
        return answer is {Length:>0 and <=4000}?GuestPrompt.CleanAnswer(answer):null;
    }
}
