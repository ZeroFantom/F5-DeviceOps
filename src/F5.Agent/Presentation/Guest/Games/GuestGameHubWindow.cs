using Defaults = F5.Shared.DeviceOpsDefaults.Agent.GameHub;
using System.Globalization;
using System.Net.Http.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using F5.Shared;

namespace F5.AgentInternal;

/// <summary>Гостевой редактор предпочтений и безопасных локальных действий. Без автоматического доступа к конфигам игры.</summary>
internal sealed partial class GuestGameHubWindow:UserControl,IDisposable {
    internal bool IsActive=>IsEffectivelyVisible&&IsEffectivelyEnabled&&TopLevel.GetTopLevel(this) is Window{IsActive:true};
    Avalonia.Input.Platform.IClipboard? Clipboard=>TopLevel.GetTopLevel(this)?.Clipboard;
    readonly Func<bool> allowed;
    readonly Func<HttpMethod,string,object?,Task<HttpResponseMessage>> send;
    readonly TextBox transferCode=new(){MaxLength=Defaults.MaxCodeLength,Watermark="Введите код с другого ПК"},
        issuedCode=new(){IsReadOnly=true,MaxLength=Defaults.MaxCodeLength,Watermark="Код появится здесь"};
    readonly Func<GuestAction,Func<CancellationToken,Task<bool>>,CancellationToken,Task<GuestActionResult>> run;
    readonly CancellationTokenSource lifetime=new();
    readonly GameProfileViewModel editor = new();
    GuestGameGuide[] games => editor.Games;
    readonly ComboBox game=new(),scale=new(),mode=new(),target=new(),preset=new();
    readonly TextBox width=new(){MaxLength=4},height=new(){MaxLength=4},hz=new(){MaxLength=3},dpi=new(){MaxLength=5},polling=new(){MaxLength=4},pointer=new(){MaxLength=2},sens=new(){MaxLength=12},targetDpi=new(){Text="800",MaxLength=5};
    readonly TextBox exchange=new(){MaxLength=GuestGameHubCatalog.Limit,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=80,MaxHeight=180};
    readonly TextBlock guide=Label(""),calculation=Label(""),status=Label("Настройки не изменены."),
        screen=Label("Читаем доступные режимы…",12),displayPreference=GuestPortalUi.Text("",14,GuestPortalUi.Accent,true),
        mouseCurrent=Label("Текущая скорость Windows пока не проверена.",12);
    readonly StackPanel form=new(){Spacing=8},confirmation=new(){Spacing=6,IsVisible=false};
    TaskCompletionSource<bool>? decision;
    readonly TabControl tabs=new(){Margin=new(12,0)};
    readonly TabItem preferences;
    readonly List<Button> displayButtons=[],mouseButtons=[];
    readonly Button doctor;
    readonly TextBox report=new(){IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=58,MaxHeight=280,IsVisible=false};
    readonly TextBlock doctorHint=Label("Проверка компьютера отключена правилами клуба. Справочник и тест микрофона доступны отдельно.",13);
    int revision,operation;
    bool CurrentAction=>!lifetime.IsCancellationRequested&&revision==operation&&allowed();

    /// <summary>Отражает разрешения клуба до нажатия. Исполнитель повторно проверяет сеанс и фокус.</summary>
    internal void RefreshPermissions(bool automation,bool display,bool peripheral){
        doctor.IsEnabled=automation;
        doctorHint.IsVisible=!automation;
        if(!automation){report.Text="";report.IsVisible=false;}
        foreach(var button in displayButtons)button.IsEnabled=automation&&display;
        foreach(var button in mouseButtons)button.IsEnabled=automation&&peripheral;
        PermissionHints(automation,display,peripheral);
    }

