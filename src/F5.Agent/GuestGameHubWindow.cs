using System.Globalization;
using System.Net.Http.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using F5.Shared;

namespace F5.AgentInternal;

/// <summary>Гостевой редактор предпочтений и безопасных локальных действий. Без автоматического доступа к конфигам игры.</summary>
internal sealed class GuestGameHubWindow:UserControl,IDisposable {
    internal bool IsActive=>IsEffectivelyVisible&&IsEffectivelyEnabled&&TopLevel.GetTopLevel(this) is Window{IsActive:true};
    Avalonia.Input.Platform.IClipboard? Clipboard=>TopLevel.GetTopLevel(this)?.Clipboard;
    readonly Func<bool> allowed;
    readonly Func<HttpMethod,string,object?,Task<HttpResponseMessage>> send;
    readonly TextBox transferCode=new(){MaxLength=29,Watermark="Одноразовый код переноса"};
    readonly Func<GuestAction,Func<CancellationToken,Task<bool>>,CancellationToken,Task<GuestActionResult>> run;
    readonly CancellationTokenSource lifetime=new();
    readonly GuestGameGuide[] games=GuestGameHubCatalog.Games();
    readonly string[] scales=["Нативное / без указания","Растянуть (вручную)","Сохранить пропорции (вручную)"];
    readonly string[] scaleKeys=["native","stretch","aspect"];
    readonly ComboBox game=new(),scale=new(),mode=new(),target=new();
    readonly TextBox width=new(){MaxLength=4},height=new(){MaxLength=4},hz=new(){MaxLength=3},dpi=new(){MaxLength=5},polling=new(){MaxLength=4},pointer=new(){MaxLength=2},sens=new(){MaxLength=12},targetDpi=new(){Text="800",MaxLength=5};
    readonly TextBox exchange=new(){MaxLength=GuestGameHubCatalog.Limit,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=80,MaxHeight=180};
    readonly TextBlock guide=Label(""),calculation=Label(""),status=Label("Настройки не изменены."),screen=Label("");
    readonly StackPanel form=new(){Spacing=8},confirmation=new(){Spacing=6,IsVisible=false};
    TaskCompletionSource<bool>? decision;
    readonly TabControl tabs=new(){Margin=new(20,0)};
    internal void SetPreparing(bool preparing){
        tabs.IsEnabled=!preparing;
        status.Text=preparing?"Останавливаем помощника…":"";
    }
    bool busy;
    static TextBlock Label(string text,double size=14)=>GuestPortalUi.Text(text,size,size>=18?GuestPortalUi.Ink:GuestPortalUi.Muted,size>=18);
    static Border Card(Control c)=>new(){VerticalAlignment=VerticalAlignment.Top,Child=c,CornerRadius=new(15),Background=GuestPortalUi.Panel,Padding=new(20)};
    static void Field(StackPanel panel,string title,Control control){control.HorizontalAlignment=HorizontalAlignment.Stretch;panel.Children.Add(Label(title));panel.Children.Add(control);}
    static Button Btn(string label,Action action){var b=GuestPortalUi.Button(label);b.Content=GuestPortalUi.Text(label);b.Margin=new(0,0,5,4);b.Click+=(_,_)=>action();return b;}
    Button Work(string label,Func<Task> work)=>Btn(label,async()=>{
        if(busy||lifetime.IsCancellationRequested||!allowed()){status.Text="Нет свежего разрешения гостевого режима либо уже выполняется действие.";return;}
        busy=true;form.IsEnabled=false;
        try{await work();}catch(FieldValidationException e){status.Text=e.Message;}catch(Exception){status.Text="Операция не подтверждена. Проверьте разрешения клуба и подключение. Автоматического повтора нет.";}
        finally{busy=false;form.IsEnabled=true;}
    });
    sealed record ModeChoice(int Width,int Height,int Hz){
        public override string ToString()=>Width+" × "+Height+" · "+Hz+" Гц";
    }
    public GuestGameHubWindow(Func<bool> allowed,Func<HttpMethod,string,object?,Task<HttpResponseMessage>> send,Func<GuestAction,Func<CancellationToken,Task<bool>>,CancellationToken,Task<GuestActionResult>> run,Action back){
        this.allowed=allowed;this.send=send;this.run=run;
        Background=GuestPortalUi.Background;
        var header=GuestPortalUi.AppHeader("Game Hub",back);
        void Section(string name,Control content){
            content.Margin=new(0,10,0,4);
            var view=new ScrollViewer{Content=content,HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled};
            tabs.Items.Add(new TabItem{Header=GuestPortalUi.Text(name,14,strong:true),Padding=new(8,7),Content=view});
        }
        Section("Справочник",BuildGameLibrary());
        var left=new StackPanel{Spacing=8};var right=new StackPanel{Spacing=8};
        game.ItemsSource=games.Select(g=>g.Title).ToArray();game.SelectedIndex=1;Field(left,"Игра",game);left.Children.Add(guide);
        left.Children.Add(NeonUi.IconLabel("Дисплей",Label("Экран",20)));left.Children.Add(screen);Field(left,"Доступные режимы",mode);
        var preset=new ComboBox{ItemsSource=new[]{"1920 × 1080 (16:9)","1440 × 1080 (4:3)","1280 × 960 (4:3)","1024 × 768 (4:3)","1280 × 1024 (5:4)","1080 × 1080 (1:1)","800 × 600 (только игра)"}};
        (int W,int H)[] dimensions=[(1920,1080),(1440,1080),(1280,960),(1024,768),(1280,1024),(1080,1080),(800,600)];
        Field(left,"Игровые разрешения",preset);
        preset.SelectionChanged+=(_,_)=>{if(preset.SelectedIndex>=0&&preset.SelectedIndex<dimensions.Length){var d=dimensions[preset.SelectedIndex];width.Text=d.W.ToString();height.Text=d.H.ToString();}};
        mode.SelectionChanged+=(_,_)=>{if(mode.SelectedItem is ModeChoice m){width.Text=m.Width.ToString();height.Text=m.Height.ToString();hz.Text=m.Hz.ToString();}};
        Field(left,"Желаемая ширина (пиксели)",width);Field(left,"Желаемая высота (пиксели)",height);Field(left,"Частота (0 — текущая)",hz);
        scale.ItemsSource=scales;Field(left,"Предпочтительное масштабирование",scale);
        left.Children.Add(Label("Только режимы драйвера. Подтвердите новый режим за 15 секунд, иначе вернётся предыдущий. Масштабирование настраивается на мониторе или в панели видеокарты."));
        left.Children.Add(Work("Пробно применить режим",ApplyDisplay));
        left.Children.Add(Work("Вернуть сохранённый режим Windows",RestoreDisplay));
        left.Children.Add(Label("Будет предложен сохранённый в Windows режим с подтверждением."));
        right.Children.Add(NeonUi.IconLabel("Мышь",Label("Мышь",20)));Field(right,"DPI (ввод с мыши или программы производителя)",dpi);Field(right,"Polling rate, Гц (предпочтение)",polling);Field(right,"Скорость указателя Windows, 1–20",pointer);
        right.Children.Add(Work("Проверить скорость указателя",ReadPointer));right.Children.Add(Work("Изменить скорость указателя Windows",ApplyPointer));
        right.Children.Add(Work("Выключить ускорение указателя",()=>MouseAction(GuestMouseTuning.AccelerationOff)));
        right.Children.Add(Work("Вернуть исходные параметры мыши F5",()=>MouseAction(GuestMouseTuning.Restore)));
        right.Children.Add(Label("DPI и частота опроса сохраняются только в профиле. Изменения скорости и ускорения Windows отменяйте вручную перед уходом."));
        Field(right,"Чувствительность в игре",sens);target.ItemsSource=games.Where(g=>g.Yaw!=null).Select(g=>g.Title).ToArray();target.SelectedIndex=2;Field(right,"Перенести hipfire в игру",target);Field(right,"DPI целевой мыши",targetDpi);
        right.Children.Add(calculation);
        var diagnostics=new StackPanel{Spacing=8};
        var diagnosticGame=new ComboBox{ItemsSource=game.ItemsSource,SelectedIndex=game.SelectedIndex};
        diagnosticGame.SelectionChanged+=(_,_)=>{if(diagnosticGame.SelectedIndex>=0)game.SelectedIndex=diagnosticGame.SelectedIndex;};
        game.SelectionChanged+=(_,_)=>diagnosticGame.SelectedIndex=game.SelectedIndex;
        diagnostics.Children.Add(Label("Game Doctor",20));Field(diagnostics,"Игра",diagnosticGame);
        var report=new TextBox{IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=120,MaxHeight=280};
        diagnostics.Children.Add(Work("Проверить компьютер",async()=>{if(game.SelectedIndex<0||game.SelectedIndex>=games.Length)return;var result=await run(new(GuestGameDoctor.Action,games[game.SelectedIndex].Id,"Локальная диагностика"),Confirm,lifetime.Token);report.Text=result.Message;status.Text=result.Ok?"Локальная диагностика завершена.":result.Message;}));diagnostics.Children.Add(report);
        diagnostics.Children.Add(Label("Проверка сигнала микрофона (20 секунд)",18));
        diagnostics.Children.Add(Label("Измеряем пики без записи звука. Тест остановится при потере фокуса."));
        var micResult=Label("Тест не запущен.");diagnostics.Children.Add(Work("Начать тест сигнала",()=>CheckMicrophone(micResult)));diagnostics.Children.Add(micResult);
        var export=new StackPanel{Spacing=8};
        export.Children.Add(Label("Игровой паспорт",20));export.Children.Add(Label("Обмен настройками в JSON. Импорт заполняет форму без применения настроек. Сохраните копию у себя."));
        export.Children.Add(exchange);
        var buttons=new WrapPanel();buttons.Children.Add(Work("Экспорт",()=>{exchange.Text=GuestGameHubCatalog.Export(Profile());status.Text="Профиль подготовлен. Скопируйте или сохраните его у себя.";return Task.CompletedTask;}));
        buttons.Children.Add(Work("Импорт",()=>{Fill(GuestGameHubCatalog.Import(exchange.Text));status.Text="Предпочтения загружены в редактор. Ничего не применено.";return Task.CompletedTask;}));
        buttons.Children.Add(Work("Копировать",async()=>{var json=GuestGameHubCatalog.Export(Profile());if(Clipboard!=null){await Clipboard.SetTextAsync(json);status.Text="Скопировано. Удалите профиль из буфера обмена после переноса.";}else status.Text="Буфер обмена недоступен.";}));export.Children.Add(buttons);
        export.Children.Add(Label("Перенос на другой ПК клуба",18));export.Children.Add(Label("Код действует 5 минут и только один раз. Вводите его только на своём ПК. Новый код отменяет предыдущий."));
        export.Children.Add(transferCode);var move=new WrapPanel();move.Children.Add(Work("Создать код",IssueCode));move.Children.Add(Work("Получить профиль",RedeemCode));export.Children.Add(move);
        form.Children.Add(NeonUi.AdaptiveGrid(340,Card(left),Card(right)));
        Section("Экран и мышь",form);
        Section("Диагностика",Card(diagnostics));
        Section("Перенос",Card(export));
        tabs.SelectedIndex=0;
        confirmation.Children.Add(Label("Новый режим временно установлен. Видите изображение?",18));
        var accept=new WrapPanel();accept.Children.Add(Btn("Сохранить",()=>decision?.TrySetResult(true)));accept.Children.Add(Btn("Вернуть",()=>decision?.TrySetResult(false)));confirmation.Children.Add(accept);confirmation.Margin=new Thickness(16,12);status.Margin=new Thickness(16,8);
        // Confirmation is fixed above the scrollable editor, not below the fold.
        var layout=new Grid{RowDefinitions=new RowDefinitions("Auto,Auto,*,Auto")};layout.Children.Add(header);
        Grid.SetRow(confirmation,1);layout.Children.Add(confirmation);
        Grid.SetRow(tabs,2);layout.Children.Add(tabs);Grid.SetRow(status,3);layout.Children.Add(status);Content=layout;
        game.SelectionChanged+=(_,_)=>Update();target.SelectionChanged+=(_,_)=>Update();scale.SelectionChanged+=(_,_)=>Update();
        foreach(var box in new[]{width,height,hz,dpi,polling,pointer,sens,targetDpi})box.TextChanged+=(_,_)=>Update();
        Fill(GuestGameHubCatalog.Default("cs2"));
        AttachedToVisualTree+=async(_,_)=>{try{
            var data=await Task.Run(()=>global::DisplayInventory.SupportedGuestModes());if(lifetime.IsCancellationRequested)return;
            mode.ItemsSource=data.Select(m=>new ModeChoice(m.Width,m.Height,m.Hz)).ToArray();
            screen.Text=data.Length==0?"Список режимов недоступен: нужен один физический монитор.":data.Length+" режимов прочитано. Применение повторно проверяется драйвером.";
        }catch{screen.Text="Не удалось прочитать режимы дисплея.";}};
    }
    public void Dispose(){
        if(lifetime.IsCancellationRequested)return;
        lifetime.Cancel();decision?.TrySetResult(false);exchange.Text="";transferCode.Text="";
    }
    Control BuildGameLibrary(){
        var choice=new ComboBox{ItemsSource=GuestGameLibrary.Games,SelectedIndex=0,HorizontalAlignment=HorizontalAlignment.Stretch};
        var query=new TextBox{MaxLength=500,Watermark="Как сделать верстак?",CornerRadius=new(8),MinHeight=44};
        var result=Label("");var availability=Label("");var source=(GuestGameLibrary.Game?)null;
        var panel=new StackPanel{Spacing=12};
        var cover=new Border{CornerRadius=new(10),ClipToBounds=true,Height=165};
        var caption=Label("",19);
        panel.Children.Add(Label("Игровой справочник",19));panel.Children.Add(choice);panel.Children.Add(availability);
        panel.Children.Add(Label("Вопрос или пожелания"));panel.Children.Add(query);
        var actions=new WrapPanel();
        var guides=Work("Открыть гайды игры",()=>{
            if(source!=null)System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(source.Url){UseShellExecute=true});
            return Task.CompletedTask;
        });
        void Display(GuestGameLibrary.Reply reply){
            result.Text=reply.Text;source=reply.Source;guides.IsVisible=source!=null;
            caption.Text=source?.Title??"Подборка";
            string? art=source?.Title switch{"Minecraft Java"=>"minecraft","Counter-Strike 2"=>"cs2","Dota 2"=>"dota2",_=>null};
            cover.IsVisible=art!=null;cover.Child=art==null?null:new GuestGameArt(art);
        }
        async Task Search(bool recommend){
            var games=await GuestGameAvailability.Read();
            if(lifetime.IsCancellationRequested||!allowed())return;
            var text=query.Text?.Trim()??"";
            var selected=choice.SelectedItem as GuestGameLibrary.Game;
            var reply=GuestGameLibrary.WantsInventory(text)?new GuestGameLibrary.Reply(GuestGameLibrary.ListInstalled(games)):recommend?GuestGameLibrary.Recommend(text,games):GuestGameLibrary.Answer(text.Length>0?text:selected?.Title??"",selected,games);
            Display(reply??new("Попробуйте указать название игры и что хотите сделать."));
        }
        var search=Work("Найти подсказку",()=>Search(false));
        search.Background=GuestPortalUi.Accent;
        if(search.Content is TextBlock text)text.Foreground=GuestPortalUi.Background;
        actions.Children.Add(search);
        actions.Children.Add(Work("Подобрать игру",()=>Search(true)));
        panel.Children.Add(actions);
        var answer=new StackPanel{Spacing=11,Children={cover,caption,result,guides}};
        InstalledGame[]? inventory=null;
        void Select(){
            if(choice.SelectedItem is not GuestGameLibrary.Game g)return;
            availability.Text=GuestGameAvailability.Label(GuestGameAvailability.Rank(g,inventory),inventory);
            Display(new(g.Pitch,g));
        }
        choice.SelectionChanged+=(_,_)=>Select();Select();
        AttachedToVisualTree+=async(_,_)=>{
            try{inventory=await GuestGameAvailability.Read();}
            catch{inventory=null;}
            if(lifetime.IsCancellationRequested||!allowed())return;
            var selected=choice.SelectedItem;
            choice.ItemsSource=GuestGameLibrary.Games.OrderBy(g=>GuestGameAvailability.Rank(g,inventory)).ToArray();
            choice.SelectedItem=selected;Select();
        };
        return NeonUi.AdaptiveGrid(350,Card(panel),Card(answer));
    }
    sealed class FieldValidationException(string message):Exception(message);
    static int Number(TextBox b,string label,int min,int max,bool allowZero=false){
        if(int.TryParse(b.Text,NumberStyles.None,CultureInfo.InvariantCulture,out var n)&&(n>=min&&n<=max||allowZero&&n==0))return n;
        throw new FieldValidationException(label+": введите целое число от "+min+" до "+max+(allowZero?" или 0 (автоматически).":"."));
    }
    GuestGamingProfile Profile(){
        if(game.SelectedIndex<0||game.SelectedIndex>=games.Length||scale.SelectedIndex<0||scale.SelectedIndex>=scaleKeys.Length)throw new FieldValidationException("Выберите игру и масштабирование.");
        double? s=null;if(!string.IsNullOrWhiteSpace(sens.Text)){if(!double.TryParse(sens.Text.Replace(',','.'),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var value))throw new FieldValidationException("Чувствительность: введите число от 0,001 до 100 либо оставьте поле пустым.");s=value;}
        var p=new GuestGamingProfile(1,games[game.SelectedIndex].Id,Number(width,"Ширина",640,7680),Number(height,"Высота",480,4320),Number(hz,"Частота экрана",50,500,true),scaleKeys[scale.SelectedIndex],Number(dpi,"DPI",100,40000),Number(polling,"Частота опроса",125,8000),Number(pointer,"Скорость указателя",1,20),s);
        return GuestGameHubCatalog.ValidationError(p) is {} reason?throw new FieldValidationException(reason):p;
    }
    void Fill(GuestGamingProfile p){
        game.SelectedIndex=Array.FindIndex(games,g=>g.Id==p.Game);scale.SelectedIndex=Array.IndexOf(scaleKeys,p.Scaling);
        width.Text=p.Width.ToString();height.Text=p.Height.ToString();hz.Text=p.Hz.ToString();dpi.Text=p.Dpi.ToString();polling.Text=p.PollingRate.ToString();pointer.Text=p.PointerSpeed.ToString();
        sens.Text=p.Sensitivity?.ToString(CultureInfo.InvariantCulture)??"";Update();
    }
    void Update(){
        if(game.SelectedIndex>=0&&game.SelectedIndex<games.Length){
            var g=games[game.SelectedIndex];guide.Text=g.Title+"\n"+g.Display+"\n"+g.Mouse+"\n"+g.Settings+"\n"+g.Diagnostics+"\n"+g.Training;
        }
        try{
            var p=Profile();var cm=GuestGameHubCatalog.Cm360(p);var targetGame=games.FirstOrDefault(g=>g.Title==target.SelectedItem as string);
            var converted=targetGame==null?null:GuestGameHubCatalog.Convert(p,targetGame.Id,Number(targetDpi,"Целевой DPI",100,40000));
            calculation.Text=(GuestGameHubCatalog.Edpi(p) is {} e?"eDPI: "+e.ToString("0.##",CultureInfo.InvariantCulture)+" (только внутри одной игры). ":"")+
                (cm is {} c?"cm/360°: "+c.ToString("0.00",CultureInfo.InvariantCulture)+" · стандартный yaw; без учёта ADS и ускорения. ":"cm/360° не рассчитывается для этой игры. ")+
                (converted is {} v?"Целевая чувствительность ≈ "+v.ToString("0.0000",CultureInfo.InvariantCulture)+". Проверьте в игре.":"");
        }catch(FieldValidationException e){calculation.Text=e.Message;}catch{calculation.Text="Не удалось рассчитать чувствительность.";}
    }
    void FitScreen(){
        if(TopLevel.GetTopLevel(this) is not Window {WindowState:WindowState.Normal} window)return;
        var display=window.Screens.ScreenFromWindow(window)??window.Screens.Primary;if(display==null)return;
        var area=display.WorkingArea;var factor=display.Scaling;if(factor<=0)return;
        window.Width=Math.Max(window.MinWidth,Math.Min(window.Bounds.Width,area.Width/factor-16));
        window.Height=Math.Max(window.MinHeight,Math.Min(window.Bounds.Height,area.Height/factor-16));
        window.Position=new PixelPoint(area.X+Math.Max(0,(area.Width-(int)(window.Width*factor))/2),area.Y+Math.Max(0,(area.Height-(int)(window.Height*factor))/2));
    }
    async Task<bool> Confirm(CancellationToken ct){
        if(!IsActive||lifetime.IsCancellationRequested||ct.IsCancellationRequested)return false;
        FitScreen();decision=new(TaskCreationOptions.RunContinuationsAsynchronously);confirmation.IsVisible=true;status.Text="Подтвердите новый режим; иначе произойдёт откат.";
        try{return await decision.Task.WaitAsync(ct);}
        catch(OperationCanceledException){return false;}
        finally{confirmation.IsVisible=false;decision=null;}
    }
    async Task ApplyDisplay(){
        var p=Profile();var value=$"{p.Width},{p.Height},{p.Hz}";
        if(GuestDisplayPreview.Parse(value)==null){status.Text="Этот размер доступен только как предпочтение в игре; безопасный режим рабочего стола начинается с 1024×720.";return;}
        var result=await run(new(GuestPlanner.DisplayPreview,value,"Пробный режим экрана"),Confirm,lifetime.Token);status.Text=result.Message;
    }
    async Task CheckMicrophone(TextBlock result){
        var check=new MicrophoneSignalCheck();var clock=System.Diagnostics.Stopwatch.StartNew();
        bool high=false;int observed=0;int muted=0;
        try{
            while(clock.Elapsed<TimeSpan.FromSeconds(20)&&allowed()&&IsActive&&!lifetime.IsCancellationRequested){
                var sample=await Task.Run(()=>GuestAudio.Meter(true),lifetime.Token);
                if(!allowed()||!IsActive||lifetime.IsCancellationRequested)break;
                if(sample?.Muted==true)muted++;
                if(sample is {Muted:false,Peak:not null})observed++;
                high|=check.Observe(sample,clock.ElapsedMilliseconds);
                result.Text="Тест · "+Math.Min(20,(int)clock.Elapsed.TotalSeconds)+"/20 с · "+(sample==null?"устройство недоступно":sample.Muted?"Mute включён":sample.Peak is {} p?"пик "+(100*p).ToString("0.#")+"%":"пик неизвестен")+(high?" · серия высоких пиков: проверьте усиление микрофона.":"");
                await Task.Delay(TimeSpan.FromSeconds(1),lifetime.Token);
            }
            if(!allowed()||!IsActive||lifetime.IsCancellationRequested){result.Text="Тест прерван.";return;}
            result.Text=observed==0?(muted>0?"Сигнал не подтверждён: зарегистрирован Mute.":"Активный сигнал не подтверждён."):high?"Зафиксирована серия высоких цифровых пиков. Проверьте усиление и расстояние до микрофона.":"Серия высоких цифровых пиков не выявлена.";
            result.Text+=" Это не измерение шума в помещении; данные не сохранены и не переданы.";
        }catch(OperationCanceledException){result.Text="Тест отменён.";}
    }
    async Task IssueCode(){
        using var r=await send(HttpMethod.Post,"gaming-profile/issue",new GuestGamingIssue(Profile(),true));
        if(lifetime.IsCancellationRequested)return;
        if(!r.IsSuccessStatusCode){status.Text="Код не создан: сервер недоступен, лимит или нет разрешения.";return;}
        var code=await r.Content.ReadFromJsonAsync<GuestGamingCode>();if(lifetime.IsCancellationRequested)return;
        if(code==null){status.Text="Код не подтверждён.";return;}
        transferCode.Text=code.Code;status.Text="Код действует до "+code.Expires.ToLocalTime().ToString("HH:mm:ss")+". Введите его на другом ПК клуба.";
    }
    async Task RedeemCode(){
        var code=transferCode.Text?.Trim()??"";if(code.Length is <24 or >29){status.Text="Код переноса должен содержать от 24 до 29 символов.";transferCode.Focus();return;}
        using var r=await send(HttpMethod.Post,"gaming-profile/redeem",new GuestGamingRedeem(code,true));
        if(lifetime.IsCancellationRequested)return;
        if(!r.IsSuccessStatusCode){status.Text="Код недействителен, уже использован, истёк или недоступен в этом клубе.";return;}
        var profile=await r.Content.ReadFromJsonAsync<GuestGamingProfile>();if(lifetime.IsCancellationRequested)return;
        if(!GuestGameHubCatalog.Valid(profile)){status.Text="Ответ сервера не соответствует формату профиля.";return;}
        Fill(profile!);transferCode.Text="";status.Text="Профиль получен. Ничего не применено; проверьте параметры.";
    }
    async Task RestoreDisplay(){
        var m=await Task.Run(()=>global::DisplayInventory.SavedGuestMode());
        if(m==null){status.Text="Сохранённый режим Windows не подтверждён.";return;}
        var result=await run(new(GuestPlanner.DisplayPreview,$"{m.Width},{m.Height},{m.Hz}","Вернуть режим Windows"),Confirm,lifetime.Token);status.Text=result.Message;
    }
    async Task MouseAction(string action,string? value=null){var result=await run(new(action,value,"Настройка указателя"),Confirm,lifetime.Token);status.Text=result.Message;}
    Task ReadPointer()=>MouseAction(GuestMouseTuning.Check);
    Task ApplyPointer()=>MouseAction(GuestMouseTuning.Speed,Number(pointer,"Скорость указателя",1,20).ToString(CultureInfo.InvariantCulture));
}
