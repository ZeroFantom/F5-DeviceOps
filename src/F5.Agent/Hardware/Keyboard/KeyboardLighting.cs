using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using F5.Shared;

namespace F5.AgentInternal;

// Only the explicit persist command may create an Agent profile.
internal static class KeyboardLighting {
    const string Apply=CommandId.RgbKeyboard,Persist=CommandId.RgbKeyboardPersist,Restore=CommandId.RgbKeyboardRestore;
    internal static bool Command(string kind)=>MaintenanceJobs.KeyboardLight(kind);

    static bool Valid(Job job)=>job is {Kind:Apply or Persist or Restore,State:"delivered",
        MouseAfterGHub:null,BrowserChanges:null,ConfirmNvidiaBundle:false,ConfirmNvidiaAppTerms:false,RestartConsent:null,RestartReason:null,
        GameMaintenanceWindowId:null,GameDeliveredAt:null,GameUpdatePermitAt:null,GameReview:null}&&
        MaintenanceJobs.KeyboardLightOrigin(job.Kind,job.Origin)&&Guid.TryParseExact(job.Id,"N",out _)&&MaintenanceJobs.Valid(job.Kind,job.Color);

    internal static Task<JobResult> Run(Job job,string journal,Func<bool>? permitted,Func<bool>? cancelled,CancellationToken ct,KeyboardProfile? profile){
        if(!Valid(job))return Task.FromResult(new JobResult("declined","Управление клавиатурой доступно только по команде администратора."));
        // Preserve a previously committed outcome even on a cancelled redelivery.
        return DurableJobJournal.Run(journal,job.Id,
            ()=>profile==null?Task.FromResult(new JobResult("declined","Не подтверждена регистрация станции.")):
                Execute(job,permitted,cancelled,ct,profile.ChangeFromServer),
            ()=>job.CancelRequested||cancelled?.Invoke()==true?AgentJobControl.Cancelled():null);
    }

    static async Task<JobResult> Execute(Job job,Func<bool>? permitted,Func<bool>? cancelled,CancellationToken ct,
        Func<string?,bool,Func<bool>,CancellationToken,Task<string>> change){
        try{
            if(job.CancelRequested||cancelled?.Invoke()==true)return AgentJobControl.Cancelled();
            var now=DateTimeOffset.UtcNow;
            if(job.Created<now.AddMinutes(-2)||job.Created>now.AddMinutes(2))
                return new("declined","Срок запуска команды клавиатуры истёк.");
            if(permitted?.Invoke()!=true)return new("declined","Сеанс Windows недоступен или станция занята.");
            ct.ThrowIfCancellationRequested();
            // Shared resolves the attached device afresh before changing it.
            var summary=await change(job.Color,job.Kind==Persist,()=>cancelled?.Invoke()!=true&&permitted?.Invoke()==true,ct);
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
        var job=new Job(Guid.NewGuid().ToString("N"),Apply,DateTimeOffset.UtcNow,"delivered",Color:"#00cDEF",Origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin);
        var reset=job with{Kind=Restore,Color=null};
        var persistent=job with{Kind=Persist};
        if(!Valid(job)||!Valid(reset)||!Valid(persistent)||!Valid(persistent with{Origin="telegram"}))throw new Exception("Keyboard lighting catalog");
        foreach(var bad in new[]{job with{Origin=null},job with{Origin="guest"},reset with{Origin="telegram"},job with{Origin="telegram"},
            job with{State="queued"},job with{Color=null},job with{Color="#00000G"},reset with{Color="#FFFFFF"},
            persistent with{Color=null},persistent with{Origin="guest"},persistent with{ConfirmNvidiaAppTerms=true},
            job with{ConfirmNvidiaBundle=true},job with{BrowserChanges=[]},job with{Kind=CommandId.RgbMouse},job with{Id="bad"}})
            if(Valid(bad))throw new Exception("Keyboard lighting authority");
        int colors=0,resets=0;
        bool fail=false;
        JobResult Test(Job j,bool? allowed=true,bool cancel=false)=>Execute(j,allowed.HasValue?()=>allowed.Value:null,()=>cancel,default,
            (color,remember,_,_)=>{
                if(color==null){resets++;return Task.FromResult("restored");}
                colors++;
                if(fail)throw new InvalidOperationException("unsupported");
                return Task.FromResult(remember?"saved":color);
            }).GetAwaiter().GetResult();
        if(Test(job,false).State!="declined"||Test(reset,null).State!="declined"||Test(job,true,true).State!="cancelled"||
           Test(reset with{CancelRequested=true}).State!="cancelled"||Test(job with{Created=job.Created.AddMinutes(-3)}).State!="declined"||
           Test(reset with{Created=job.Created.AddMinutes(3)}).State!="declined"||colors+resets!=0)
            throw new Exception("Keyboard lighting readiness");
        if(Test(job) is not {State:"completed",Summary:"#00cDEF"}||Test(reset) is not {State:"completed",Summary:"restored"}||
           colors!=1||resets!=1)throw new Exception("Keyboard lighting dispatch");
        if(Test(persistent) is not {State:"completed",Summary:"saved"})throw new Exception("Keyboard persist dispatch");
        fail=true;
        if(Test(job) is not {State:"failed",Summary:"unsupported"}||colors!=3||resets!=1)
            throw new Exception("Keyboard lighting device error");
        KeyboardProfile.SelfTest().GetAwaiter().GetResult();
        Console.WriteLine("PASS: temporary keyboard RGB, admin permission, cancellation and restore");
    }
}
