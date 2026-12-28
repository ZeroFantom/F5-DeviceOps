using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using F5.Shared;
using System.Text.Json;

// Only for an installed Logitech client. Never publishes a path, installer,
// command line or UI selector. The service verifies the resulting version.
internal static class GHubClientDispatch {
    sealed record Poll(Job? ServiceJob,string? CancelJobId);
    static readonly JsonSerializerOptions Web=new(JsonSerializerDefaults.Web);
    static Request? pending;

    sealed class Request(Job job,HubClientOffer offer,CancellationToken cancel,Action<string>? progress){
        internal readonly TaskCompletionSource<string> Done=new(TaskCreationOptions.RunContinuationsAsynchronously);
        uint owner;
        int phase;
        bool closed;
        internal void Close(){lock(this)closed=true;}
        internal HubClientOffer? Observe(uint pid,Poll poll,LocalAgentRequest request){
            lock(this){
                if(closed||Done.Task.IsCompleted||cancel.IsCancellationRequested||pid==0||
                   poll.CancelJobId==offer.Id||!offer.Matches(poll.ServiceJob)||poll.ServiceJob!.MouseAfterGHub!=job.MouseAfterGHub)
                    return null;
                if(owner!=0){
                    // A second tray, even after a restart, cannot repeat the operation or acknowledge it.
                    if(owner!=pid)return null;
                    if(request.AppResult is {} receipt&&receipt.Id==offer.Id){
                        if(HubClientOffer.Result(receipt.Code)){
                            Done.TrySetResult(receipt.Code);
                            return null;
                        }
                        // A delayed heartbeat cannot rewind progress or forward arbitrary UI text.
                        int step=receipt.Code switch{HubClientOffer.Checking=>1,HubClientOffer.Downloading=>2,_=>0};
                        if(step>phase){
                            phase=step;
                            progress?.Invoke(step==1?"G HUB · ожидаем ответ на проверку обновлений.":
                                "G HUB · загрузка запрошена. Агент ожидает кнопку установки.");
                        }
                    }
                }
                if(!request.HubSupported){
                    Done.TrySetException(new IOException("Для обновления G HUB нужен новый Agent. Установщик не запускался."));
                    return null;
                }
                if(owner==0&&request.WorkerAvailable!=true){
                    Done.TrySetResult("hub-busy");
                    return null;
                }
                owner=pid;
                return offer;
            }
        }
    }

    // Called only for a successful heartbeat from the installed console Agent.
    internal static HubClientOffer? Observe(uint pid,string body,LocalAgentRequest request){
        if(Volatile.Read(ref pending) is not {} active)return null;
        try{
            return JsonSerializer.Deserialize<Poll>(body,Web) is {} poll?active.Observe(pid,poll,request):null;
        }catch(JsonException){return null;}
    }

    internal static async Task<string> Run(Job job,string digest,CancellationToken cancel,Action<string>? progress=null){
        cancel.ThrowIfCancellationRequested();
        var offer=new HubClientOffer(job.Id,digest);
        if(!offer.Matches(job))throw new InvalidOperationException("Задание проверки G HUB не подтверждено.");
        var request=new Request(job,offer,cancel,progress);
        if(Interlocked.CompareExchange(ref pending,request,null)!=null)
            throw new InvalidOperationException("Проверка G HUB уже выполняется.");
        try{return await request.Done.Task.WaitAsync(TimeSpan.FromMinutes(6),cancel);}
        catch(TimeoutException){throw new TimeoutException("Agent не подтвердил результат G HUB. Проверьте состояние приложения. Повторный запуск не выполнялся.");}
        finally{request.Close();Interlocked.CompareExchange(ref pending,null,request);}
    }