    void ClearFeedback(){
        revision++;
        if(decision==null)status.Text="";
    }
    internal void SetPreparing(bool preparing){
        tabs.IsEnabled=!preparing;
        status.Text=preparing?"Останавливаем помощника…":"";
    }
    bool busy;
    static TextBlock Label(string text,double size=14)=>GuestPortalUi.Text(text,size,size>=18?GuestPortalUi.Ink:GuestPortalUi.Muted,size>=18);
    static Border Card(Control c)=>new(){VerticalAlignment=VerticalAlignment.Top,Child=c,CornerRadius=new(15),Background=GuestPortalUi.Panel,Padding=new(20)};
    static void Field(StackPanel panel,string title,Control control){
        AutomationProperties.SetName(control,title);control.HorizontalAlignment=HorizontalAlignment.Stretch;
        panel.Children.Add(Label(title,13));panel.Children.Add(control);
    }
    static StackPanel CompactField(string title,Control control){
        var field=new StackPanel{Spacing=3};
        control.MinHeight=34;
        if(control is TextBox input){input.Padding=new(10,5);input.CornerRadius=new(8);input.Background=GuestPortalUi.Field;input.FontSize=14;}
        Field(field,title,control);return field;
    }
    static Grid Pair(Control left,Control right){
        var row=new Grid{ColumnDefinitions=new("*,*"),ColumnSpacing=7,Children={left,right}};
        Grid.SetColumn(right,1);return row;
    }
    static Expander Details(string id,string title,Control content){
        var expander=new Expander{Header=GuestPortalUi.Text(title,13,strong:true),Content=content,
            IsExpanded=false,HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch};
        AutomationProperties.SetName(expander,title);
        AutomationProperties.SetAutomationId(expander,"GameHub."+id+".Section");
        void LabelHeader(){
            foreach(var button in expander.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>()
                .Where(b=>ReferenceEquals(b.TemplatedParent,expander))){
                AutomationProperties.SetName(button,title);
                AutomationProperties.SetAutomationId(button,"GameHub."+id);
            }
        }
        expander.TemplateApplied+=(_,_)=>LabelHeader();
        expander.Loaded+=(_,_)=>LabelHeader();
        return expander;
    }
    static Border PreferenceCard(Control content){
        var card=NeonUi.Panel(content,padding:12);card.VerticalAlignment=VerticalAlignment.Top;return card;
    }
    static Button Btn(string label,Action action){var b=GuestPortalUi.Button(label);AutomationProperties.SetName(b,label);b.Content=GuestPortalUi.Text(label);b.Margin=new(0,0,5,4);b.Click+=(_,_)=>action();return b;}
    Button Work(string label,Func<Task> work)=>Btn(label,async()=>{
        if(busy||lifetime.IsCancellationRequested||!allowed()){status.Text="Нет свежего разрешения гостевого режима либо уже выполняется действие.";return;}
        busy=true;form.IsEnabled=false;operation=revision;status.Text="";
        try{await work();}
        catch(GameProfileFieldException e){if(CurrentAction)status.Text=e.Message;}
        catch(Exception){if(CurrentAction)status.Text="Операция не подтверждена. Проверьте разрешения клуба и подключение. Автоматического повтора нет.";}
        finally{busy=false;form.IsEnabled=true;}
    });
    Button CompactWork(string title,Func<Task> work,bool primary=false){
        var button=Work(title,work);button.MinHeight=34;button.Margin=new(0);button.Padding=new(9,5);
        if(primary){button.Background=GuestPortalUi.Accent;if(button.Content is TextBlock text)text.Foreground=GuestPortalUi.Background;}
        return button;
    }
    Button LocalAction(List<Button> group,string title,Func<Task> work,bool primary=false){
        var button=CompactWork(title,work,primary);
        group.Add(button);
        return button;
    }
    sealed record ModeChoice(int Width,int Height,int Hz){
        public override string ToString()=>Width+" × "+Height+" · "+Hz+" Гц";
    }
    public GuestGameHubWindow(Func<bool> allowed,Func<HttpMethod,string,object?,Task<HttpResponseMessage>> send,Func<GuestAction,Func<CancellationToken,Task<bool>>,CancellationToken,Task<GuestActionResult>> run,Action back){
        this.allowed=allowed;this.send=send;this.run=run;
        DataContext = editor;
        guide.Display(TextBlock.TextProperty, editor, nameof(editor.Guide));
        calculation.Display(TextBlock.TextProperty, editor, nameof(editor.Calculation));
        Background=GuestPortalUi.Background;
        var header=GuestPortalUi.AppHeader("Game Hub",back);
        TabItem Section(string name,Control content){
            content.Margin=new(0,5,0,4);
            var view=new ScrollViewer{Content=content,HorizontalContentAlignment=HorizontalAlignment.Stretch,HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled};
            var page=new TabItem{Header=GuestPortalUi.Text(name,14,strong:true),Padding=new(8,7),Content=view};
            AutomationProperties.SetName(page,name);
            tabs.Items.Add(page);
            return page;
        }
        Section("Справочник",BuildGameLibrary());
        game.ItemsSource=games.Select(g=>g.Title).ToArray();game.SelectedIndex=Array.FindIndex(games,g=>g.Id==Defaults.InitialGame);
        form.Children.Add(NeonUi.AdaptiveGrid(290,Comparison("Сейчас на ПК",activeSummary),Comparison("Мой профиль",draftSummary)));
        var gameInfo=Label("Предпочтения меняются в профиле. Для проверки на ПК выберите пробу.",13);
        gameInfo.VerticalAlignment=VerticalAlignment.Center;
        form.Children.Add(NeonUi.AdaptiveGrid(230,CompactField("Игра",game),gameInfo));

        var left=new StackPanel{Spacing=5};var right=new StackPanel{Spacing=5};
        left.Children.Add(NeonUi.IconLabel("Дисплей",Label("Экран",20)));
        left.Children.Add(displayPreference);
        left.Children.Add(screenChoices);
        left.Children.Add(displayReason);
        var displayDetails=new StackPanel{Spacing=7};
        displayDetails.Children.Add(screen);
        mode.PlaceholderText="Выберите режим этого ПК";
        displayDetails.Children.Add(CompactField("Режим экрана этого ПК",mode));
        preset.PlaceholderText="Выберите разрешение для игры";
        preset.ItemsSource=Defaults.Resolutions.Select(r=>$"{r.Width} × {r.Height} ({r.Note})").ToArray();
        displayDetails.Children.Add(CompactField("Игровое разрешение",preset));
        preset.SelectionChanged+=(_,_)=>{
            if(preset.SelectedIndex<0||preset.SelectedIndex>=Defaults.Resolutions.Count)return;
            var resolution=Defaults.Resolutions[preset.SelectedIndex];
            width.Text=resolution.Width.ToString(CultureInfo.InvariantCulture);
            height.Text=resolution.Height.ToString(CultureInfo.InvariantCulture);
        };
        mode.SelectionChanged+=(_,_)=>{if(mode.SelectedItem is ModeChoice m)SetMode(m);};
        left.Children.Add(LocalAction(displayButtons,"Пробно изменить экран",ApplyDisplay,true));
        left.Children.Add(Label("Подтвердите за 15 секунд, иначе вернётся прежний режим.",12));
        displayDetails.Children.Add(Pair(CompactField("Желаемая ширина",width),CompactField("Желаемая высота",height)));
        hz.Watermark="Как на ПК";
        displayDetails.Children.Add(CompactField("Частота, Гц",hz));
        scale.ItemsSource=Defaults.Scales.Select(s=>s.Label).ToArray();
        displayDetails.Children.Add(CompactField("Масштабирование в игре",scale));
        displayDetails.Children.Add(Label("Масштабирование — только предпочтение. Настройте его на мониторе или в панели видеокарты.",12));
        displayDetails.Children.Add(LocalAction(displayButtons,"Вернуть сохранённый режим Windows",RestoreDisplay));
        displayDetails.Children.Add(Label("Будет предложен сохранённый в Windows режим с подтверждением.",12));
        left.Children.Add(Details("Display","Подробности экрана",displayDetails));

        right.Children.Add(NeonUi.IconLabel("Мышь",Label("Мышь",20)));
        right.Children.Add(PointerChoices());
        right.Children.Add(pointerReason);
        right.Children.Add(LocalAction(mouseButtons,"Пробно изменить скорость",ApplyPointer,true));
        right.Children.Add(Label("До 15 секунд на пробу. Без подтверждения вернётся прежняя скорость.",12));
        right.Children.Add(GuestPortalUi.Text("Предпочтения в игре",14,GuestPortalUi.Accent,true));
        right.Children.Add(Label("Значения с мыши или её программы. F5 не меняет DPI и опрос.",12));
        right.Children.Add(Pair(CompactField("DPI",dpi),CompactField("Опрос (Гц)",polling)));
        right.Children.Add(CompactField("Чувствительность в игре",sens));
        var windowsMouse=new StackPanel{Spacing=7};
        windowsMouse.Children.Add(mouseCurrent);
        windowsMouse.Children.Add(LocalAction(mouseButtons,"Проверить скорость указателя",ReadPointer));
        windowsMouse.Children.Add(CompactField("Желаемая скорость Windows (1–20)",pointer));
        windowsMouse.Children.Add(LocalAction(mouseButtons,"Выключить ускорение указателя",()=>MouseAction(GuestMouseTuning.AccelerationOff)));
        windowsMouse.Children.Add(LocalAction(mouseButtons,"Вернуть исходные параметры мыши F5",()=>MouseAction(GuestMouseTuning.Restore)));
        windowsMouse.Children.Add(Label("Эти кнопки меняют указатель Windows, не DPI мыши. Верните свои изменения перед уходом.",12));
        right.Children.Add(Details("WindowsMouse","Настройки Windows",windowsMouse));
        var convert=new StackPanel{Spacing=7};
        target.ItemsSource=games.Where(g=>g.Yaw!=null).Select(g=>g.Title).ToArray();target.SelectedItem=games.FirstOrDefault(g=>g.Id==Defaults.TargetGame)?.Title;
        convert.Children.Add(CompactField("Пересчитать чувствительность для игры",target));
        convert.Children.Add(CompactField("DPI другой мыши",targetDpi));
        convert.Children.Add(calculation);
        right.Children.Add(Details("Sensitivity","Расчёт чувствительности для другой игры",convert));
        form.Children.Add(NeonUi.AdaptiveGrid(290,PreferenceCard(left),PreferenceCard(right)));
        form.Children.Add(Details("GameTips","Подсказки по выбранной игре",guide));
        var diagnostics=new StackPanel{Spacing=8};
        var diagnosticGame=new ComboBox{ItemsSource=game.ItemsSource,SelectedIndex=game.SelectedIndex};
        diagnosticGame.SelectionChanged+=(_,_)=>{if(diagnosticGame.SelectedIndex>=0)game.SelectedIndex=diagnosticGame.SelectedIndex;};
        game.SelectionChanged+=(_,_)=>diagnosticGame.SelectedIndex=game.SelectedIndex;
        diagnostics.Children.Add(Label("Game Doctor",20));Field(diagnostics,"Игра",diagnosticGame);
        AutomationProperties.SetName(report,"Результат проверки компьютера");
        doctor=Work("Проверить компьютер",async()=>{
            if(doctor is not {IsEnabled:true}||game.SelectedIndex<0||game.SelectedIndex>=games.Length)return;
            var id=games[game.SelectedIndex].Id;
            report.Text="";report.IsVisible=false;
            var result=await run(new(GuestGameDoctor.Action,id,"Локальная диагностика"),Confirm,lifetime.Token);
            if(CurrentAction&&doctor.IsEnabled&&games.ElementAtOrDefault(game.SelectedIndex)?.Id==id){
                report.Text=result.Message;
                report.IsVisible=true;
            }
        });
        diagnostics.Children.Add(doctorHint);
        diagnostics.Children.Add(doctor);
        diagnostics.Children.Add(report);
        game.SelectionChanged+=(_,_)=>{report.Text="";report.IsVisible=false;ClearFeedback();};
        RefreshPermissions(false,false,false);
        diagnostics.Children.Add(Label($"Проверка сигнала микрофона ({Defaults.MicrophoneTestSeconds} секунд)",18));
        diagnostics.Children.Add(Label("Говорите в микрофон. Измеряем пики без записи звука. Качество речи не оцениваем. Не переключайте окна до конца теста."));
        var micResult=Label("Тест не запущен.");diagnostics.Children.Add(Work("Начать тест сигнала",()=>CheckMicrophone(micResult)));diagnostics.Children.Add(micResult);
        var export=new StackPanel{Spacing=10};
        var transferIntro=new StackPanel{Spacing=4,Children={Label("Настройки с собой",20),
            Label("Переносится только то, что выбрано в разделе «Экран и мышь». Сохранения игр, аккаунты и пароли не переносятся.",13)}};
        export.Children.Add(PreferenceCard(transferIntro));
        var source=new StackPanel{Spacing=7};
        source.Children.Add(NeonUi.IconLabel("Передача файлов",Label("Перенести настройки на другой ПК",19)));
        source.Children.Add(Label("1. Создайте код здесь.\n2. Введите его на другом ПК клуба.",13));
        source.Children.Add(CompactWork("Создать код переноса",IssueCode,true));
        source.Children.Add(CompactField("Созданный код переноса",issuedCode));
        source.Children.Add(Label("Код действует 5 минут и только один раз. Новый код отменяет предыдущий. Не передавайте код другим людям.",12));
        var destination=new StackPanel{Spacing=7};
        destination.Children.Add(NeonUi.IconLabel("Дисплей",Label("Получить с другого ПК",19)));
        destination.Children.Add(Label("На этом ПК введите код, который создали в Game Hub на другом ПК клуба.",13));
        destination.Children.Add(CompactField("Код с другого ПК",transferCode));
        var redeem=CompactWork("Получить настройки",RedeemCode,true);
        void ValidateTransfer(){
            redeem.IsEnabled=ValidTransferCode(transferCode.Text?.Trim());
            AutomationProperties.SetHelpText(redeem,redeem.IsEnabled?"":"Введите 24 символа кода с другого ПК. Дефисы между группами необязательны.");
        }
        transferCode.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.TextProperty)ValidateTransfer();};
        ValidateTransfer();
        destination.Children.Add(redeem);
        destination.Children.Add(Label("После получения откроется редактор. Проверьте предпочтения — ничего не применяется автоматически.",12));
        export.Children.Add(NeonUi.AdaptiveGrid(290,PreferenceCard(source),PreferenceCard(destination)));
        var jsonDetails=new StackPanel{Spacing=7};
        jsonDetails.Children.Add(Label("Для ручной копии предпочтений можно использовать текст JSON. Импорт только заполняет редактор.",13));
        AutomationProperties.SetName(exchange,"Настройки в формате JSON");jsonDetails.Children.Add(exchange);
        var buttons=new WrapPanel();
        buttons.Children.Add(Work("Экспорт JSON",()=>{exchange.Text=GuestGameHubCatalog.Export(Profile());status.Text="Профиль подготовлен. Скопируйте или сохраните его у себя.";return Task.CompletedTask;}));
        buttons.Children.Add(Work("Импорт JSON",()=>{
            try{Fill(GuestGameHubCatalog.Import(exchange.Text));ReviewPreferences("Предпочтения загружены. Ничего не применено; проверьте параметры.");}
            catch(InvalidDataException e){status.Text=e.Message;}
            catch(System.Text.Json.JsonException){status.Text="Не удалось прочитать JSON. Проверьте скопированный текст.";}
            return Task.CompletedTask;
        }));
        buttons.Children.Add(Work("Копировать JSON",async()=>{var json=GuestGameHubCatalog.Export(Profile());if(Clipboard!=null){await Clipboard.SetTextAsync(json);if(CurrentAction)status.Text="Скопировано. Удалите профиль из буфера обмена после переноса.";}else status.Text="Буфер обмена недоступен.";}));
        jsonDetails.Children.Add(buttons);export.Children.Add(Details("Json","Дополнительно · обмен текстом JSON",jsonDetails));
        preferences=Section("Экран и мышь",form);
        Section("Диагностика",Card(diagnostics));
        Section("Перенос",export);
        tabs.SelectedIndex=0;
        tabs.SelectionChanged+=(_,e)=>{if(ReferenceEquals(e.Source,tabs))ClearFeedback();};
        confirmation.Children.Add(confirmationTitle);
        var accept=new WrapPanel();accept.Children.Add(Btn("Сохранить",()=>decision?.TrySetResult(true)));accept.Children.Add(Btn("Вернуть",()=>decision?.TrySetResult(false)));confirmation.Children.Add(accept);confirmation.Margin=new Thickness(16,12);status.Margin=new Thickness(16,8);
        // Confirmation is fixed above the scrollable editor, not below the fold.
        var layout=new Grid{RowDefinitions=new RowDefinitions("Auto,Auto,*,Auto")};layout.Children.Add(header);
        Grid.SetRow(confirmation,1);layout.Children.Add(confirmation);
        Grid.SetRow(tabs,2);layout.Children.Add(tabs);Grid.SetRow(status,3);layout.Children.Add(status);Content=layout;
        game.SelectionChanged+=(_,_)=>Update();target.SelectionChanged+=(_,_)=>Update();scale.SelectionChanged+=(_,_)=>Update();
        foreach(var box in new[]{width,height,hz,dpi,polling,pointer,sens,targetDpi})box.TextChanged+=(_,_)=>Update();
        Fill(GuestGameHubCatalog.Default(Defaults.InitialGame));
        AttachedToVisualTree+=async(_,_)=>await ReadActual();
    }
    public void Dispose(){
        if(lifetime.IsCancellationRequested)return;
        lifetime.Cancel();decision?.TrySetResult(false);exchange.Text="";transferCode.Text="";issuedCode.Text="";
    }
    Control BuildGameLibrary(){
        var choice=new ComboBox{ItemsSource=GuestGameLibrary.Games,SelectedIndex=0,HorizontalAlignment=HorizontalAlignment.Stretch};
        var query=new TextBox{MaxLength=500,Watermark="Как сделать верстак?",CornerRadius=new(8),MinHeight=44};
        var result=Label("");var availability=Label("");var source=(GuestGameLibrary.Game?)null;
        var panel=new StackPanel{Spacing=12,MaxWidth=560,HorizontalAlignment=HorizontalAlignment.Stretch};
        var cover=new Border{CornerRadius=new(10),ClipToBounds=true,Height=165};
        var caption=Label("",19);
        AutomationProperties.SetName(choice,"Игра в справочнике");
        AutomationProperties.SetName(query,"Вопрос об игре");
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
            if(!CurrentAction)return;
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
        var answer=new StackPanel{Spacing=11,Children={caption,cover,result,guides}};
        InstalledGame[]? inventory=null;
        panel.Children.Insert(3,Work("Проверить наличие игры",async()=>{
            var current=await GuestGameAvailability.Read(refresh:true);
            if(!CurrentAction||choice.SelectedItem is not GuestGameLibrary.Game selected)return;
            inventory=current;
            var rank=GuestGameAvailability.Rank(selected,inventory);
            availability.Text=GuestGameAvailability.Label(rank,inventory)+$" · проверено в {DateTime.Now:HH:mm:ss}."+
                (rank==0?"":" Проверьте библиотеку лаунчера или обратитесь к администратору.");
        }));
        void Select(){
            if(choice.SelectedItem is not GuestGameLibrary.Game g)return;
            availability.Text=GuestGameAvailability.Label(GuestGameAvailability.Rank(g,inventory),inventory);
            Display(new(g.Pitch,g));
        }
        choice.SelectionChanged+=(_,_)=>{if(tabs.SelectedIndex==0)ClearFeedback();Select();};Select();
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
    /// <summary>Считывает только значения полей. Частично введённые числа остаются строками до проверки.</summary>
    GameProfileDraft Draft() => new(
        games.ElementAtOrDefault(game.SelectedIndex)?.Id,
        Defaults.Scales.ElementAtOrDefault(scale.SelectedIndex).Key,
        width.Text, height.Text, string.IsNullOrEmpty(hz.Text)?"0":hz.Text, dpi.Text, polling.Text, pointer.Text, sens.Text,
        games.FirstOrDefault(g => g.Title == target.SelectedItem as string)?.Id, targetDpi.Text);

    /// <summary>Повторно проверяет поля непосредственно перед экспортом, переносом или предварительным просмотром.</summary>
    GuestGamingProfile Profile() => GameProfileViewModel.Profile(Draft());

    /// <summary>Импортирует предпочтения в редактор, не применяя их к устройствам.</summary>
    void Fill(GuestGamingProfile profile)
    {
        var culture = CultureInfo.InvariantCulture;
        mode.SelectedIndex=-1;preset.SelectedIndex=-1;
        game.SelectedIndex = Array.FindIndex(games, g => g.Id == profile.Game);
        scale.SelectedItem = Defaults.Scales.FirstOrDefault(s => s.Key == profile.Scaling).Label;
        width.Text = profile.Width.ToString(culture);
        height.Text = profile.Height.ToString(culture);
        hz.Text = profile.Hz==0?"":profile.Hz.ToString(culture);
        dpi.Text = profile.Dpi.ToString(culture);
        polling.Text = profile.PollingRate.ToString(culture);
        pointer.Text = profile.PointerSpeed.ToString(culture);
        sens.Text = profile.Sensitivity?.ToString(culture) ?? "";
        Update();
    }

    /// <summary>Передаёт изменения редактора для пересчёта подсказки и чувствительности.</summary>
    void Update(){
        editor.Update(Draft());
        var w=string.IsNullOrWhiteSpace(width.Text)?"—":width.Text;
        var h=string.IsNullOrWhiteSpace(height.Text)?"—":height.Text;
        var rate=hz.Text is null or "" or "0"?"частота ПК":hz.Text+" Гц";
        displayPreference.Text=$"{w} × {h} · {rate}";
        draftSummary.Text=displayPreference.Text+"\nУказатель Windows · "+pointer.Text+"/20";
        MarkChoices();
    }
    /// <summary>Открывает редактор предпочтений без применения настроек к устройствам.</summary>
    internal void ShowPreferences()=>tabs.SelectedItem=preferences;
    void ReviewPreferences(string message){ShowPreferences();status.Text=message;}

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
        if(!pointerTrial)FitScreen();
        confirmationTitle.Text=pointerTrial?"Оставить новую скорость указателя?":"Оставить новый режим экрана?";
        decision=new(TaskCreationOptions.RunContinuationsAsynchronously);confirmation.IsVisible=true;status.Text="Без подтверждения настройки вернутся автоматически.";
        try{return await decision.Task.WaitAsync(ct);}
        catch(OperationCanceledException){return false;}
        finally{confirmation.IsVisible=false;decision=null;}
    }
    async Task ApplyDisplay(){
        var p=Profile();var value=$"{p.Width},{p.Height},{p.Hz}";
        if(GuestDisplayPreview.Parse(value)==null){status.Text="Этот размер доступен только как предпочтение в игре; безопасный режим рабочего стола начинается с 1024×720.";return;}
        var result=await run(new(GuestPlanner.DisplayPreview,value,"Пробный режим экрана"),Confirm,lifetime.Token);if(CurrentAction){status.Text=result.Message;_=ReadActual();}
    }
    async Task CheckMicrophone(TextBlock result){
        var check=new MicrophoneSignalCheck();var clock=System.Diagnostics.Stopwatch.StartNew();
        bool high=false;int observed=0;int muted=0;
        try{
            while(clock.Elapsed<TimeSpan.FromSeconds(Defaults.MicrophoneTestSeconds)&&CurrentAction&&IsActive){
                var sample=await Task.Run(()=>GuestAudio.Meter(true),lifetime.Token);
                if(!CurrentAction||!IsActive)break;
                if(sample?.Muted==true)muted++;
                if(sample is {Muted:false,Peak:>0})observed++;
                high|=check.Observe(sample,clock.ElapsedMilliseconds);
                result.Text="Тест · "+Math.Min(Defaults.MicrophoneTestSeconds,(int)clock.Elapsed.TotalSeconds)+$"/{Defaults.MicrophoneTestSeconds} с · "+(sample==null?"устройство недоступно":sample.Muted?"Mute включён":sample.Peak is {} p?"пик "+(100*p).ToString("0.#")+"%":"пик неизвестен")+(high?" · серия высоких пиков: проверьте усиление микрофона.":"");
                await Task.Delay(TimeSpan.FromSeconds(1),lifetime.Token);
            }
            if(!CurrentAction||!IsActive){result.Text="Тест прерван при смене окна или сеанса. Вернитесь в F5 и запустите проверку заново.";return;}
            result.Text=observed==0?(muted>0?"Сигнал не подтверждён: зарегистрирован Mute.":"Сигнал не обнаружен. Проверьте подключение и активный вход Windows."):high?"Зафиксирована серия высоких цифровых пиков. Проверьте усиление и расстояние до микрофона.":"Серия высоких цифровых пиков не выявлена.";
            result.Text+=" Качество речи не оценивалось. Данные не сохранены и не переданы.";
        }catch(OperationCanceledException){result.Text="Тест отменён.";}
    }
    async Task IssueCode(){
        using var r=await send(HttpMethod.Post,Defaults.IssueCode,new GuestGamingIssue(Profile(),true));
        if(!CurrentAction)return;
        if(!r.IsSuccessStatusCode){status.Text="Код не создан: сервер недоступен, лимит или нет разрешения.";return;}
        var code=await r.Content.ReadFromJsonAsync<GuestGamingCode>();if(!CurrentAction)return;
        if(code==null){status.Text="Код не подтверждён.";return;}
        issuedCode.Text=code.Code;status.Text="Код действует до "+code.Expires.ToLocalTime().ToString("HH:mm:ss")+". Введите его на другом ПК клуба.";
    }
    static bool ValidTransferCode(string? code)=>code is {Length:Defaults.MinCodeLength}&&code.All(Uri.IsHexDigit)||
        code is {Length:Defaults.MaxCodeLength}&&code.Split('-') is {Length:6} groups&&
            groups.All(group=>group.Length==4&&group.All(Uri.IsHexDigit));

    async Task RedeemCode(){
        var code=transferCode.Text?.Trim()??"";if(!ValidTransferCode(code)){status.Text="Введите код с другого ПК целиком.";transferCode.Focus();return;}
        using var r=await send(HttpMethod.Post,Defaults.RedeemCode,new GuestGamingRedeem(code,true));
        if(!CurrentAction)return;
        if(!r.IsSuccessStatusCode){status.Text="Код недействителен, уже использован, истёк или недоступен в этом клубе.";return;}
        var profile=await r.Content.ReadFromJsonAsync<GuestGamingProfile>();if(!CurrentAction)return;
        if(!GuestGameHubCatalog.Valid(profile)){status.Text="Ответ сервера не соответствует формату профиля.";return;}
        Fill(profile!);transferCode.Text="";ReviewPreferences("Настройки получены. Ничего не применено; проверьте параметры.");
    }
    async Task RestoreDisplay(){
        var m=await Task.Run(()=>global::DisplayInventory.SavedGuestMode());
        if(!CurrentAction)return;
        if(m==null){status.Text="Сохранённый режим Windows не подтверждён.";return;}
        var result=await run(new(GuestPlanner.DisplayPreview,$"{m.Width},{m.Height},{m.Hz}","Вернуть режим Windows"),Confirm,lifetime.Token);if(CurrentAction){status.Text=result.Message;_=ReadActual();}
    }
    bool pointerTrial;
    async Task MouseAction(string action,string? value=null){
        GuestActionResult result;
        pointerTrial=action==GuestMouseTuning.Speed;
        try{result=await run(new(action,value,"Настройка указателя"),Confirm,lifetime.Token);}
        finally{pointerTrial=false;}
        if(!CurrentAction)return;
        status.Text=result.Message;
        _=ReadActual();
        mouseCurrent.Text=result.Ok?"Последняя проверка · "+result.Message:"Текущие параметры Windows не подтверждены.";
    }
    Task ReadPointer()=>MouseAction(GuestMouseTuning.Check);
    Task ApplyPointer()=>MouseAction(GuestMouseTuning.Speed,GameProfileViewModel.PointerSpeed(pointer.Text).ToString(CultureInfo.InvariantCulture));
}
