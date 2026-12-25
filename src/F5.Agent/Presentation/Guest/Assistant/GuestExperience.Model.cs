using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience {
    // Обновление знаний, приостановка и восстановление модели.
    DateTimeOffset retryPreparation;
    int preparationFailures;
    internal string? SetupStage=>enabled&&!poolEnabled?model.SetupStage:null;
    async Task PrepareExtra(){
        if(extraPreparing||!LanAvailable)return;extraPreparing=true;preparing=true;extraCancel=new();UpdateButtons();
        try{if(!await model.PrepareExtra(profile,ClaimDownload,FinishDownload,receiveModelPart,extraCancel.Token))nextExtraCheck=DateTimeOffset.UtcNow.AddMinutes(30);}catch(OperationCanceledException){nextExtraCheck=DateTimeOffset.UtcNow.AddMinutes(30);}finally{extraCancel.Dispose();extraCancel=null;extraPreparing=false;preparing=false;UpdateButtons();}
    }
    async Task<AiDownloadGrant?> ClaimDownload(string key){try{using var r=await send(HttpMethod.Post,"ai-download/claim",new AiDownloadClaim(key));return r.IsSuccessStatusCode?await r.Content.ReadFromJsonAsync<AiDownloadGrant>():null;}catch{return null;}}
    async Task FinishDownload(string id){try{using var r=await send(HttpMethod.Post,"ai-download/finish",new AiDownloadFinish(id));}catch{/* Reservation expires if acknowledgement is lost. */}}
    // Only the automatic installer waits for idle resources. Manual requests use ResumeCore.
    bool CanStageLocalModel()=>GuestLeaseAvailable&&!poolEnabled&&!maintenanceActive&&!manualPaused&&!unloading&&
        !profile.Gaming&&(GuestEntryAvailable||ChatAvailable)&&Automation.Program.DesktopReady();
    async Task Prepare(){
        if(!CanStageLocalModel())return;
        preparing=true;preparation=new();UpdateButtons();
        try{
            Set("Подготовка локальной поддержки…");
            await model.Prepare(Set,preparation.Token);
            attempted=true;preparationFailures=0;
            if(LanAvailable)await RefreshKnowledge();
        }catch(OperationCanceledException) when(preparation.IsCancellationRequested){
            attempted=false;Set("Подготовка приостановлена");
        }catch(Exception e){
            attempted=false;
            System.Diagnostics.Trace.TraceWarning("F5 local model preparation: {0}",e.GetType().Name);
            retryPreparation=DateTimeOffset.UtcNow.AddSeconds(Math.Min(300,15<<Math.Min(preparationFailures++,5)));
            Set((model.SetupStage switch {"model-failed"=>"Не удалось загрузить или подтвердить модель Qwen.","download-failed"=>"Не удалось скачать LM Studio.","storage"=>"Недостаточно места для модели.","permissions"=>"Нет разрешения на установку модели.","invalid-package"=>"Пакет установки не прошёл проверку.",_=>"Не удалось подготовить локальный движок."})+" Агент повторит попытку автоматически.");
        }finally{preparing=false;preparation.Dispose();preparation=null;UpdateButtons();}
    }

    async Task RefreshKnowledge(){if(DateTimeOffset.UtcNow-checkedKnowledge<TimeSpan.FromMinutes(15))return;checkedKnowledge=DateTimeOffset.UtcNow;try{using var response=await send(HttpMethod.Get,"guest-knowledge",null);response.EnsureSuccessStatusCode();var next=await response.Content.ReadFromJsonAsync<GuestKnowledge>();if(next!=null){knowledge=next;File.WriteAllText(cache,JsonSerializer.Serialize(next,new JsonSerializerOptions(JsonSerializerDefaults.Web)));}}catch{}}
    async Task Toggle(){if(manualPaused){manualPaused=false;UpdateButtons();if(!expanded||!enabled)return;await Resume();}else{manualPaused=true;UpdateButtons();await Suspend();}}
    async Task Resume(){if(poolEnabled||working||preparing||unloading||!ChatAvailable||!expanded)return;working=true;active=new();UpdateButtons();try{await model.Resume(profile,Set,active.Token);}catch(OperationCanceledException){}catch{Set("Модель недоступна · обратитесь к администратору");manualPaused=true;}finally{working=false;active.Dispose();active=null;UpdateButtons();}}
    Task suspension=Task.CompletedTask;
    Task Suspend(){
        ClearAction();
        return suspension.IsCompleted?suspension=PauseModel():suspension;
    }
    async Task PauseModel(){
        unloading=true;
        active?.Cancel();
        UpdateButtons();
        try{
            if(working){
                var until=DateTime.UtcNow.AddSeconds(15);
                while(working&&DateTime.UtcNow<until)await Task.Delay(100);
            }
            await model.Pause(Set);
        }catch{Set("Выгрузка не подтверждена · сообщите администратору");}
        finally{unloading=false;UpdateButtons();}
    }
}
