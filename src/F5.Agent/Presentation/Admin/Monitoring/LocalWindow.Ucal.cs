using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using Pages = F5.Shared.DeviceOpsDefaults.Agent.Pages;
using Avalonia.Controls;
using Avalonia.Media;
using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class LocalWindow {
    const string UcalLabel="Клавиатура · Redragon Ucal";
    const string UcalMode="local-ucal";
    enum UcalControl { Color,Restore }
    UcalControl? pendingUcal;
    Action<UcalControl>? selectUcal;
    readonly TextBlock keyboardResult=Label("",13,Muted);
    KeyboardProfile? keyboardProfile;
    DateTimeOffset nextKeyboardRestore;
    int keyboardAttempts;
    KeyboardProfile? CurrentKeyboardProfile(){
        var id=cfg?.Id;
        if(!Guid.TryParseExact(id,"N",out _))return null;
        if(keyboardProfile?.Station!=id){
            keyboardProfile=new(folder,id);
            nextKeyboardRestore=default;keyboardAttempts=0;
        }
        return keyboardProfile;
    }

    async Task ResumeKeyboard(string? desired){
        if(CurrentKeyboardProfile() is not {NeedsResume:true} profile||DateTimeOffset.UtcNow<nextKeyboardRestore)return;
        bool Ready()=>LightingPermission(()=>cfg?.Id==profile.Station&&RemoteReady&&!AgentElevated()&&
            active==null&&work==null&&serviceJob==null&&!guest.ActionRunning&&currentTargets?.Keyboard==desired&&
            !testing&&!InteractionOpen&&!automationOpen&&!desktopJobPending&&!transferPending&&!remoteJobPending&&
            lastHeartbeatSuccess is {} last&&DateTimeOffset.UtcNow-last<AgentDefaults.Timing.ActiveHeartbeat)&&
            Automation.Program.DesktopReady();
        if(!Ready())return;
        localBusy=true;
        try{
            var result=await Task.Run(()=>profile.Resume(Ready,lifetime.Token,desired));
            keyboardAttempts=0;nextKeyboardRestore=default;
            if(result.Length>0){
                WriteLog("Redragon Ucal · цвет восстановлен по профилю F5.");
                keyboardResult.Text=result;
                keyboardResult.Foreground=Green;
                journal.Add("local-rgb-applied");
            }
        }catch(OperationCanceledException) when(lifetime.IsCancellationRequested){}
        catch(Exception e) when(e is not OutOfMemoryException){
            // A disconnected keyboard or another model must not receive a frame.
            // Keep the preference for a later login or reconnection.
            if(!Ready())return;
            keyboardAttempts++;
            if(keyboardAttempts==3)journal.Add("rgb-restore-keyboard-failed");
            nextKeyboardRestore=DateTimeOffset.UtcNow.AddSeconds(keyboardAttempts<3?4:120);
            WriteLog("Redragon Ucal · цвет не восстановлен · "+e.GetType().Name);
            keyboardResult.Text=e is InvalidOperationException?e.Message:"Не удалось восстановить цвет клавиатуры.";
            keyboardResult.Foreground=Brush.Parse("#FFAA94");
        }finally{localBusy=false;}
    }

    void ObserveUcalError(){
        if(!Unlocked||localBusy||UcalLighting.LastError is not {} error)return;
        var text="Ошибка устройства. "+error;
        if(keyboardResult.Text==text)return;
        keyboardResult.Text=text;
        keyboardResult.Foreground=Brush.Parse("#FFAA94");
    }

    NativeMenuItem UcalMenu(){
        var options=new NativeMenu();
        void Add(string title,UcalControl control){
            var item=new NativeMenuItem(title);
            item.Click+=(_,_)=>{
                if(exiting||!desktopAvailable||remotePanel.IsVisible||InteractionOpen||automationOpen||
                    guest.AdminChatOpen||testing||transferPending||checkingPin){Reveal();return;}
                // A tray request only selects the control. It never queues an action
                // to be executed after a different operator unlocks the console.
                pendingUcal=control;
                guest.OpenAdministrator?.Invoke();
                if(Unlocked)OpenRequestedUcal();
            };
            options.Items.Add(item);
        }
        Add("Сохранить цвет в F5…",UcalControl.Color);
        Add("Вернуть свой эффект…",UcalControl.Restore);
        return new NativeMenuItem(UcalLabel){Menu=options};
    }

    void OpenRequestedUcal(){
        var requested=pendingUcal;
        pendingUcal=null;
        if(requested==null||testing||transferPending||!Unlocked||exiting)return;
        Navigate(Pages.Lighting);
        pageScroll.Offset=default;
        selectUcal?.Invoke(requested.Value);
    }

    // Local and remote choices share the same per-station preference.
    async Task RunUcal(bool restore,string? hex){
        RequirePin();
        var epoch=lockEpoch;
        var ct=adminActions.Token;
        bool Current()=>!ct.IsCancellationRequested&&Unlocked&&epoch==lockEpoch&&!exiting;
        void ShowResult(string text,bool failed){
            if(!Current())return;
            keyboardResult.Text=text;keyboardResult.Foreground=failed?Brush.Parse("#FFAA94"):Green;
            detail.Text=text;
        }
        if(!restore&&!MaintenanceJobs.Valid(CommandId.RgbPc,hex)){
            ShowResult("Введите цвет в формате #RRGGBB.",true);
            return;
        }
        bool started=false;
        await Local(restore?"Возвращаем эффект клавиатуры":"Меняем цвет клавиатуры",async()=>{
            started=true;
            if(!Current())return;
            keyboardResult.Foreground=Muted;keyboardResult.Text="Проверяем подключение Redragon Ucal…";
            try{
                var profile=CurrentKeyboardProfile()??throw new InvalidOperationException("Не подтверждена регистрация станции.");
                bool Allowed()=>ReadPermission(()=>Current()&&cfg?.Id==profile.Station&&desktopAvailable,ct)&&
                    Automation.Program.DesktopReady();
                var result=await Task.Run(()=>profile.Change(restore?null:hex,!restore,Allowed,ct));
                keyboardAttempts=0;nextKeyboardRestore=default;
                journal.Add("local-rgb-applied");
                ShowResult(result,false);
            }catch(OperationCanceledException)when(ct.IsCancellationRequested){
                keyboardResult.Text="";
            }catch(Exception e)when(e is not OutOfMemoryException){
                journal.Add("local-rgb-failed");
                WriteLog("Redragon Ucal · "+e.GetType().Name);
                var note=e is InvalidOperationException?e.Message:"Проверьте подключение клавиатуры по USB и повторите.";
                ShowResult("Ошибка устройства. "+note,true);
            }
        });
        if(!started)ShowResult("ПК занят другой операцией. Повторите после её завершения.",true);
    }
}
