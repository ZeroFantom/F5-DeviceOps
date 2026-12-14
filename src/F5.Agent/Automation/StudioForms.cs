using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using F5.Shared;

namespace F5.AgentInternal.Automation;
internal static partial class Program {
    sealed class WorkerWindow : F5Dialog {
        readonly TextBlock state=Ui.Text("Ожидание подтверждения",15);
        readonly ProgressBar indicator=new(){Height=5,IsIndeterminate=true,IsVisible=false};
        readonly ListBox history=new(); readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(500)};
        readonly System.Collections.ObjectModel.ObservableCollection<string> events=new();
        Thread? thread; volatile bool stop,finished; volatile string current="Подготовка…";string shown="";
        public int Result {get;private set;}
        public WorkerWindow(WorkerDemand? demand):base("Автоматизация",680,450){var panel=new Grid{RowDefinitions=new RowDefinitions("Auto,Auto,*,Auto"),Margin=new Thickness(20)};panel.Children.Add(state);Grid.SetRow(indicator,1);panel.Children.Add(indicator);history.ItemsSource=events;Grid.SetRow(history,2);panel.Children.Add(history);var buttons=new StackPanel{Orientation=Orientation.Horizontal};var halt=Ui.Button("Завершить после задания");halt.Click+=(_,_)=>RequestStop();buttons.Children.Add(halt);Grid.SetRow(buttons,3);panel.Children.Add(buttons);Body=panel;
            if(demand!=null)state.Text="Автозапуск FlaUI для одного задания";
            Opened+=async(_,_)=>{if(demand==null&&!await Ui.Confirm(this,"Оставить Worker включённым для последующих заданий этого сеанса?")){finished=true;Close();return;}thread=new Thread(()=>{try{Result=WorkerLoop(()=>stop,s=>current=s,demand);}catch{Result=3;current="Ошибка автоматизации. Проверьте локальный журнал и установщик.";ComponentEventSpool.Add(Root,"worker","worker-review");}finally{if(Result==0)current="Автоматизация остановлена";finished=true;}}){IsBackground=false};thread.SetApartmentState(ApartmentState.STA);thread.Start();timer.Start();};
            timer.Tick+=(_,_)=>{if(shown!=current){shown=current;events.Add(DateTime.Now.ToString("HH:mm:ss")+"  "+shown);while(events.Count>200)events.RemoveAt(0);}state.Text=(stop&&!finished?"Завершение после текущего задания.\n":"")+current;indicator.IsVisible=!finished&&!current.StartsWith("Готов");if(finished){halt.Content="Закрыть";if(stop||demand!=null)Close();}};
            Closing+=(_,e)=>{if(!finished&&thread!=null){e.Cancel=true;RequestStop();}};Closed+=(_,_)=>timer.Stop();
        }
        void RequestStop(){if(finished){Close();return;}stop=true;state.Text="Завершение после текущего задания…";}
    }
    sealed class StudioWindow : F5Dialog {
        readonly ComboBox kind=new(){ItemsSource=new[]{"update-nvidia-driver","update-nvidia-app","update-ghub","update-steam"}.Concat(LauncherWorkflow.Products.Select(x=>"update-launcher-"+x.Key)).ToArray(),SelectedIndex=0,MinWidth=215};readonly ListBox steps=new();readonly TextBlock meta=Ui.Text("Выберите установщик или JSON");readonly ProgressBar indicator=new(){Height=5,IsIndeterminate=true,IsVisible=false};readonly WrapPanel actions=new();
        RecordedScenario? scenario;bool busy;
        public StudioWindow():base("Редактор сценариев",920,620){var p=new Grid{RowDefinitions=new RowDefinitions("Auto,Auto,*,Auto"),Margin=new Thickness(20)};p.Children.Add(meta);actions.Children.Add(kind);Add("Новая запись",NewRecord);Add("Открыть / импорт",Import);Add("↑ Выше",()=>{Move(-1);return Task.CompletedTask;});Add("↓ Ниже",()=>{Move(1);return Task.CompletedTask;});Add("Удалить шаг",DeleteStep);Add("Утвердить локально",Save);Add("Экспорт JSON",Export);Grid.SetRow(actions,1);p.Children.Add(actions);Grid.SetRow(steps,2);p.Children.Add(steps);Grid.SetRow(indicator,3);p.Children.Add(indicator);Body=p;Closing+=(_,e)=>{if(busy)e.Cancel=true;};Render();}
        void Add(string name,Func<Task> run){var b=Ui.Button(name);b.Click+=async(_,_)=>{if(busy)return;busy=true;actions.IsEnabled=false;indicator.IsVisible=true;try{await run();}catch(Exception e){await Ui.Notice(this,e.Message);if(File.Exists(Path.Combine(Queue,"studio.claim"))){ComponentEventSpool.Add(Root,"worker","worker-review");meta.Text="Незавершённая запись. Требуется ручная проверка.";}}finally{busy=false;actions.IsEnabled=true;indicator.IsVisible=false;}};actions.Children.Add(b);}
        async Task NewRecord(){var path=await Ui.Pick(this,"Официальный установщик (*.exe)|*.exe");if(path==null)return;var recorded=await Record(this,(string)kind.SelectedItem!,path);if(recorded!=null){scenario=recorded;Render();await Ui.Notice(this,"Проверьте установленную версию вручную. Затем утвердите последовательность.");}}
        async Task Import(){var path=await Ui.Pick(this,"Сценарий JSON (*.json)|*.json");if(path==null)return;scenario=ReadExternal(path);kind.SelectedItem=scenario.Kind;Render();}
        void Render(int selected=-1){if(scenario==null){steps.ItemsSource=Array.Empty<string>();meta.Text="Выберите производителя и официальный установщик или откройте JSON.";return;}meta.Text=$"{scenario.Kind} · {scenario.Steps.Length} шагов\nSHA-256: {scenario.Sha256}";steps.ItemsSource=scenario.Steps.Select((x,i)=>$"{i+1:00}  {x.Name}  ·  {x.Window}  ·  ID: {x.AutomationId}").ToArray();if(selected>=0&&selected<scenario.Steps.Length)steps.SelectedIndex=selected;}
        void Move(int delta){if(scenario==null)return;int n=steps.SelectedIndex,m=n+delta;if(n<0||m<0||m>=scenario.Steps.Length)return;var items=scenario.Steps.ToArray();(items[n],items[m])=(items[m],items[n]);scenario=scenario with{Steps=items};Render(m);}
        async Task DeleteStep(){if(scenario==null||steps.SelectedIndex<0||scenario.Steps.Length<=1)return;int n=steps.SelectedIndex;if(!await Ui.Confirm(this,"Удалить выбранный шаг?"))return;scenario=scenario with{Steps=scenario.Steps.Where((_,i)=>i!=n).ToArray()};Render(Math.Min(n,scenario.Steps.Length-1));}
        async Task Save(){if(scenario==null)return;ValidateScenario(scenario);if(!await Ui.Confirm(this,"Утвердить последовательность для указанного SHA-256? Убедитесь, что установщик завершился корректно."))return;Directory.CreateDirectory(ScenarioDir);InstallerProtocol.Write(ScenarioPath(scenario.Kind,scenario.Sha256),scenario);ComponentEventSpool.Add(Root,"worker","studio-saved");await Ui.Notice(this,"Локальный сценарий утверждён.");}
        async Task Export(){if(scenario==null)return;ValidateScenario(scenario);var path=await Ui.Save(this,"Сценарий JSON (*.json)|*.json",scenario.Kind+".json");if(path==null)return;InstallerProtocol.Write(path,scenario);await Ui.Notice(this,"Файл экспортирован. Для использования на других ПК опубликуйте его с отдельным одобрением в веб-панели.");}
    }
    static async Task<int> ChooseButton(Window owner,RecordedStep[] candidates,int count,Func<int> watch){
        var window=new F5Dialog($"Запись · шагов: {count} / 40",780,440);var p=new Grid{RowDefinitions=new RowDefinitions("*,Auto"),Margin=new Thickness(18)};var list=new ListBox{ItemsSource=candidates.Select(c=>$"{c.Name} · {c.Window} · ID: {c.AutomationId}").ToArray()};p.Children.Add(list);var buttons=new WrapPanel();int result=-1;var invoke=Ui.Button("Выполнить и записать");invoke.IsEnabled=false;list.SelectionChanged+=(_,_)=>invoke.IsEnabled=list.SelectedIndex>=0;invoke.Click+=(_,_)=>{if(list.SelectedIndex>=0){result=list.SelectedIndex+1;window.Close();}};var refresh=Ui.Button("Обновить список");refresh.Click+=(_,_)=>{result=0;window.Close();};var cancel=Ui.Button("Прекратить запись");cancel.Click+=(_,_)=>window.Close();buttons.Children.Add(invoke);buttons.Children.Add(refresh);buttons.Children.Add(cancel);Grid.SetRow(buttons,1);p.Children.Add(buttons);window.Body=p;
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};timer.Tick+=(_,_)=>{try{var r=watch();if(r!=1){result=r;window.Close();}}catch{result=-1;window.Close();}};window.Opened+=(_,_)=>timer.Start();window.Closed+=(_,_)=>timer.Stop();await window.ShowDialog(owner);return result;
    }
}
