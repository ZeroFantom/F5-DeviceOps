using F5.Shared;

namespace F5.AgentInternal;

// A temporary effect belongs to this Agent session. Do not put it in the
// persistent lighting targets or replay it automatically after a restart.
internal static class KeyboardLighting {
    const string Apply="rgb-keyboard",Restore="rgb-keyboard-restore";
    internal static bool Command(string kind)=>MaintenanceJobs.KeyboardLight(kind);

    static bool Valid(Job job)=>job is {Kind:Apply or Restore,State:"delivered",Origin:"admin-api",
        MouseAfterGHub:null,BrowserChanges:null,ConfirmNvidiaBundle:false,RestartConsent:null,RestartReason:null,
        GameMaintenanceWindowId:null,GameUpdatePermitAt:null,GameReview:null}&&
        Guid.TryParseExact(job.Id,"N",out _)&&MaintenanceJobs.Valid(job.Kind,job.Color);

    internal static Task<JobResult> Run(Job job,string journal,Func<bool>? permitted,Func<bool>? cancelled,CancellationToken ct){
        if(!Valid(job))return Task.FromResult(new JobResult("declined","Управление клавиатурой доступно только по команде администратора из веб-панели."));
        // Preserve a previously committed outcome even on a cancelled redelivery.
        return DurableJobJournal.Run(journal,job.Id,
            ()=>Execute(job,permitted,cancelled,ct,UcalLighting.Apply,UcalLighting.Restore),
            ()=>job.CancelRequested||cancelled?.Invoke()==true?AgentJobControl.Cancelled():null);
    }

    static async Task<JobResult> Execute(Job job,Func<bool>? permitted,Func<bool>? cancelled,CancellationToken ct,
        Func<string,CancellationToken,Task<string>> apply,Func<CancellationToken,Task<string>> restore){
        try{
            if(job.CancelRequested||cancelled?.Invoke()==true)return AgentJobControl.Cancelled();
            var now=DateTimeOffset.UtcNow;
            if(job.Created<now.AddMinutes(-2)||job.Created>now.AddMinutes(2))
                return new("declined","Срок запуска команды клавиатуры истёк.");
            if(permitted?.Invoke()!=true)return new("declined","Сеанс Windows недоступен или станция занята.");
            ct.ThrowIfCancellationRequested();
            // Shared resolves the attached device afresh before changing it.
            var summary=job.Kind==Apply?await apply(job.Color!,ct):await restore(ct);
            return new("completed",summary);
        }catch(OperationCanceledException) when(cancelled?.Invoke()==true){
            return AgentJobControl.Cancelled("Команда подсветки клавиатуры отменена. Проверьте текущий цвет.");
        }catch(InvalidOperationException e){
            return new("failed",e.Message);
        }catch(Exception){
            return new("failed","Подсветка клавиатуры не подтверждена. Проверьте подключение устройства.");
        }
    }

    internal static void SelfTest(){
        var job=new Job(Guid.NewGuid().ToString("N"),Apply,DateTimeOffset.UtcNow,"delivered",Color:"#00cDEF",Origin:"admin-api");
        var reset=job with{Kind=Restore,Color=null};
        if(!Valid(job)||!Valid(reset))throw new Exception("Keyboard lighting catalog");
        foreach(var bad in new[]{job with{Origin=null},job with{Origin="guest"},reset with{Origin="telegram"},
            job with{State="queued"},job with{Color=null},job with{Color="#00000G"},reset with{Color="#FFFFFF"},
            job with{ConfirmNvidiaBundle=true},job with{BrowserChanges=[]},job with{Kind="rgb-mouse"},job with{Id="bad"}})
            if(Valid(bad))throw new Exception("Keyboard lighting authority");
        int colors=0,resets=0;
        bool fail=false;
        JobResult Test(Job j,bool? allowed=true,bool cancel=false)=>Execute(j,allowed.HasValue?()=>allowed.Value:null,()=>cancel,default,
            (color,_)=>{
                colors++;
                if(fail)throw new InvalidOperationException("unsupported");
                return Task.FromResult(color);
            },_=>{resets++;return Task.FromResult("restored");}).GetAwaiter().GetResult();
        if(Test(job,false).State!="declined"||Test(reset,null).State!="declined"||Test(job,true,true).State!="cancelled"||
           Test(reset with{CancelRequested=true}).State!="cancelled"||Test(job with{Created=job.Created.AddMinutes(-3)}).State!="declined"||
           Test(reset with{Created=job.Created.AddMinutes(3)}).State!="declined"||colors+resets!=0)
            throw new Exception("Keyboard lighting readiness");
        if(Test(job) is not {State:"completed",Summary:"#00cDEF"}||Test(reset) is not {State:"completed",Summary:"restored"}||
           colors!=1||resets!=1)throw new Exception("Keyboard lighting dispatch");
        fail=true;
        if(Test(job) is not {State:"failed",Summary:"unsupported"}||colors!=2||resets!=1)
            throw new Exception("Keyboard lighting device error");
        Console.WriteLine("PASS: temporary keyboard RGB, admin permission, cancellation and restore");
    }
}
