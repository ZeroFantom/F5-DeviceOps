using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using F5.Shared;

namespace F5.AgentInternal;

/// <summary>Только активный тестовый экран. Никаких глобальных hooks, текста, истории или фонового сбора.</summary>
internal sealed class PeripheralTestCounters {
    internal record Count(int Presses,int Releases,int RapidRepeats);
    readonly Dictionary<string,Count> counts=new(StringComparer.Ordinal);
    readonly HashSet<string> down=new(StringComparer.Ordinal);
    readonly Dictionary<string,long> released=new(StringComparer.Ordinal);
    internal IReadOnlyDictionary<string,Count> Counts=>counts;
    internal void Press(string control,long now){
        if(!counts.ContainsKey(control)&&counts.Count>=256)return;
        if(!down.Add(control))return; // suppress keyboard autorepeat
        var c=counts.GetValueOrDefault(control,new Count(0,0,0));
        bool rapid=released.TryGetValue(control,out var last)&&now>=last&&now-last<=30;
        counts[control]=c with{Presses=c.Presses+1,RapidRepeats=c.RapidRepeats+(rapid?1:0)};
    }
    internal void Release(string control,long now){
        if(!down.Remove(control))return;
        if(counts.TryGetValue(control,out var c)){counts[control]=c with{Releases=c.Releases+1};released[control]=now;}
    }
    internal void ResetHeld(){down.Clear();released.Clear();}
    internal void Reset(){ResetHeld();counts.Clear();}
    internal bool IsHeld(string control)=>down.Contains(control);
    internal static void SelfTest(){
        var x=new PeripheralTestCounters();x.Press("A",0);x.Press("A",1);x.Release("A",20);x.Press("A",25);x.Release("A",26);
        if(x.Counts["A"]!=new Count(2,2,1))throw new Exception("Peripheral counters autorepeat");
        x.ResetHeld();x.Release("A",30);x.Press("A",31);
        if(x.Counts["A"]!=new Count(3,2,1))throw new Exception("Peripheral counters reset");
        x.Reset();x.Release("A",32);if(x.Counts.Count!=0||x.IsHeld("A"))throw new Exception("Peripheral counters clear");
        x.Press("A",33);if(x.Counts["A"]!=new Count(1,0,0))throw new Exception("Peripheral counters clean retest");
    }
}
internal sealed class PeripheralHealthPanel:UserControl {
    readonly Func<bool> allowed;
    readonly PeripheralTestCounters counters=new();
    readonly Stopwatch clock=Stopwatch.StartNew();
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(250)};
    readonly TextBlock stats=Label(""),audio=Label(""),hint=Label("Нажмите «Начать проверку», затем проверяйте клавиши и кнопки в тестовой области.");
    readonly Border surface;
    readonly PeripheralInputVisual visual=new();
    bool testing,reading,closed,readingHardware;
    long holdStarted=-1;bool holdArmed;string? slippedButton;string holdControl="Мышь: левая";
    readonly PeripheralGuidedChecks guided=new();
    readonly TextBlock wheel=Label("Колесо: не проверено."),motion=Label("Движение: не проверено."),channels=Label("Аудиоканалы: не проверены."),coverage=Label("");
    bool motionActive,playing;int corners;bool motionTest;bool? wheelUpTest,wheelDownTest,holdTest,leftHeard,rightHeard,lastChannel;
    readonly TextBlock hold=Label("Проверка удержания: не начата."),reportPreview=Label(""),reportFeedback=Label("");
    int up,down,left,right,moves;
    static TextBlock Label(string s)=>new(){Text=s,TextWrapping=TextWrapping.Wrap,Foreground=Brush.Parse("#F4F1FF")};
    static Button Btn(string s,Action click){var b=Ui.ActionButton(s,wrap:true);b.Click+=(_,_)=>click();return b;}
    readonly TaskCompletionSource<JobResult> completion=new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task<JobResult> Result=>completion.Task;
    internal void Cancel()=>Finish(new("declined","Локальный тест закрыт без подтверждённого итога."));
    void Finish(JobResult result){
        if(closed)return;
        closed=true;timer.Stop();lastChannel=null;Stop();completion.TrySetResult(result);
    }
    public PeripheralHealthPanel(Func<bool> allowed,bool remote=false){
        this.allowed=allowed;
        var root=new StackPanel{Spacing=10};
        var header=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto"),ColumnSpacing=8};
        header.Children.Add(NeonUi.Text("Локальная проверка устройств",22));
        var back=Btn(remote?"Отменить проверку":"К устройствам",Cancel);Grid.SetColumn(back,1);header.Children.Add(back);
        root.Children.Add(header);
        root.Children.Add(Label(remote?"Проверка по запросу администратора. На сервер отправятся подтверждённая оценка, категории и обозначение проблемной клавиши или кнопки. Проверяйте одно устройство каждого типа.":"Локальный тест: результаты отдельных нажатий не сохраняются и не отправляются. Проверяйте одно устройство каждого типа."));
        root.Children.Add(hint);
        var hardware=Label("Не проверено.");var hardwarePanel=new StackPanel{Spacing=6,Children={Btn("Прочитать дескрипторы",()=>_ = ReadHardware(hardware)),hardware}};
        root.Children.Add(new Expander{Header="Подробности HID / OpenRGB",Content=hardwarePanel});
        surface=new Border{Focusable=true,Background=Brush.Parse("#34304A"),CornerRadius=new CornerRadius(14),MinHeight=150,Padding=new Thickness(20),Child=visual.View};
        bool Active()=>testing&&!closed&&allowed()&&surface.IsFocused;
        void InputKey(KeyEventArgs e,bool pressed){
            if(!Active())return;
            // Keep a keyboard-only exit, while a single Esc, Tab or F-key is a test input.
            if(e.Key==Key.Escape&&e.KeyModifiers.HasFlag(KeyModifiers.Shift)){FinishWheel();Stop();e.Handled=true;return;}
            var name="Клавиша "+e.Key;
            if(pressed)counters.Press(name,clock.ElapsedMilliseconds);else counters.Release(name,clock.ElapsedMilliseconds);
            visual.Event(name,counters,clock.ElapsedMilliseconds);e.Handled=true;
        }
        AddHandler(KeyDownEvent,(_,e)=>InputKey(e,true),RoutingStrategies.Tunnel,handledEventsToo:true);
        AddHandler(KeyUpEvent,(_,e)=>InputKey(e,false),RoutingStrategies.Tunnel,handledEventsToo:true);
        string? ButtonName(PointerEventArgs e)=>e.GetCurrentPoint(surface).Properties.PointerUpdateKind.ToString() switch{
            "LeftButtonPressed" or "LeftButtonReleased"=>"Мышь: левая","RightButtonPressed" or "RightButtonReleased"=>"Мышь: правая","MiddleButtonPressed" or "MiddleButtonReleased"=>"Мышь: средняя","XButton1Pressed" or "XButton1Released"=>"Мышь: боковая 1","XButton2Pressed" or "XButton2Released"=>"Мышь: боковая 2",_=>null};
        long lastHoldRelease=-1;string? lastHoldButton=null;
        surface.PointerPressed+=(_,e)=>{
            if(!testing||!allowed())return;
            surface.Focus();
            if(!Active()||ButtonName(e) is not {} n)return;
            var now=clock.ElapsedMilliseconds;
            var previous=counters.Counts.GetValueOrDefault(n)?.RapidRepeats??0;
            counters.Press(n,now);visual.Event(n,counters,now);
            if(counters.Counts.GetValueOrDefault(n)?.RapidRepeats>previous)hint.Text=n+" · быстрый повтор до 30 мс. Если нажимали один раз, повторите проверку.";
            if(lastHoldButton==n&&lastHoldRelease>=0&&now-lastHoldRelease<=30){
                holdTest=false;slippedButton=n;hold.Text="После длительного удержания зарегистрированы отпускание и повторное нажатие за 30 мс. Повторите для проверки срыва.";
            }
            if(!holdArmed){holdArmed=true;holdControl=n;holdStarted=now;}
        };
        surface.PointerReleased+=(_,e)=>{
            if(!Active()||ButtonName(e) is not {} n)return;
            var now=clock.ElapsedMilliseconds;
            counters.Release(n,now);visual.Event(n,counters,now);
            if(holdArmed&&n==holdControl){
                var duration=now-holdStarted;
                lastHoldRelease=duration>=500?now:-1;lastHoldButton=n;
                if(duration>=5000&&holdTest!=false){holdTest=true;hold.Text="Подтверждено непрерывное удержание 5 секунд.";}
                holdArmed=false;holdStarted=-1;
            }
        };
        surface.PointerMoved+=(_,e)=>{if(!Active())return;if(moves<int.MaxValue)moves++;if(motionActive){var p=e.GetPosition(surface);corners|=PeripheralGuidedChecks.Corner(p.X,p.Y,surface.Bounds.Width,surface.Bounds.Height);motion.Text="Углы: "+System.Numerics.BitOperations.PopCount((uint)corners)+"/4";if(corners==15){motionActive=false;motionTest=true;motion.Text="Четыре угла достигнуты. Проверено движение курсора, не точность сенсора.";}}};
        surface.PointerWheelChanged+=(_,e)=>{if(!Active())return;if(e.Delta.Y>0)up++;if(e.Delta.Y<0)down++;if(e.Delta.X>0)right++;if(e.Delta.X<0)left++;guided.Scroll(e.Delta.X,e.Delta.Y);visual.Scroll(e.Delta.X,e.Delta.Y,clock.ElapsedMilliseconds);if(guided.Direction!=0){var w=guided.Wheel;wheel.Text="Событий в заданном направлении: "+w.Expected+" · обратных: "+w.Opposite+" · горизонтальных: "+w.Horizontal+". Shift+Esc завершает тест. Если намеренно не меняли направление, повторите при обратных событиях.";}e.Handled=true;};
        surface.LostFocus+=(_,_)=>{if(testing){FinishWheel();Stop();}};surface.PointerExited+=(_,_)=>{if(holdArmed)CancelHold();};
        var toggle=Btn("Начать проверку",()=>{
            if(testing)return;
            if(!allowed()||playing)return;
            lastHoldRelease=-1;lastHoldButton=null;counters.ResetHeld();testing=true;surface.Focus();
            hint.Text="Нажимайте клавиши, включая Esc и F1–F12. Для проверки зажима удерживайте любую кнопку мыши 5 секунд. Shift+Esc завершает тест.";
        });

        var testActions=new WrapPanel();testActions.Children.Add(toggle);testActions.Children.Add(Btn("Завершить ввод",()=>{FinishWheel();Stop();}));root.Children.Add(testActions);root.Children.Add(hold);
        var directions=new WrapPanel();
        void WheelStart(int sign){if(!allowed()||playing)return;Stop();testing=true;surface.Focus();guided.Start(sign);wheel.Text=sign>0?"Вращайте только вверх, не менее 10 событий. Shift+Esc — завершить.":"Вращайте только вниз, не менее 10 событий. Shift+Esc — завершить.";}
        directions.Children.Add(Btn("Колесо вверх",()=>WheelStart(1)));directions.Children.Add(Btn("Колесо вниз",()=>WheelStart(-1)));
        directions.Children.Add(Btn("Движение по углам",()=>{if(!allowed()||playing)return;Stop();testing=true;surface.Focus();corners=0;motionActive=true;motion.Text="Проведите курсор по четырём углам тестовой области.";}));
        root.Children.Add(surface);root.Children.Add(new Expander{Header="Колесо и движение",Content=new StackPanel{Spacing=6,Children={directions,wheel,motion}}});
        root.Children.Add(new Expander{Header="Счётчики локального теста",Content=new ScrollViewer{Content=stats,MaxHeight=150}});var audioPanel=new StackPanel{Spacing=8};audioPanel.Children.Add(Label("Аудио · состояние Windows и текущий пик сигнала"));
        audioPanel.Children.Add(Btn("Проверить Mute и сигнал",()=>_ = ReadAudio()));audioPanel.Children.Add(audio);
        audioPanel.Children.Add(Label("Снимите гарнитуру перед первым тестом, установите комфортную громкость вручную. Тихий тон 0,4 с воспроизводится через системный выход; не меняет громкость. Проверьте, что слышен только нужный канал."));
        var stereo=new WrapPanel();stereo.Children.Add(Btn("Левый канал",()=>_ = PlayChannel(true)));stereo.Children.Add(Btn("Правый канал",()=>_ = PlayChannel(false)));stereo.Children.Add(Btn("Слышен только нужный канал",()=>ConfirmChannel(true)));stereo.Children.Add(Btn("Не слышен / слышен неверно",()=>ConfirmChannel(false)));audioPanel.Children.Add(stereo);audioPanel.Children.Add(channels);audioPanel.Children.Add(coverage);
        audioPanel.Children.Add(Label("Пик не является измерением дБ SPL в помещении. Нулевой сигнал может означать тишину, Mute или неактивный поток. Физические переключатели, которые драйвер не сообщает Windows, не определяются. Прослушайте левый/правый каналы вручную."));
        root.Children.Add(new Expander{Header="Гарнитура и микрофон",Content=audioPanel});
        var assessment=new ComboBox{ItemsSource=new[]{"Не завершено","Проверено: замечаний нет","Проверено: есть замечания"},SelectedIndex=0};
        var confirmed=new CheckBox{Content="Я лично проверил устройства и подтверждаю итог. Это оценка оператора, не автоматический диагноз."};
        var note=new TextBox{Watermark="Например: мышь — срыв удержания ЛКМ; клавиатура — залипает пробел",MaxLength=500,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=64};
        var noteLength=NeonUi.Text("0 / 500",12,NeonUi.Muted);
        note.TextChanged+=(_,_)=>noteLength.Text=(note.Text?.Length??0)+" / 500";
        var conclusion=new StackPanel{Spacing=9};
        conclusion.Children.Add(NeonUi.Text("Предпросмотр восьми категорий. Наблюдение части функций не подтверждает исправность всего устройства.",12,NeonUi.Muted));
        conclusion.Children.Add(reportPreview);
        conclusion.Children.Add(Btn("Сбросить результаты и повторить тест",()=>{
            if(playing||!allowed())return;
            Stop();counters.Reset();guided.Stop();up=down=left=right=moves=corners=0;
            slippedButton=null;motionTest=false;wheelUpTest=wheelDownTest=holdTest=leftHeard=rightHeard=lastChannel=null;
            wheel.Text="Колесо: не проверено.";motion.Text="Движение: не проверено.";hold.Text="Проверка удержания: не начата.";channels.Text="Аудиоканалы: не проверены.";
            assessment.SelectedIndex=0;confirmed.IsChecked=false;reportFeedback.Text="Результаты сброшены. Текст заключения оставлен для редактирования.";
            visual.Reset(counters,clock.ElapsedMilliseconds);RefreshReportPreview();
        }));
        conclusion.Children.Add(Label("Итог администратора"));conclusion.Children.Add(assessment);
        conclusion.Children.Add(Label("Заключение (до 500 символов, без данных гостей)"));conclusion.Children.Add(note);conclusion.Children.Add(noteLength);conclusion.Children.Add(confirmed);
        reportFeedback.Foreground=NeonUi.Violet;conclusion.Children.Add(reportFeedback);
        conclusion.Children.Add(Btn(remote?"Передать итог в веб-панель":"Завершить локальную проверку",()=>{
            if(!allowed()||confirmed.IsChecked!=true||assessment.SelectedIndex<1||playing||(counters.Counts.Count==0&&leftHeard==null&&rightHeard==null&&wheelUpTest==null&&wheelDownTest==null&&!motionTest)){reportFeedback.Text="Выполните тест и подтвердите итог.";return;}
            var findings=BuildFindings();
            if(assessment.SelectedIndex==1&&findings.Any(x=>x.State=="attention")){reportFeedback.Text="Есть диагностические замечания. Повторите тест или выберите итог с замечаниями.";return;}
            var explanation=string.Join(" ",(note.Text??"").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
            if(assessment.SelectedIndex==2&&explanation.Length==0){reportFeedback.Text="Опишите устройство и выявленное замечание.";return;}
            if(explanation.Length>500||explanation.Any(char.IsControl)){reportFeedback.Text="Проверьте текст заключения.";return;}
            Finish(new JobResult("completed",assessment.SelectedIndex==1?DiagnosticFindings.PeripheralNoIssue:DiagnosticFindings.PeripheralIssue,findings,explanation.Length==0?null:explanation));
        }));
        root.Children.Add(NeonUi.Section("Заключение администратора",conclusion,"Журнал"));
        RefreshReportPreview();
        Content=root;
        timer.Tick+=(_,_)=>{toggle.IsEnabled=!testing;if(!allowed()){Cancel();return;}visual.Update(counters,clock.ElapsedMilliseconds);RefreshReportPreview();coverage.Text="Выполнено локально: колесо вверх "+Done(wheelUpTest)+", вниз "+Done(wheelDownTest)+", движение "+Done(motionTest)+", удержание одной кнопки "+Done(holdTest)+", левый канал "+Heard(leftHeard)+", правый "+Heard(rightHeard)+". В заключении указывается переключатель, на котором повторился сбой.";if(holdArmed&&holdStarted>=0&&counters.IsHeld(holdControl)&&clock.ElapsedMilliseconds-holdStarted>=5000){hold.Text="5 секунд без зарегистрированного отпускания. Отпустите кнопку.";}stats.Text="Движение: "+moves+" событий · колесо ↑ "+up+" ↓ "+down+" ← "+left+" → "+right+"\n"+string.Join("\n",counters.Counts.OrderBy(x=>x.Key).Select(x=>x.Key+": "+x.Value.Presses+" нажатий / "+x.Value.Releases+" отпусканий · быстрых повторов "+x.Value.RapidRepeats));};
        AttachedToVisualTree+=(_,_)=>{if(!closed)timer.Start();};
        DetachedFromVisualTree+=(_,_)=>Cancel();
    }
    void CancelHold(){if(holdArmed){hold.Text="Тест удержания прерван; повторите в тестовой области.";holdArmed=false;holdStarted=-1;}}
    static string Done(bool? v)=>v==true?"подтверждено":v==false?"замечание":"не подтверждено";
    DiagnosticFinding[] BuildFindings(){
        static string Status(bool? v)=>v==true?"ok":v==false?"attention":"unknown";
        string Input(string prefix){var values=counters.Counts.Where(x=>x.Key.StartsWith(prefix,StringComparison.Ordinal)).Select(x=>x.Value).ToArray();return values.Any(x=>x.RapidRepeats>0)?"attention":values.Any(x=>x.Releases>0)?"ok":"unknown";}
        static string? MouseCode(string? name)=>name switch{
            "Мышь: левая"=>"mouse-left","Мышь: правая"=>"mouse-right","Мышь: средняя"=>"mouse-middle","Мышь: боковая 1"=>"mouse-side1","Мышь: боковая 2"=>"mouse-side2",_=>null};
        string? Repeat(string prefix)=>counters.Counts.Where(x=>x.Key.StartsWith(prefix,StringComparison.Ordinal)&&x.Value.RapidRepeats>0)
            .OrderByDescending(x=>x.Value.RapidRepeats).ThenBy(x=>x.Key,StringComparer.Ordinal).Select(x=>x.Key).FirstOrDefault();
        var key=Repeat("Клавиша ")?["Клавиша ".Length..];
        return [new("keyboard-input",Input("Клавиша "),key!=null&&DiagnosticFindings.ValidControl("keyboard-input",key)?key:null),
            new("mouse-buttons",Input("Мышь: "),MouseCode(Repeat("Мышь: "))),new("button-hold",Status(holdTest),MouseCode(slippedButton)),new("wheel-up",Status(wheelUpTest)),new("wheel-down",Status(wheelDownTest)),new("pointer-movement",Status(motionTest?true:null)),new("audio-left",Status(leftHeard)),new("audio-right",Status(rightHeard))];
    }
    void RefreshReportPreview(){
        string LabelOf(string key)=>key switch{
            "keyboard-input"=>"Клавиатура","mouse-buttons"=>"Кнопки мыши","button-hold"=>"Удержание",
            "wheel-up"=>"Колесо вверх","wheel-down"=>"Колесо вниз","pointer-movement"=>"Движение",
            "audio-left"=>"Левый канал","audio-right"=>"Правый канал",_=>key};
        string StateOf(string state)=>state switch{"ok"=>"наблюдение подтверждено","attention"=>"требует внимания",_=>"не проверено"};
        var findings=BuildFindings();
        var summary=string.Join("\n",findings.Select(f=>LabelOf(f.Key)+(f.Control!=null?" ("+f.Control+")":"")+" · "+StateOf(f.State)));
        if(reportPreview.Text!=summary)reportPreview.Text=summary;
    }
    static string Heard(bool? v)=>v==true?"подтверждён":v==false?"замечание":"не проверен";
    void FinishWheel(){if(guided.Direction==0)return;var w=guided.Wheel;bool? result=w.Opposite>0?false:w.Expected>=10?true:null;if(guided.Direction>0)wheelUpTest=result;else wheelDownTest=result;guided.Stop();wheel.Text="Итог: "+w.Expected+" в заданном направлении, "+w.Opposite+" обратных событий. "+(w.Expected>=10&&w.Opposite==0?"Направление наблюдалось корректно.":"Повторите при необходимости; это не доказанный дефект.");}
    void CancelGuided(){if(guided.Direction!=0){guided.Stop();wheel.Text="Тест колеса прерван.";}if(motionActive){motionActive=false;motion.Text="Тест движения прерван.";}}
    void Stop(){testing=false;CancelGuided();CancelHold();counters.ResetHeld();visual.Update(counters,clock.ElapsedMilliseconds);hint.Text="Тест остановлен. Нажмите «Начать проверку» для продолжения.";}
    async Task PlayChannel(bool left){
        if(playing||closed||!allowed())return;Stop();lastChannel=null;playing=true;
        try{
            var output=await Task.Run(()=>GuestAudio.Meter(false,readPeak:false));
            if(closed||!allowed())return;
            if(output==null||output.Muted||output.Volume>70){channels.Text="Выход недоступен, Mute включён или громкость выше 70%. Проверьте вручную; F5 настройки не меняет.";return;}
            var played=await Task.Run(()=>PeripheralChannelTone.Play(left));
            if(closed||!allowed())return;
            lastChannel=played?left:null;channels.Text=played?"Тон отправлен: "+(left?"левый":"правый")+" канал. Подтвердите, что услышали.":"Не удалось воспроизвести тестовый тон.";
        }catch{if(!closed)channels.Text="Воспроизведение недоступно.";}finally{playing=false;}
    }
    void ConfirmChannel(bool heard){
        if(playing||closed||!allowed()||lastChannel is not {} left)return;
        if(left)leftHeard=heard;else rightHeard=heard;
        lastChannel=null;channels.Text=heard?"Оператор подтвердил правильный канал.":"Оператор отметил замечание. Проверьте баланс, моно, устройство вывода и гарнитуру.";
    }
    async Task ReadHardware(TextBlock target){
        if(readingHardware||closed||!allowed())return;Stop();readingHardware=true;
        target.Text="Чтение дескрипторов без изменения устройства…";
        try{
            var data=await Task.Run(PeripheralDescriptorProbe.Read);
            if(closed||!allowed())return;
            var lines=new List<string>();
            foreach(var d in data.Items){
                var count=d.SerialCandidate==null?0:data.Items.Count(x=>x.SerialCandidate==d.SerialCandidate);
                lines.Add((d.Kind=="mouse"?"Мышь":"Клавиатура")+(d.Model==null?"":" · "+d.Model)+" · VID "+d.Vendor.ToString("X4")+" / PID "+d.Product.ToString("X4")+" · ревизия "+d.Revision.ToString("X4")+
                    " · серийный признак "+(count==1?d.SerialCandidate![..12]+" (кандидат)":count>1?"повторяется":"недоступен"));
            }
            if(data.Incomplete)lines.Add("Часть HID-коллекций недоступна; отсутствие записи не доказывает отсутствие устройства.");
            if(data.Items.Length==0)lines.Add("Поддерживаемые HID-коллекции не подтверждены.");
            if(RgbLocal.OpenRgbExclusive()){
                try{
                    var sdk=await OpenRgbSdk.List();
                    if(closed||!allowed())return;
                    foreach(var d in sdk.Where(x=>x.Public.Type is 5 or 6 or 8)){
                        var serial=d.SerialCandidate;bool unique=serial!=null&&sdk.Count(x=>x.SerialCandidate==serial)==1;
                        lines.Add("OpenRGB · "+d.Public.Vendor+" "+d.Public.Name+" · версия "+(string.IsNullOrWhiteSpace(d.Firmware)?"неизвестна":d.Firmware)+
                            " · серийный признак "+(unique?serial![..12]+" (кандидат)":serial==null?"недоступен":"повторяется"));
                    }
                }catch{lines.Add("OpenRGB: сведения недоступны.");}
            }else lines.Add("OpenRGB: нет эксклюзивного контроллера; SDK не опрашивается этим тестом.");
            lines.Add("Это коллекции и кандидаты идентификаторов, не доказанная физическая уникальность. Счётчики ресурса, аппаратный Mute, DPI и polling rate этим методом не читаются. Данные не отправляются.");
            target.Text=string.Join("\n",lines);
        }catch{if(!closed&&allowed())target.Text="Аппаратные сведения не подтверждены.";}
        finally{readingHardware=false;}
    }
    async Task ReadAudio(){
        if(reading||closed||!allowed())return;reading=true;
        try{
            var data=await Task.Run(()=>(Output:GuestAudio.Meter(false),Mic:GuestAudio.Meter(true)));
            if(closed||!allowed())return;
            string Describe(GuestAudio.MeterReading? r)=>r==null?"недоступно":(r.Muted?"MUTE включён":"MUTE выключен")+" · громкость "+r.Volume+"% · пик "+(r.Peak is {} p?(p*100).ToString("0.#")+"%":"неизвестен");
            audio.Text="Выход по умолчанию: "+Describe(data.Output)+"\nМикрофон связи по умолчанию: "+Describe(data.Mic);
        }finally{reading=false;}
    }
}
