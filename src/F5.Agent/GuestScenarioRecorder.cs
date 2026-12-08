using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using F5.Shared;
namespace F5.AgentInternal;

// Explicit elevated laboratory recorder, never a global input hook or a guest command.
internal sealed class GuestScenarioRecorder : Window {
    readonly ComboBox dialog=new(){ItemsSource=new[]{"sound","mouse"},SelectedIndex=0};
    readonly TextBox id=new(){Text="sound-recording",MaxLength=48},name=new(){Text="Проверка звука",MaxLength=80},days=new(){Text="7",MaxLength=2},preview=new(){IsReadOnly=true,AcceptsReturn=true,MinHeight=140,TextWrapping=Avalonia.Media.TextWrapping.Wrap};
    readonly TextBlock status=new(){TextWrapping=Avalonia.Media.TextWrapping.Wrap};
    readonly ListBox candidates=new(){MinHeight=100,MaxHeight=180},recorded=new(){MinHeight=70,MaxHeight=140};
    readonly List<SignedGuestScenarios.Step> steps=new();
    readonly List<Button> actions=new();
    Process? target;GuestWindowExplorer.Snapshot? snapshot;GuestWindowExplorer.Candidate[] choices=[];
    string kind="";CancellationTokenSource? run;Stopwatch? clock;bool busy,terminal;
    internal GuestScenarioRecorder(){
        Title="F5 · Запись гостевого сценария";Width=760;Height=740;MinWidth=550;MinHeight=480;Topmost=true;
        var panel=new StackPanel{Spacing=8,Margin=new Thickness(20)};
        panel.Children.Add(new TextBlock{Text="FlaUI · запись проверенных действий",FontSize=22});
        panel.Children.Add(new TextBlock{Text="Только свободный ПК. Откройте разрешённое окно, исследуйте его, выберите элемент и выполните шаг. Записываются только подтверждённые результаты.",TextWrapping=Avalonia.Media.TextWrapping.Wrap});
        panel.Children.Add(dialog);panel.Children.Add(Action("Начать новую запись",Start));panel.Children.Add(Action("Исследовать окно",Inspect));panel.Children.Add(candidates);panel.Children.Add(Action("Выполнить выбранное действие и записать",Record));
        panel.Children.Add(recorded);panel.Children.Add(Action("Завершить запись",()=>{Finish();return Task.CompletedTask;}));
        var cancel=new Button{Content="Остановить / отменить"};cancel.Click+=(_,_)=>{run?.Cancel();if(!busy)Finish();};panel.Children.Add(cancel);
        panel.Children.Add(new TextBlock{Text="Идентификатор / название / срок в днях"});panel.Children.Add(id);panel.Children.Add(name);panel.Children.Add(days);
        panel.Children.Add(Action("Подготовить неподписанный JSON",Export));panel.Children.Add(preview);
        panel.Children.Add(Action("Копировать черновик",async()=>{if(preview.Text is {Length:>0}&&Clipboard!=null)await Clipboard.SetTextAsync(preview.Text);}));
        foreach(var field in new[]{id,name,days})field.TextChanged+=(_,_)=>preview.Text="";
        panel.Children.Add(status);Content=new ScrollViewer{Content=panel};
        Closing+=(_,ev)=>{if(busy){ev.Cancel=true;run?.Cancel();}};Closed+=(_,_)=>Finish();
    }
    Button Action(string title,Func<Task> work){
        var b=new Button{Content=title,Padding=new Thickness(10,6)};
        b.Click+=async(_,_)=>{if(busy||!GuestWindowExplorer.RecorderDesktop())return;busy=true;foreach(var a in actions)a.IsEnabled=false;try{await work();}catch(GuestUiaIsolation.UncertainException e){Finish();status.Text=e.Message;}catch(OperationCanceledException){Finish();status.Text="Запись остановлена.";}catch{Finish();status.Text="Действие не подтверждено; запись остановлена.";}finally{busy=false;foreach(var a in actions)a.IsEnabled=true;}};
        actions.Add(b);return b;
    }
    void Finish(){run?.Cancel();run?.Dispose();run=null;target?.Dispose();target=null;snapshot=null;choices=[];candidates.ItemsSource=Array.Empty<string>();terminal=true;status.Text="Запись завершена. Подготовьте черновик. Системное окно закройте вручную.";}
    Task Start(){
        if(GuestResources.GameRunning()){status.Text="На ПК запущена игра.";return Task.CompletedTask;}
        Finish();steps.Clear();recorded.ItemsSource=Array.Empty<string>();preview.Text="";kind=(string)dialog.SelectedItem!;terminal=false;
        target=GuestWindowExplorer.Start(kind,recorder:true);run=new CancellationTokenSource(TimeSpan.FromMinutes(3));clock=Stopwatch.StartNew();
        status.Text="Перейдите в открытое системное окно после нажатия «Исследовать окно».";return Task.CompletedTask;
    }
    bool Allowed(Process process,CancellationToken token){
        if(token.IsCancellationRequested||clock==null||clock.Elapsed>=TimeSpan.FromMinutes(3)||!GuestWindowExplorer.RecorderDesktop())return false;
        var reply=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(()=>reply.TrySetResult(!terminal&&ReferenceEquals(target,process)&&(IsActive||GuestUiAutomation.ForegroundPid()==process.Id)));
        try{return reply.Task.WaitAsync(TimeSpan.FromSeconds(1),token).GetAwaiter().GetResult();}catch{return false;}
    }
    async Task Inspect(){
        if(terminal||target==null||run==null){status.Text="Начните новую запись.";return;}
        var p=target;var ct=run.Token;status.Text="Вернитесь в системное окно в течение 8 секунд.";
        snapshot=await Task.Run(()=>GuestUiaIsolation.InspectRecorder(p,kind,()=>Allowed(p,ct),ct),ct);
        choices=snapshot is {Complete:true} s?s.Items.Where(c=>GuestWindowExplorer.SignedChoice(new(c.Kind,c.Name),s)==c&&!c.Selected&&CanAppend(kind,steps,new(c.Kind,c.Name))).ToArray():[];
        candidates.ItemsSource=choices.Select(c=>c.Name+" · "+c.Kind).ToArray();status.Text=choices.Length==0?"Нет однозначных разрешённых действий.":"Выберите действие. Запись произойдёт только после успешного выполнения.";
    }
    async Task Record(){
        int index=candidates.SelectedIndex;if(terminal||target==null||run==null||snapshot==null||index<0||index>=choices.Length)return;
        var p=target;var ct=run.Token;var snap=snapshot;var item=choices[index];var step=new SignedGuestScenarios.Step(item.Kind,item.Name);
        if(!CanAppend(kind,steps,step))return;
        status.Text="Подтверждено администратором. Вернитесь в системное окно в течение 8 секунд.";
        var result=await Task.Run(()=>GuestUiaIsolation.InvokeRecorder(p,snap,item,()=>Allowed(p,ct),ct),ct);
        snapshot=null;choices=[];candidates.ItemsSource=Array.Empty<string>();
        if(!result.Ok){Finish();status.Text="Шаг не записан: "+result.Message;return;}
        steps.Add(step);recorded.ItemsSource=steps.Select(s=>s.Kind+": "+s.Name).ToArray();preview.Text="";
        if(step.Kind=="button"||steps.Count>=GuestScenarioCatalog.MaxSteps)Finish();else status.Text=result.Message+" Повторите исследование для следующего шага.";
    }
    static bool CanAppend(string kind,IReadOnlyList<SignedGuestScenarios.Step> prior,SignedGuestScenarios.Step next)=>prior.Count<GuestScenarioCatalog.MaxSteps&&!prior.Any(s=>s.Kind=="button"||s==next)&&GuestScenarioCatalog.Canonical(kind,next.Kind,next.Name)==next.Name;
    Task Export(){
        if(!terminal||!int.TryParse(days.Text,out var count)||count is <1 or >90){status.Text="Завершите запись и укажите срок 1–90 дней.";return Task.CompletedTask;}
        var now=DateTimeOffset.UtcNow;var draft=new SignedGuestScenarios.Draft(1,(id.Text??"").Trim(),(name.Text??"").Trim(),kind,now,now.AddDays(count),steps.ToArray());
        if(!SignedGuestScenarios.Valid(draft)){status.Text="Проверьте ID, название и записанные шаги.";return Task.CompletedTask;}
        var text=JsonSerializer.Serialize(draft,new JsonSerializerOptions(JsonSerializerDefaults.Web){WriteIndented=true});
        SignedGuestScenarios.ReadDraft(System.Text.Encoding.UTF8.GetBytes(text));preview.Text=text;status.Text="Черновик готов. Скопируйте JSON для независимого подписания. Публикации нет.";return Task.CompletedTask;
    }
    internal static void SelfTest(){
        var tab=new SignedGuestScenarios.Step("tab","Запись");var button=new SignedGuestScenarios.Step("button","Свойства");
        if(!CanAppend("sound",[],tab)||!CanAppend("sound",[tab],button)||CanAppend("sound",[tab],tab)||CanAppend("sound",[button],tab)||CanAppend("mouse",[],tab)||CanAppend("sound",[],new("button","Применить")))throw new InvalidOperationException("Guest scenario recorder contract failed");
        Console.WriteLine("PASS: bounded guest scenario recorder steps, terminal button and duplicates");
    }
}
