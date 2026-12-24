using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using F5.Shared;

namespace F5.AgentInternal.Automation;
internal static partial class Program {
    // A non-elevated Agent cannot own controls that approve protected actions.
    // These hosts are used only when Windows had to start a separate elevated UI.
    sealed class WorkerWindow : F5Dialog {
        public int Result {get;private set;}
        public WorkerWindow():base("Автоматизация",680,450){
            var panel=new WorkerPanel();Body=panel;
            Opened+=async(_,_)=>{Result=await panel.Run(this);if(panel.CloseRequested)Close();};
            Closing+=(_,e)=>{if(panel.Running){e.Cancel=true;panel.RequestStop();}};
            panel.Exit=Close;
        }
    }
    sealed class StudioWindow : F5Dialog {
        public StudioWindow():base("Редактор сценариев",920,620){
            var editor=new StudioEditor(this);Body=editor;
            Closing+=(_,e)=>{if(editor.Busy){e.Cancel=true;editor.StopSelection();}};
        }
    }

    internal static async Task Present(LocalWindow owner,string mode,string? recording,CancellationToken cancel){
        if(!CanEmbed()||cancel.IsCancellationRequested)throw new InvalidOperationException("Требуется активный локальный сеанс администратора.");
        using var lease=OpenWorkerLease();
        switch(mode){
            case "--studio":{
                var editor=new StudioEditor(owner);
                await owner.ShowInteractionAsync("Редактор сценариев",editor,cancel:cancel,wide:true,dismissOnDeactivate:false);
                await editor.WhenIdle;
                break;
            }
            case "--worker":{
                var panel=new WorkerPanel();
                panel.Exit=()=>owner.FinishInteraction(panel);
                var visible=owner.ShowInteractionAsync("Автоматизация FlaUI",panel,cancel:cancel,wide:true,dismissOnDeactivate:false);
                if(!visible.IsCompleted){
                    await panel.Run(owner);
                    if(panel.CloseRequested)owner.FinishInteraction(panel);
                }
                await visible;
                break;
            }
            case "--record-window" when Guid.TryParseExact(recording,"N",out _):
                await PresentRecorder(owner,recording!,cancel);
                break;
            default:throw new InvalidOperationException("Неизвестный режим FlaUI.");
        }
    }

