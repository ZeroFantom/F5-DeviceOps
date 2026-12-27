using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using F5.Shared;
using Portal=F5.AgentInternal.GuestPortalUi;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience {
    // A native slot cannot hold two differing versions. The existing profile remains
    // untouched unless a separate ordinary save consent is subsequently accepted.
    internal async Task<GtaSaveChoice?> ChooseGtaSaveCollision(GuestAccountGrant owner,Func<bool> available){
        if(!OwnsGta(owner)||!available())return null;
        var done=new TaskCompletionSource<GtaSaveChoice?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var popup=WindowBase(480,380,true);
        popup.Title="F5 · GTA 6";
        popup.ShowActivated=false;
        popup.WindowStartupLocation=WindowStartupLocation.CenterScreen;
        var personal=Portal.Button("Моё сохранение (рекомендуем)",primary:true);
        var club=Portal.Button("Клубное сохранение");
        var cancel=Portal.Button("Отменить запуск",quiet:true);
        var line=Portal.Text("",12,Portal.Muted);
        popup.Content=new Border{Background=Portal.Panel,BorderBrush=NeonUi.Line,BorderThickness=new(1),
            CornerRadius=new(18),Padding=new(20),Child=new StackPanel{Spacing=12,Children={
                Portal.Text("GTA 6    /    СОХРАНЕНИЯ",12,Brush.Parse("#71E0C4"),true),
                Portal.Text("Один слот — две версии",23,strong:true),
                Portal.Text("В этом слоте есть ваше сохранение и клубная история «Конец пути». Оба одновременно в игре показать нельзя. Используйте другой слот для нового прогресса. Пока исходный конфликтующий слот в профиле сохранён, выбор потребуется снова; ваши сохранения не удаляются автоматически.",15,Portal.Muted),
                personal,club,
                Portal.Text("Клубная версия не изменит и не загрузит прогресс в ваш профиль в этом запуске.",13,Portal.Muted),
                cancel,line}}};
        popup.SizeToContent=SizeToContent.Height;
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