    internal static async Task SelfTest(){
        ClientProcesses.PreparationSelfTest();
        var id=Guid.NewGuid().ToString("N");
        var other=Guid.NewGuid().ToString("N");
        var digest=new string('A',64);
        var job=new Job(id,CommandId.UpdateGhub,DateTimeOffset.UtcNow,State:"delivered",Origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin);
        var agent=new LocalAgentRequest(other,digest,"POST","heartbeat","{}",WorkerAvailable:true,HubSupported:true);
        var offer=new HubClientOffer(id,digest);
        if(!LocalTransport.Valid(agent)||LocalTransport.Valid(agent with{Method="GET",Path="software"})||
           !offer.Matches(job)||(offer with{Sha256="bad"}).Matches(job)||
           new[]{job with{Origin="guest"},job with{State="queued"},job with{CancelRequested=true},
             job with{Color="#123456"},job with{Kind=CommandId.UpdateNvidiaApp},job with{ConfirmNvidiaBundle=true},
             job with{MouseAfterGHub=new(id,"#123456")}}.Any(offer.Matches))
            throw new Exception("G HUB desktop request scope");
        static async Task<T> Frame<T>(T value){
            using var stream=new MemoryStream();
            await LocalTransport.Write(stream,value,default);
            stream.Position=0;
            return await LocalTransport.Read<T>(stream,default);
        }
        static string Body(Job j,string? stop=null)=>JsonSerializer.Serialize(new PollResponse(null,ServiceJob:j,CancelJobId:stop),Web);
        HubClientOffer? Send(Job j,uint pid=42,string? reply=null,string? stop=null)=>Observe(pid,
            Body(j,stop),agent with{AppResult=reply==null?null:new(id,reply)});
        foreach(var j in new[]{job,job with{MouseAfterGHub=new(other,"#123456")}}){
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(3));
            List<string> phases=[];
            var task=Run(j,digest,stop.Token,phases.Add);
            if(Send(j with{Id=other})!=null||Send(j,stop:id)!=null||Send(j,0)!=null||
               j.MouseAfterGHub!=null&&Send(j with{MouseAfterGHub=null})!=null)
                throw new Exception("G HUB wrong job or cancellation accepted");
            // The Agent can be displaying its own progress sheet (AppsStatus=busy).
            var heartbeat=await Frame(agent with{AppsStatus="busy",AppResult=new(id,"current")});
            var body=Body(j);
            var response=await Frame(new LocalAgentReply(200,body,Hub:Observe(42,body,heartbeat)));
            var delivered=JsonSerializer.Deserialize<PollResponse>(response.Body!,Web)?.ServiceJob;
            if(Send(j,43,HubClientOffer.Downloading)!=null||phases.Count!=0||
               Send(j,reply:HubClientOffer.Checking)!=offer||Send(j,reply:HubClientOffer.Downloading)!=offer||
               Send(j,reply:HubClientOffer.Downloading)!=offer||Send(j,reply:HubClientOffer.Checking)!=offer||
               phases.Count!=2||phases[0]==phases[1]||task.IsCompleted)
                throw new Exception("G HUB progress is monotonic, owner-bound and non-terminal");
            if(response.Hub!=offer||!offer.Matches(delivered)||task.IsCompleted||Send(j,43,"install")!=null||
               Send(j,reply:"arbitrary")!=offer||task.IsCompleted||Observe(42,body,heartbeat)!=null||
               await task!="current"||Send(j)!=null)
                throw new Exception("G HUB trusted heartbeat or acknowledgement scope");
        }
        using(var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(3))){
            var blocked=await Frame(agent with{WorkerAvailable=false,AppsStatus="busy"});
            var busy=Run(job,digest,deadline.Token);
            if(Observe(42,Body(job),blocked)!=null)
                throw new Exception("G HUB offered to unavailable desktop");
            // Completion runs asynchronously. Wait for the outcome and for Run's
            // finally to withdraw the pending request before probing for replay.
            var result=await busy;
            if(result!="hub-busy"||Send(job)!=null)
                throw new Exception("G HUB unavailable desktop did not decline and withdraw");
        }
        using var cancel=new CancellationTokenSource();
        var cancelled=Run(job,digest,cancel.Token);
        cancel.Cancel();
        try{await cancelled;throw new Exception("G HUB cancellation ignored");}catch(OperationCanceledException){}
        if(Send(job)!=null)throw new Exception("G HUB desktop offer survived cancellation");
        Console.WriteLine("PASS: G HUB desktop heartbeat, RGB continuation, cancellation and single Agent ownership");
    }
}
