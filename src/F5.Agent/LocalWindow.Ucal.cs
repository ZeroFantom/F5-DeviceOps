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
        Add("Временный цвет…",UcalControl.Color);
        Add("Вернуть свой эффект…",UcalControl.Restore);
        return new NativeMenuItem(UcalLabel){Menu=options};
    }

    void OpenRequestedUcal(){
        var requested=pendingUcal;
        pendingUcal=null;
        if(requested==null||testing||transferPending||!Unlocked||exiting)return;
        Navigate("Подсветка");
        pageScroll.Offset=default;
        selectUcal?.Invoke(requested.Value);
    }

    // Only the foreground request belongs to this PIN lease. The SDK owns the
    // temporary effect for the life of Agent. Never register a lighting restore rule.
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
        if(!restore&&!MaintenanceJobs.Valid("rgb-pc",hex)){
            ShowResult("Введите цвет в формате #RRGGBB.",true);
            return;
        }
        bool started=false;
        await Local(restore?"Возвращаем эффект клавиатуры":"Меняем цвет клавиатуры",async()=>{
            started=true;
            if(!Current())return;
            keyboardResult.Foreground=Muted;keyboardResult.Text="Проверяем подключение Redragon Ucal…";
            try{
                var result=restore?await UcalLighting.Restore(ct):await UcalLighting.Apply(hex!,ct);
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