    sealed class WorkerPanel : UserControl {
        readonly TextBlock state=Ui.Text("Ожидание подтверждения",15);
        readonly ProgressBar indicator=new(){Height=5,IsIndeterminate=true,IsVisible=false};
        readonly System.Collections.ObjectModel.ObservableCollection<string> events=new();
        readonly Button halt=Ui.Button("Завершить после задания");
        volatile bool stop;
        volatile string current="Подготовка…";
        string shown="";
        internal bool Running {get;private set;}
        internal bool CloseRequested=>stop;
        internal Action? Exit;
        internal WorkerPanel(){
            var panel=new Grid{RowDefinitions=new RowDefinitions("Auto,Auto,*,Auto"),Margin=new Thickness(16),RowSpacing=10};
            var history=new ListBox{ItemsSource=events};
            panel.Children.Add(state);
            Grid.SetRow(indicator,1);panel.Children.Add(indicator);
            Grid.SetRow(history,2);panel.Children.Add(history);
            Grid.SetRow(halt,3);panel.Children.Add(halt);
            halt.Click+=(_,_)=>{if(Running)RequestStop();else Exit?.Invoke();};
            DetachedFromVisualTree+=(_,_)=>RequestStop();
            Content=panel;
        }
        internal void RequestStop(){stop=true;state.Text="Завершение после текущего задания…";}
        void Update(){
            if(shown!=current){shown=current;events.Add(DateTime.Now.ToString("HH:mm:ss")+"  "+shown);while(events.Count>200)events.RemoveAt(0);}
            state.Text=(stop&&Running?"Завершение после текущего задания.\n":"")+current;
            indicator.IsVisible=Running&&!current.StartsWith("Готов",StringComparison.Ordinal);
        }
        internal async Task<int> Run(Window owner){
            if(!await Ui.Confirm(owner,"Разрешить FlaUI выполнять последующие задания в этом сеансе до остановки?")||
               stop||!ProtectedAutomation.Allowed||!this.IsAttachedToVisualTree()||!DesktopReady()){stop=true;return 0;}
            var done=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread=new Thread(()=>{
                try{done.TrySetResult(WorkerLoop(()=>stop||!ProtectedAutomation.Allowed,s=>current=s,null));}
                catch(Exception e) when(e is not OutOfMemoryException){
                    current="Ошибка автоматизации. Проверьте локальный журнал и установщик.";
                    ComponentEventSpool.Add(Root,"worker","worker-review");
                    done.TrySetResult(3);
                }
            }){IsBackground=false};
            thread.SetApartmentState(ApartmentState.STA);
            var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(500)};
            timer.Tick+=(_,_)=>Update();
            Running=true;
            try{
                thread.Start();timer.Start();
                int result=await done.Task;
                if(result==0)current="Автоматизация остановлена";
                return result;
            }finally{
                timer.Stop();Running=false;halt.Content="Закрыть";Update();
            }
        }
    }

    sealed class StudioEditor : UserControl {
        sealed record Product(string Kind,string Title){public override string ToString()=>Title;}
        static readonly Product[] Products=[
            new(CommandId.UpdateNvidiaDriver,"Драйвер NVIDIA"),new(CommandId.UpdateNvidiaApp,"NVIDIA App"),
            new(CommandId.UpdateGhub,"Logitech G HUB"),new(CommandId.UpdateSteam,"Steam"),
            ..LauncherWorkflow.Products.Select(x=>new Product("update-launcher-"+x.Key,x.Name))];
        readonly ComboBox kind=new(){ItemsSource=Products,SelectedIndex=0,MinWidth=215};
        readonly ListBox steps=new();
        readonly TextBlock meta=Ui.Text("");
        readonly ProgressBar indicator=new(){Height=4,IsIndeterminate=true,IsVisible=false};
        readonly WrapPanel actions=new();
        readonly Grid view=new(){RowDefinitions=new("Auto,Auto,*,Auto"),Margin=new Thickness(12),RowSpacing=10};
        readonly Window owner;
        RecordedScenario? scenario;
        TaskCompletionSource? idle;
        TaskCompletionSource<int>? choice;
        internal bool Busy=>idle!=null;
        internal Task WhenIdle=>idle?.Task??Task.CompletedTask;
        internal bool Available=>ProtectedAutomation.Allowed&&this.IsAttachedToVisualTree()&&owner.IsVisible&&owner.WindowState!=WindowState.Minimized&&DesktopReady();
        internal StudioEditor(Window owner){
            this.owner=owner;
            view.Children.Add(meta);actions.Children.Add(kind);
            Add("Новая запись",NewRecord,true);Add("Импорт JSON",Import);
            Add("↑ Выше",()=>Move(-1));Add("↓ Ниже",()=>Move(1));
            Add("Удалить шаг",DeleteStep);Add("Утвердить локально",Save);Add("Экспорт JSON",Export);
            Grid.SetRow(actions,1);view.Children.Add(actions);
            Grid.SetRow(steps,2);view.Children.Add(steps);
            Grid.SetRow(indicator,3);view.Children.Add(indicator);
            Content=view;
            DetachedFromVisualTree+=(_,_)=>StopSelection();
            Render();
        }
        internal void StopSelection()=>choice?.TrySetResult(-1);
        void Add(string name,Func<Task> run,bool primary=false){
            var b=Ui.ActionButton(name,primary);
            b.Click+=async(_,_ )=>{
                if(Busy||!Available)return;
                idle=new(TaskCreationOptions.RunContinuationsAsynchronously);
                actions.IsEnabled=false;indicator.IsVisible=true;
                try{await run();}
                catch(Exception e) when(e is not OutOfMemoryException){
                    if(File.Exists(Path.Combine(Queue,"studio.claim"))){
                        ComponentEventSpool.Add(Root,"worker","worker-review");
                        meta.Text="Незавершённая запись. Требуется ручная проверка.";
                    }
                    if(Available)await Ui.Notice(owner,e.Message);
                }finally{
                    actions.IsEnabled=true;indicator.IsVisible=false;
                    idle.TrySetResult();idle=null;
                }
            };
            actions.Children.Add(b);
        }
        async Task NewRecord(){
            var path=await Ui.Pick(owner,"Официальный установщик (*.exe)|*.exe");
            if(path==null||!Available||kind.SelectedItem is not Product target)return;
            var recorded=await Record(owner,target.Kind,path,()=>Available);
            if(recorded==null||!Available)return;
            scenario=recorded;Render();
            await Ui.Notice(owner,"Проверьте установленную версию вручную. Затем утвердите последовательность.");
        }
        async Task Import(){
            var path=await Ui.Pick(owner,"Сценарий JSON (*.json)|*.json");
            if(path==null||!Available)return;
            scenario=ReadExternal(path);
            kind.SelectedItem=Products.FirstOrDefault(x=>x.Kind==scenario.Kind);Render();
        }
        void Render(int selected=-1){
            if(scenario==null){steps.ItemsSource=Array.Empty<string>();meta.Text="Выберите программу и официальный установщик или откройте JSON.";return;}
            var product=Products.FirstOrDefault(x=>x.Kind==scenario.Kind);
            meta.Text=$"{product?.Title??scenario.Kind} · {scenario.Steps.Length} шагов\nSHA-256: {scenario.Sha256}";
            steps.ItemsSource=scenario.Steps.Select((x,i)=>$"{i+1:00}  {x.Name}  ·  {x.Window}  ·  ID: {x.AutomationId}").ToArray();
            if(selected>=0&&selected<scenario.Steps.Length)steps.SelectedIndex=selected;
        }
        Task Move(int delta){
            int n=steps.SelectedIndex,m=n+delta;
            if(scenario!=null&&n>=0&&m>=0&&m<scenario.Steps.Length){
                var items=scenario.Steps.ToArray();(items[n],items[m])=(items[m],items[n]);
                scenario=scenario with{Steps=items};Render(m);
            }
            return Task.CompletedTask;
        }
        async Task DeleteStep(){
            if(scenario==null||steps.SelectedIndex<0||scenario.Steps.Length<=1)return;
            int n=steps.SelectedIndex;
            if(!await Ui.Confirm(owner,"Удалить выбранный шаг?")||!Available)return;
            scenario=scenario with{Steps=scenario.Steps.Where((_,i)=>i!=n).ToArray()};Render(Math.Min(n,scenario.Steps.Length-1));
        }
        async Task Save(){
            if(scenario==null)return;
            ValidateScenario(scenario);
            if(!await Ui.Confirm(owner,"Утвердить последовательность для указанного SHA-256? Убедитесь, что установщик завершился корректно.")||!Available)return;
            Directory.CreateDirectory(ScenarioDir);
            InstallerProtocol.Write(ScenarioPath(scenario.Kind,scenario.Sha256),scenario);
            ComponentEventSpool.Add(Root,"worker","studio-saved");await Ui.Notice(owner,"Локальный сценарий утверждён.");
        }
        async Task Export(){
            if(scenario==null)return;
            ValidateScenario(scenario);
            var path=await Ui.Save(owner,"Сценарий JSON (*.json)|*.json",scenario.Kind+".json");
            if(path==null||!Available)return;
            InstallerProtocol.Write(path,scenario);
            await Ui.Notice(owner,"Файл экспортирован. Для использования на других ПК опубликуйте его с отдельным одобрением в веб-панели.");
        }

        internal async Task<int> Choose(RecordedStep[] candidates,int count,Func<int> watch){
            if(!Available||choice!=null)return -1;
            var result=choice=new(TaskCreationOptions.RunContinuationsAsynchronously);
            var list=new ListBox{ItemsSource=candidates.Select(c=>$"{c.Name} · {c.Window} · ID: {c.AutomationId}").ToArray()};
            var invoke=Ui.ActionButton("Выполнить и записать",true);
            invoke.IsEnabled=false;
            list.SelectionChanged+=(_,_)=>invoke.IsEnabled=list.SelectedIndex>=0;
            invoke.Click+=(_,_)=>{if(list.SelectedIndex>=0&&Available)result.TrySetResult(list.SelectedIndex+1);};
            var refresh=Ui.Button("Обновить список");
            refresh.Click+=(_,_)=>result.TrySetResult(0);
            var cancel=Ui.Button("Прекратить запись");cancel.Click+=(_,_)=>StopSelection();
            var buttons=new WrapPanel{Children={invoke,refresh,cancel}};
            var panel=new Grid{RowDefinitions=new("Auto,*,Auto"),Margin=new Thickness(12),RowSpacing=10};
            panel.Children.Add(Ui.Text($"● Запись · шагов {count} / 40. Выберите действие в установщике.",17));
            Grid.SetRow(list,1);panel.Children.Add(list);Grid.SetRow(buttons,2);panel.Children.Add(buttons);
            var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
            timer.Tick+=(_,_)=>{
                try{var state=Available?watch():-1;if(state!=1)result.TrySetResult(state);}
                catch{result.TrySetResult(-1);}
            };
            try{Content=panel;timer.Start();list.Focus();return await result.Task;}
            finally{timer.Stop();choice=null;Content=view;}
        }
    }
    static Task<int> ChooseButton(Window owner,RecordedStep[] candidates,int count,Func<int> watch)=>
        owner.GetVisualDescendants().OfType<StudioEditor>().SingleOrDefault()?.Choose(candidates,count,watch)??Task.FromResult(-1);
}
