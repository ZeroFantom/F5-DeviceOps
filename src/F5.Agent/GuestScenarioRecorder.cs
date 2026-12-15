using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using F5.Shared;
using Portal=F5.AgentInternal.GuestPortalUi;

namespace F5.AgentInternal;

// Explicit elevated laboratory recorder, never a global input hook or a guest command.
internal sealed class GuestScenarioRecorder : UserControl,IDisposable {
    readonly Func<bool> permitted;
    readonly ComboBox dialog=new(){ItemsSource=new[]{"Звук Windows","Мышь"},SelectedIndex=0,MinWidth=150,Margin=new(0,0,8,5)};
    readonly TextBox id=new(){Text="sound-recording",MaxLength=48},name=new(){Text="Проверка звука",MaxLength=80},days=new(){Text="7",MaxLength=2};
    readonly TextBox preview=new(){IsReadOnly=true,AcceptsReturn=true,MinHeight=95,MaxHeight=165,TextWrapping=Avalonia.Media.TextWrapping.Wrap};
    readonly TextBlock status=Portal.Text("Выберите окно и начните запись на свободном ПК.",13,Portal.Muted);
    readonly TextBlock emptyChoices=Portal.Text("",13,Portal.Muted);
    readonly TextBlock emptySteps=Portal.Text("До четырёх шагов за три минуты. Нажатие кнопки в окне Windows завершает запись.",13,Portal.Muted);
    readonly ListBox candidates=new(){MinHeight=90,MaxHeight=170},recorded=new(){MinHeight=90,MaxHeight=170};
    readonly List<SignedGuestScenarios.Step> steps=new();
    readonly Button start,inspect,record,finish,export,copy;
    readonly Expander draft=new(){Header="Черновик сценария",HorizontalAlignment=HorizontalAlignment.Stretch};
    readonly DispatcherTimer watch=new(){Interval=TimeSpan.FromMilliseconds(150)};
    readonly Stopwatch elapsed=new();
    static readonly TimeSpan Limit=TimeSpan.FromMinutes(3);
    Process? target;
    GuestWindowExplorer.Snapshot? snapshot;
    GuestWindowExplorer.Candidate[] choices=[];
    string kind="";
    CancellationTokenSource? run;
    bool busy,disposed;

    // Standalone CLI is used when Windows has to elevate a separate process.
    internal static Window CreateWindow(){
        var host=new F5Dialog("Запись гостевого сценария",820,670){WindowStartupLocation=WindowStartupLocation.CenterScreen};
        var recorder=new GuestScenarioRecorder(()=>host.IsVisible&&host.WindowState!=WindowState.Minimized);
        host.Body=recorder;
        host.Closed+=(_,_)=>recorder.Dispose();
        return host;
    }

