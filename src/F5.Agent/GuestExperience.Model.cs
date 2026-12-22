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
    static bool IdleForDownload(){var data=new LastInput{Size=(uint)Marshal.SizeOf<LastInput>()};return GetLastInputInfo(ref data)&&unchecked((uint)Environment.TickCount-data.Tick)>=300000;}
    async Task PrepareExtra(){
        if(extraPreparing||!LanAvailable)return;extraPreparing=true;preparing=true;extraCancel=new();UpdateButtons();
        try{if(!await model.PrepareExtra(profile,ClaimDownload,FinishDownload,receiveModelPart,extraCancel.Token))nextExtraCheck=DateTimeOffset.UtcNow.AddMinutes(30);}catch(OperationCanceledException){nextExtraCheck=DateTimeOffset.UtcNow.AddMinutes(30);}finally{extraCancel.Dispose();extraCancel=null;extraPreparing=false;preparing=false;UpdateButtons();}
    }
    async Task<AiDownloadGrant?> ClaimDownload(string key){try{using var r=await send(HttpMethod.Post,"ai-download/claim",new AiDownloadClaim(key));return r.IsSuccessStatusCode?await r.Content.ReadFromJsonAsync<AiDownloadGrant>():null;}catch{return null;}}
    async Task FinishDownload(string id){try{using var r=await send(HttpMethod.Post,"ai-download/finish",new AiDownloadFinish(id));}catch{/* Reservation expires if acknowledgement is lost. */}}
    bool CanStageLocalModel()=>GuestEntryAvailable&&!poolEnabled&&!GuestSignedIn&&!maintenanceActive&&
        !manualPaused&&!unloading&&IdleForDownload()&&DesktopForeground()&&GuestUiAutomation.GuestDesktop();
    async Task Prepare(){if(!ChatAvailable&&!CanStageLocalModel()){attempted=false;return;}preparing=true;preparation=new();UpdateButtons();try{Set("Подготовка локальной поддержки…");await model.Prepare(Set,preparation.Token);if(LanAvailable)await RefreshKnowledge();}catch(OperationCanceledException){attempted=false;Set("Подготовка приостановлена");}catch(Exception){Set("Подготовка не завершена · повторите в чате или обратитесь к администратору");}finally{preparing=false;preparation.Dispose();preparation=null;UpdateButtons();}}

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
