using Avalonia.Controls;
using Avalonia.Threading;
using F5.Shared;
using Portal=F5.AgentInternal.GuestPortalUi;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience {
    /// <summary>Asks which version to use for this launch. Saving progress requires separate consent.</summary>
    internal async Task<GtaSaveChoice?> ChooseGtaSaveCollision(GuestAccountGrant owner,Func<bool> available){
        if(!OwnsGta(owner)||!available())return null;
        var done=new TaskCompletionSource<GtaSaveChoice?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var personal=Portal.Button("Моё сохранение",primary:true);
        var club=Portal.Button("Клубное сохранение");
        var cancel=Portal.Button("Отменить запуск",quiet:true);
        var line=Portal.Text("",13,Portal.Muted);
        var popup=GtaDialog("СОХРАНЕНИЯ",
            Portal.Text("Какое сохранение открыть?",23,strong:true),
            Portal.Text("Ваш прогресс и «Конец пути» занимают один слот. Выберите версию для этой игры. Пока слот совпадает, F5 будет спрашивать при каждом запуске.",15,Portal.Muted),
            new StackPanel{Spacing=8,Children={personal,club}},
            Portal.Text("Для нового прогресса используйте другой слот. При выборе клубной версии F5 сохранит вашу прежнюю копию и не отправит новый прогресс в профиль.",14,Portal.Muted),
            cancel,line);
        long end=Environment.TickCount64+90_000;
        bool Live()=>!done.Task.IsCompleted&&Environment.TickCount64<end&&OwnsGta(owner)&&available();
        void Choose(GtaSaveChoice choice){if(Live())done.TrySetResult(choice);else done.TrySetResult(null);}
        void Refresh(){
            if(!Live()){done.TrySetResult(null);return;}
            line.Text="До отмены запуска · "+((end-Environment.TickCount64+999)/1000)+" с";
        }
        var poll=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(300)};
        poll.Tick+=(_,_)=>Refresh();
        popup.Closed+=(_,_)=>done.TrySetResult(null);
        cancel.Click+=(_,_)=>done.TrySetResult(null);
        personal.Click+=(_,_)=>Choose(GtaSaveChoice.Personal);
        club.Click+=(_,_)=>Choose(GtaSaveChoice.Club);
        try{
            Refresh();poll.Start();popup.Show();
            var choice=await done.Task;
            return OwnsGta(owner)&&available()?choice:null;
        }finally{poll.Stop();popup.Close();}
    }
}