    internal GuestScenarioRecorder(Func<bool> allowed){
        permitted=allowed;
        AutomationProperties.SetName(dialog,"Системное окно");
        AutomationProperties.SetName(candidates,"Доступные действия");
        AutomationProperties.SetName(recorded,"Записанные шаги");
        AutomationProperties.SetName(preview,"Неподписанный JSON");
        start=Action("Начать запись",Start,true);
        inspect=Action("Исследовать окно",Inspect);
        record=Action("Выполнить и записать шаг",Record,true);
        finish=Ui.Button("Завершить запись");
        finish.Click+=(_,_)=>Finish();
        export=Action("Подготовить JSON",Export);
        copy=Action("Копировать черновик",async()=>{
            if(preview.Text is {Length:>0} text&&TopLevel.GetTopLevel(this)?.Clipboard is {} clipboard){
                await clipboard.SetTextAsync(text);
                if(!disposed)status.Text="Черновик скопирован.";
            }else status.Text="Буфер обмена недоступен.";
        });
        foreach(var field in new[]{id,name,days})field.TextChanged+=(_,_)=>{preview.Text="";UpdateButtons();};
        candidates.SelectionChanged+=(_,_)=>UpdateButtons();
        dialog.SelectionChanged+=(_,_)=>{
            if(id.Text is "sound-recording" or "mouse-recording")id.Text=dialog.SelectedIndex==0?"sound-recording":"mouse-recording";
            if(name.Text is "Проверка звука" or "Проверка мыши")name.Text=dialog.SelectedIndex==0?"Проверка звука":"Проверка мыши";
        };
        var title=Portal.Input("Название",name);
        var duration=Portal.Input("Дней",days);
        Grid.SetColumn(title,1);Grid.SetColumn(duration,2);
        draft.Content=new StackPanel{Spacing=10,Children={
            new Grid{ColumnDefinitions=new("*,*,78"),ColumnSpacing=8,Children={Portal.Input("Идентификатор",id),title,duration}},
            new WrapPanel{Children={export,copy}},preview
        }};
        var available=NeonUi.Section("Доступные действия",new StackPanel{Spacing=8,Children={emptyChoices,candidates,record}});
        var captured=NeonUi.Section("Записанные шаги",new StackPanel{Spacing=8,Children={emptySteps,recorded}});
        var tools=new WrapPanel{Children={dialog,start,inspect,finish}};
        var panel=new StackPanel{Spacing=12,Margin=new(12,6,12,16),Children={
            tools,status,NeonUi.AdaptiveGrid(254,available,captured),draft
        }};
        Content=new ScrollViewer{Content=panel,HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled};
        watch.Tick+=(_,_)=>{
            if(!CanContinue()){
                Finish();
                status.Text="Запись остановлена. Истекло время, окно закрыто или фокус передан другому приложению.";
            }
        };
        DetachedFromVisualTree+=(_,_)=>Dispose();
        UpdateButtons();
    }
    void UpdateButtons(){
        var active=run!=null;
        start.IsVisible=!active;
        finish.IsVisible=inspect.IsVisible=active;
        record.IsVisible=candidates.IsVisible=active&&choices.Length>0;
        emptyChoices.IsVisible=!candidates.IsVisible;
        emptyChoices.Text=!active&&steps.Count>0
            ?"Скопируйте черновик перед новой записью."
            :"Здесь появятся доступные вкладки и кнопки выбранного окна Windows.";
        recorded.IsVisible=steps.Count>0;
        emptySteps.IsVisible=!recorded.IsVisible;
        start.IsEnabled=dialog.IsEnabled=!disposed&&!busy&&!active;
        inspect.IsEnabled=!disposed&&!busy&&active;
        record.IsEnabled=inspect.IsEnabled&&candidates.SelectedIndex>=0&&candidates.SelectedIndex<choices.Length;
        finish.IsEnabled=!disposed&&active;
        finish.Content=busy&&active?"Остановить":"Завершить запись";
        draft.IsVisible=!disposed&&!active&&steps.Count>0;
        export.IsEnabled=draft.IsVisible&&!busy;
        copy.IsEnabled=export.IsEnabled&&!string.IsNullOrEmpty(preview.Text);
    }
    bool Available()=>!disposed&&IsEffectivelyVisible&&IsEffectivelyEnabled&&
        TopLevel.GetTopLevel(this) is Window{IsVisible:true,WindowState:not WindowState.Minimized}&&permitted();
    bool CanContinue(){
        try{
            return run is {IsCancellationRequested:false}&&elapsed.Elapsed<Limit&&target is {HasExited:false} process&&Available()&&
                (TopLevel.GetTopLevel(this) is Window{IsActive:true}||GuestUiAutomation.ForegroundPid()==process.Id);
        }catch{return false;}
    }
    Button Action(string title,Func<Task> work,bool primary=false){
        var b=Ui.ActionButton(title,primary,wrap:true);
        b.Click+=async(_,_)=>{
            if(busy||disposed)return;
            if(!Available()||!GuestWindowExplorer.RecorderDesktop()){
                Finish();
                status.Text="Требуется активный сеанс администратора.";
                return;
            }
            busy=true;UpdateButtons();
            try{await work();}
            catch(GuestUiaIsolation.UncertainException e){Finish();status.Text=e.Message;}
            catch(OperationCanceledException){Finish();status.Text="Запись остановлена.";}
            catch{Finish();status.Text="Действие не подтверждено. Проверьте системное окно.";}
            finally{busy=false;UpdateButtons();}
        };
        return b;
    }
    void Finish(){
        watch.Stop();elapsed.Stop();run?.Cancel();run?.Dispose();run=null;
        target?.Dispose();target=null;snapshot=null;choices=[];candidates.ItemsSource=Array.Empty<string>();
        draft.IsExpanded=!disposed&&steps.Count>0;
        status.Text="Запись завершена. Закройте системное окно вручную.";
        UpdateButtons();
    }
    public void Dispose(){
        if(disposed)return;
        disposed=true;Finish();
        steps.Clear();recorded.ItemsSource=Array.Empty<string>();preview.Text="";
        IsEnabled=false;
    }
    Task Start(){
        if(GuestResources.GameRunning()){status.Text="На ПК запущена игра.";return Task.CompletedTask;}
        if(run!=null||dialog.SelectedIndex is not (0 or 1))return Task.CompletedTask;
        kind=dialog.SelectedIndex==0?"sound":"mouse";
        target=GuestWindowExplorer.Start(kind,recorder:true);
        elapsed.Restart();run=new CancellationTokenSource(Limit);
        steps.Clear();recorded.ItemsSource=Array.Empty<string>();preview.Text="";
        status.Text="Нажмите «Исследовать окно» и вернитесь к открытому окну Windows.";
        watch.Start();
        return Task.CompletedTask;
    }
    // Called on the isolated worker's guard path. UI state and the operation lease are UI-thread only.
    bool Allowed(Process process,CancellationToken token){
        if(token.IsCancellationRequested||!GuestWindowExplorer.RecorderDesktop())return false;
        var reply=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(()=>reply.TrySetResult(!token.IsCancellationRequested&&ReferenceEquals(target,process)&&CanContinue()));
        try{return reply.Task.WaitAsync(TimeSpan.FromSeconds(1),token).GetAwaiter().GetResult();}catch{return false;}
    }
    static string Describe(string type,string text)=>(type=="tab"?"Вкладка":"Кнопка")+" · "+text;
    async Task Inspect(){
        if(target==null||run==null)return;
        var p=target;var ct=run.Token;
        status.Text="Вернитесь в системное окно в течение 8 секунд.";
        var result=await Task.Run(()=>GuestUiaIsolation.InspectRecorder(p,kind,()=>Allowed(p,ct),ct),ct);
        ct.ThrowIfCancellationRequested();
        if(!CanContinue()){Finish();return;}
        snapshot=result;
        choices=snapshot is {Complete:true} s?s.Items.Where(c=>GuestWindowExplorer.SignedChoice(new(c.Kind,c.Name),s)==c&&!c.Selected&&CanAppend(kind,steps,new(c.Kind,c.Name))).ToArray():[];
        candidates.ItemsSource=choices.Select(c=>Describe(c.Kind,c.Name)).ToArray();
        status.Text=choices.Length==0?"Нет однозначных разрешённых действий.":"Выберите действие. В запись попадёт только подтверждённый результат.";
    }
    async Task Record(){
        int index=candidates.SelectedIndex;
        if(target==null||run==null||snapshot==null||index<0||index>=choices.Length)return;
        var p=target;var ct=run.Token;var snap=snapshot;var item=choices[index];var step=new SignedGuestScenarios.Step(item.Kind,item.Name);
        if(!CanAppend(kind,steps,step))return;
        status.Text="Вернитесь в системное окно в течение 8 секунд.";
        var result=await Task.Run(()=>GuestUiaIsolation.InvokeRecorder(p,snap,item,()=>Allowed(p,ct),ct),ct);
        ct.ThrowIfCancellationRequested();
        if(!CanContinue()){Finish();return;}
        snapshot=null;choices=[];candidates.ItemsSource=Array.Empty<string>();
        if(!result.Ok){Finish();status.Text="Шаг не записан. "+result.Message;return;}
        steps.Add(step);recorded.ItemsSource=steps.Select((s,i)=>(i+1)+". "+Describe(s.Kind,s.Name)).ToArray();preview.Text="";
        if(step.Kind=="button"||steps.Count>=GuestScenarioCatalog.MaxSteps)Finish();else status.Text=result.Message+" Повторите исследование для следующего шага.";
    }
    static bool CanAppend(string kind,IReadOnlyList<SignedGuestScenarios.Step> prior,SignedGuestScenarios.Step next)=>prior.Count<GuestScenarioCatalog.MaxSteps&&!prior.Any(s=>s.Kind=="button"||s==next)&&GuestScenarioCatalog.Canonical(kind,next.Kind,next.Name)==next.Name;
    Task Export(){
        if(run!=null||!int.TryParse(days.Text,out var count)||count is <1 or >90){status.Text="Завершите запись и укажите срок 1–90 дней.";return Task.CompletedTask;}
        var now=DateTimeOffset.UtcNow;var draft=new SignedGuestScenarios.Draft(1,(id.Text??"").Trim(),(name.Text??"").Trim(),kind,now,now.AddDays(count),steps.ToArray());
        if(!SignedGuestScenarios.Valid(draft)){status.Text="Проверьте ID, название и записанные шаги.";return Task.CompletedTask;}
        var text=JsonSerializer.Serialize(draft,new JsonSerializerOptions(JsonSerializerDefaults.Web){WriteIndented=true});
        SignedGuestScenarios.ReadDraft(System.Text.Encoding.UTF8.GetBytes(text));preview.Text=text;status.Text="Черновик готов. Скопируйте JSON для отдельного подписания.";return Task.CompletedTask;
    }
    internal static void SelfTest(){
        var tab=new SignedGuestScenarios.Step("tab","Запись");var button=new SignedGuestScenarios.Step("button","Свойства");
        if(!CanAppend("sound",[],tab)||!CanAppend("sound",[tab],button)||CanAppend("sound",[tab],tab)||CanAppend("sound",[button],tab)||CanAppend("mouse",[],tab)||CanAppend("sound",[],new("button","Применить")))throw new InvalidOperationException("Guest scenario recorder contract failed");
        Console.WriteLine("PASS: bounded guest scenario recorder steps, terminal button and duplicates");
    }
}
