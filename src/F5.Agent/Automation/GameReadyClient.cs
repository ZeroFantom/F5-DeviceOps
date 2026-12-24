using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using F5.Shared;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace F5.AgentInternal.Automation;

// The watchdog may be elevated, the NVIDIA client must not be. No launching,
// foreground switching, input injection or exporting CEF documents.
internal static class GameReadyClient {
    internal const string Verified="nv-client-verified",NoChange="nv-client-no-change",Unverified="nv-client-unverified";
    const string Driver="Выберите предпочтительный драйвер", Game="Драйвер Game Ready Для игроков",
        Studio="Драйвер NVIDIA Studio Для разработчиков", GameText="Драйверы GeForce Game Ready настраиваются",
        StudioText="Драйверы NVIDIA Studio обеспечивают для художников, авторов и разработчиков 3D-графики",
        Optimize="Оптимизируйте игры и приложения для творчества", Overlay="Включить оверлей NVIDIA",
        Rewards="Активируйте эксклюзивные награды", Notes="Сведения о версии", Next="ДАЛЕЕ",
        Enter="ПЕРЕЙТИ К ПРИЛОЖЕНИЮ", Check="Проверить наличие обновлений", Drivers="Драйверы";
    const string Unconfirmed="NVIDIA App · проверка не подтверждена. ";
    static readonly Regex DialogId=new(@"\Amat-mdc-dialog-[0-9]{1,9}\z");
    static readonly Regex SwitchId=new(@"\Amat-mdc-slide-toggle-[0-9]{1,9}-button\z");
    static readonly Regex VersionLabel=new(@"\AУстановлено [-–—] Драйвер GeForce Game Ready Версия: ([0-9]{3}\.[0-9]{2})(?: [-–—] Дата выпуска: .{1,96})?\z");
    static readonly Regex OfferLabel=new(@"\AДоступно [-–—] Драйвер GeForce Game Ready Версия: ([0-9]{3}\.[0-9]{2})(?: [-–—] Дата выпуска: .{1,96})?\z");
    static readonly Regex Spaces=new(@"\s+");
    static string Label(string? raw)=>raw is {Length:<=1024}?Spaces.Replace(raw," ").Trim():"";
    enum Step { Wait,SelectGame,DriverNext,Disable,OptimizeNext,OverlayNext,SkipLogin,CloseNotes,OpenDrivers,Refresh,Download,Install,Express,Success,Stop }
    sealed record Item(ControlType Type,string Name,string Id="",bool? On=null,bool Enabled=true,AutomationElement? Element=null,string? Offer=null);
    sealed record Plan(Step Step,Item? Target=null,string? Reason=null);
    static bool Transfer(Step step)=>step is Step.Download or Step.Install or Step.Express;
    static bool Restricted(string name)=>Regex.IsMatch(name,@"лицензи|соглашени|конфиденциальн|принимаю|передач[еуа] данных|перезагруз|перезапуск|restart|reboot|agree and|privacy|license",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static bool Caption(string name,string known)=>string.Equals(name,known,StringComparison.OrdinalIgnoreCase);
    static bool ExpressButton(string name)=>Caption(name,"Экспресс-установка")||Caption(name,"Экспресс");
    static Plan Decide(Item[] items,bool dialog,string expected,bool requested,bool disappeared,bool allowUpdate=false,IReadOnlySet<Step>? done=null){
        bool Text(string label)=>items.Any(x=>x.Type==ControlType.Text&&x.Name==label);
        bool Starts(string text)=>items.Any(x=>x.Type==ControlType.Text&&x.Name.StartsWith(text,StringComparison.Ordinal));
        Item? One(Func<Item,bool> match)=>items.Where(x=>x.Type==ControlType.Button&&match(x)).Take(2).ToArray() is [var item]?item:null;
        Item? Button(string name)=>One(x=>x.Name==name);
        Plan Use(Step action,Item? control)=>control is {Enabled:true}?new(action,control):new(Step.Wait);
        Plan Unknown(string reason)=>new(Step.Stop,null,reason);
        bool Did(Step action)=>done?.Contains(action)==true;
        if(requested&&allowUpdate&&items.Any(x=>Restricted(x.Name)))return Unknown("Проверьте условия или запрос перезагрузки на ПК.");
        if(requested&&allowUpdate&&items.Any(x=>x.Type==ControlType.Text&&
           (x.Name.StartsWith("Не удалось",StringComparison.OrdinalIgnoreCase)||x.Name.StartsWith("Ошибка",StringComparison.OrdinalIgnoreCase))))
            return Unknown("NVIDIA App сообщила об ошибке. Проверьте приложение на ПК.");
        if(dialog){
            if(requested&&disappeared&&allowUpdate&&Did(Step.Install)&&!Did(Step.Express)){
                // The installation dialog can replace the entire page. Require its
                // own Game Ready identity, exact version and a distinct express button.
                var express=One(x=>ExpressButton(x.Name));
                if(!Text("Драйвер GeForce Game Ready")||!Text("Версия: "+expected)||express==null||
                    items.Any(x=>x.Name.Contains("Studio",StringComparison.OrdinalIgnoreCase)||x.Name.StartsWith("Версия: ")&&x.Name!="Версия: "+expected))
                    return Unknown("Не подтверждены версия и кнопка экспресс-установки.");
                return Use(Step.Express,express);
            }
            if(requested)return Unknown("Во время проверки появилось дополнительное окно.");
            var titles=new[]{Driver,Optimize,Overlay,Rewards,Notes}.Where(Text).ToArray();
            if(titles is not [var title])return Unknown("Проверьте открытый диалог приложения.");
            switch(title){
                case Driver:
                    var game=Button(Game);
                    if(game==null||Button(Studio)==null||Starts(GameText)==Starts(StudioText))return new(Step.Wait);
                    if(Starts(StudioText))return game.On==true?new(Step.Wait):Use(Step.SelectGame,game);
                    return game.On==false?new(Step.Wait):Use(Step.DriverNext,Button(Next));
                case Optimize:
                    var toggle=One(x=>SwitchId.IsMatch(x.Id));
                    if(toggle?.On==true)return Use(Step.Disable,toggle);
                    return toggle?.On==false?Use(Step.OptimizeNext,Button(Next)):new(Step.Wait);
                case Overlay:
                    return Starts("Включение")?new(Step.Wait):Use(Step.OverlayNext,Button(Next));
                case Rewards:
                    return Use(Step.SkipLogin,Button(Enter));
                case Notes:
                    return Starts("What's new in NVIDIA App")?Use(Step.CloseNotes,Button("ЗАКРЫТЬ")):
                        Unknown("Не удалось распознать сведения о версии.");
            }
        }
        if(!Text(Drivers)){
            if(requested)return new(Step.Wait);
            return Use(Step.OpenDrivers,One(x=>x.Name is Drivers or "Драйверы, has notification"));
        }
        if(Button("Драйвер Game Ready")==null)return new(Step.Wait);
        var check=Button(Check);
        if(!requested)return Use(Step.Refresh,check);
        if(!disappeared)return new(Step.Wait);
        var installing=Did(Step.Install);
        if(!installing&&!Did(Step.Download)&&check is not {Enabled:true})return new(Step.Wait);
        var installed=items.Where(x=>x.Type==ControlType.Group&&x.Name.StartsWith("Установлено ",StringComparison.Ordinal))
            .Select(x=>VersionLabel.Match(x.Name)).Where(m=>m.Success).Take(2).ToArray();
        if(installed is not [var row])return installing?new(Step.Wait):
            Unknown("Установленная версия Game Ready не подтверждена в разделе «Драйверы».");
        var current=row.Groups[1].Value;
        if(current==expected)return check is {Enabled:true}&&Text("Обновлено")?new(Step.Success):new(Step.Wait);
        if(!allowUpdate||!Version.TryParse(current,out var old)||!Version.TryParse(expected,out var target)||old>=target)
            return Unknown("Установленная версия Game Ready отличается от ожидаемой. Проверьте версию в Windows.");
        if(Did(Step.Express))return new(Step.Wait);
        var offers=items.Where(x=>x.Type==ControlType.Group&&x.Name.StartsWith("Доступно ",StringComparison.Ordinal)).Take(2).ToArray();
        if(offers.Length==0&&installing)return new(Step.Wait);
        if(offers is not [var offer]||OfferLabel.Match(offer.Name).Groups[1].Value!=expected||Text("Обновлено"))
            return Unknown("В NVIDIA App нет однозначного предложения ожидаемой версии Game Ready.");
        var actions=items.Where(x=>x.Type==ControlType.Button&&x.Enabled&&x.Offer==offer.Name&&
            (Caption(x.Name,"Загрузить")||Caption(x.Name,"Установить")||ExpressButton(x.Name))).Take(2).ToArray();
        if(actions.Length==0&&(installing||Did(Step.Download)&&items.Any(x=>x.Name.StartsWith("Загрузка",StringComparison.OrdinalIgnoreCase))))
            return new(Step.Wait);
        if(actions is not [var command])return Unknown("Не найдена однозначная кнопка загрузки или установки в карточке Game Ready.");
        if(installing)return ExpressButton(command.Name)?Use(Step.Express,command):new(Step.Wait);
        if(Caption(command.Name,"Загрузить"))return Did(Step.Download)?new(Step.Wait):Use(Step.Download,command);
        if(Caption(command.Name,"Установить"))return Use(Step.Install,command);
        return Unknown("Не подтверждён переход к экспресс-установке.");
    }

    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string? cls,string title);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out int pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd,uint relation);
    static (IntPtr Window,int Pid) Find(){
        (IntPtr Window,int Pid) found=default;
        var seen=new HashSet<IntPtr>();
        for(var h=FindWindowEx(0,0,null,"NVIDIA");h!=0;h=FindWindowEx(0,h,null,"NVIDIA")){
            if(!seen.Add(h)||seen.Count>32)return default;
            if(!IsWindowVisible(h))continue;
            if(found.Window!=0||!IsWindowEnabled(h)||IsIconic(h)||GetWindow(h,4)!=0||
                GetWindowThreadProcessId(h,out var pid)==0||pid<=0)return default;
            found=(h,pid);
        }
        return found;
    }
    static bool Available(AutomationElement e,int pid)=>e.Properties.ProcessId.ValueOrDefault==pid&&
        e.Properties.IsOffscreen.TryGetValue(out var hidden)&&!hidden&&!e.Properties.IsPassword.ValueOrDefault;
    static bool? State(AutomationElement e)=>e.Patterns.Toggle.IsSupported?
        e.Patterns.Toggle.Pattern.ToggleState.Value switch{ToggleState.On=>true,ToggleState.Off=>false,_=>null}:null;
    // An Install button from another section (e.g. an app update) is not a driver action.
    static string? OfferAncestor(AutomationElement button,int pid){
        var parent=button.Parent;
        for(int n=0;parent!=null&&n<12;n++,parent=parent.Parent){
            if(parent.Properties.ProcessId.ValueOrDefault!=pid||parent.ControlType==ControlType.Window)break;
            if(parent.ControlType!=ControlType.Group)continue;
            var name=Label(parent.Properties.Name.ValueOrDefault);
            if(name.StartsWith("Доступно ",StringComparison.Ordinal)||name.StartsWith("Установлено ",StringComparison.Ordinal))
                return Available(parent,pid)&&OfferLabel.IsMatch(name)?name:null;
        }
        return null;
    }
    static Plan Read(AutomationElement root,int pid,string expected,bool allowUpdate,HashSet<Step> done,bool disappeared){
        var groups=root.FindAllDescendants(cf=>cf.ByControlType(ControlType.Group).Or(cf.ByControlType(ControlType.Window)));
        if(groups.Length>1024)return new(Step.Stop,null,"Слишком много элементов в окне.");
        var dialogs=groups.Where(e=>!e.Properties.IsOffscreen.ValueOrDefault&&
            (e.ControlType==ControlType.Window||e.Properties.IsDialog.ValueOrDefault||
             e.Properties.AriaRole.ValueOrDefault is "dialog" or "alertdialog"||
             UiaSupport.OptionalId(e).StartsWith("mat-mdc-dialog-",StringComparison.Ordinal))).Take(2).ToArray();
        if(dialogs.Length>1||dialogs is [var d]&&(!Available(d,pid)||d.ControlType!=ControlType.Group||
            !DialogId.IsMatch(UiaSupport.OptionalId(d))))return new(Step.Stop,null,"Открыт другой диалог.");
        var scope=dialogs.FirstOrDefault()??root;
        var controls=scope.FindAllDescendants(cf=>cf.ByProcessId(pid).And(cf.ByControlType(ControlType.Button)
            .Or(cf.ByControlType(ControlType.Text)).Or(cf.ByControlType(ControlType.Group))));
        if(controls.Length>1800)return new(Step.Stop,null,"Неизвестная разметка окна.");
        var items=new List<Item>();
        foreach(var e in controls){
            if(!Available(e,pid))continue;
            var type=e.ControlType;
            var name=Label(e.Properties.Name.ValueOrDefault);
            var id=type==ControlType.Button?UiaSupport.OptionalId(e):"";
            var toggle=type==ControlType.Button&&(name==Game||SwitchId.IsMatch(id));
            var offer=allowUpdate&&type==ControlType.Button&&(Caption(name,"Загрузить")||Caption(name,"Установить")||ExpressButton(name))
                ?OfferAncestor(e,pid):null;
            items.Add(new(type,name,id,toggle?State(e):null,e.Properties.IsEnabled.ValueOrDefault,e,offer));
        }
        return Decide(items.ToArray(),dialogs.Length!=0,expected,done.Contains(Step.Refresh),disappeared,allowUpdate,done);
    }
    static string Status(Step step)=>step switch{
        Step.SelectGame=>"Выбор Game Ready",Step.DriverNext=>"Game Ready выбран",
        Step.Disable=>"Отключение автооптимизации",Step.OptimizeNext=>"Автооптимизация отключена",
        Step.OverlayNext=>"Сохранение режима оверлея",Step.SkipLogin=>"Продолжение без входа",
        Step.CloseNotes=>"Закрытие сведений о версии",Step.OpenDrivers=>"Переход к драйверам",
        Step.Refresh=>"Проверка обновлений Game Ready",Step.Download=>"Загрузка подтверждённой версии Game Ready",
        Step.Install=>"Запуск установки Game Ready",Step.Express=>"Экспресс-установка Game Ready",_=>"Проверка состояния"
    };
    internal static string Verify(string expectedVersion,Action beforeStep,Action<string> progress,bool allowUpdate=false){
        // Never classify a provider exception after a transfer attempt as safe to retry.
        bool attempted=false;
        string outcome=VerifyCore(expectedVersion,beforeStep,progress,allowUpdate,()=>attempted=true);
        if(outcome==Verified)return Verified;
        progress(outcome);
        return attempted?Unverified:NoChange;
    }
    static string VerifyCore(string expectedVersion,Action beforeStep,Action<string> progress,bool allowUpdate,Action markAttempt){
        if(expectedVersion==null||!Regex.IsMatch(expectedVersion,@"\A[0-9]{3}\.[0-9]{2}\z"))return Unconfirmed+"Не задана версия драйвера.";
        var watch=Stopwatch.StartNew();
        var budget=allowUpdate?TimeSpan.FromMinutes(22):TimeSpan.FromSeconds(65);
        bool Expired()=>watch.Elapsed>=budget;
        try{
            (IntPtr Window,int Pid) target;
            var waitForWindow=TimeSpan.FromSeconds(35);
            while(true){
                beforeStep();
                if(!Program.DesktopReady())return Unconfirmed+"Нужен активный разблокированный рабочий стол Windows.";
                target=Find();
                if(target.Window!=0)break;
                var remaining=waitForWindow-watch.Elapsed;
                if(remaining<=TimeSpan.Zero)return Unconfirmed+"За 35 секунд не найдено одно открытое окно NVIDIA App.";
                Thread.Sleep((int)Math.Min(500,Math.Ceiling(remaining.TotalMilliseconds)));
            }
            using var client=Process.GetProcessById(target.Pid);
            _=client.SafeHandle;
            long started=client.StartTime.ToUniversalTime().Ticks;
            var folder=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var path=Path.Combine(folder,@"NVIDIA Corporation\NVIDIA App\CEF\NVIDIA App.exe");
            bool Same()=>!Expired()&&Program.DesktopReady()&&!client.HasExited&&Find()==target&&
                client.StartTime.ToUniversalTime().Ticks==started&&FreeWindowPolicy.Allowed(client)&&
                string.Equals(client.MainModule?.FileName,path,StringComparison.OrdinalIgnoreCase);
            if(folder.Length==0||!Same())return Unconfirmed+"Проверьте процесс NVIDIA App и его права.";
            LauncherWorkflow.RequireOrdinaryFile(path);
            using var pin=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(!GuestAppPilot.Trusted(client,"nvidia-app",true)||!Same())return Unconfirmed+"Не подтверждён издатель NVIDIA App.";
            using var automation=new UIA3Automation();
            var done=new HashSet<Step>();
            bool disappeared=false;
            var lastAction=watch.Elapsed;
            string reason="Не удалось распознать текущий экран.";
            AutomationElement? Root(){
                beforeStep();
                if(!Same())return null;
                var root=automation.FromHandle(target.Window);
                return root.Properties.NativeWindowHandle.ValueOrDefault==target.Window&&root.Properties.Name.ValueOrDefault=="NVIDIA"&&
                    root.Properties.IsEnabled.ValueOrDefault&&FreeWindowPolicy.SafeRoot(root,target.Pid)?root:null;
            }
            while(!Expired()){
                if(!done.Any(Transfer)&&watch.Elapsed-lastAction>TimeSpan.FromSeconds(35))return Unconfirmed+reason;
                var root=Root();
                if(root==null)return Unconfirmed+"Окно приложения изменилось.";
                bool checking=done.Contains(Step.Refresh);
                // Observe the button disappear and return. A pre-existing 'Обновлено' is stale.
                if(checking&&!disappeared){
                    if(root.FindFirstDescendant(cf=>cf.ByProcessId(target.Pid).And(cf.ByControlType(ControlType.Button))
                        .And(cf.ByName(Check)))==null)disappeared=true;
                    else {Thread.Sleep(65);continue;}
                }
                var plan=Read(root,target.Pid,expectedVersion,allowUpdate,done,disappeared);
                if(plan.Step==Step.Stop)return Unconfirmed+plan.Reason;
                if(plan.Step==Step.Success)return Same()?Verified:Unconfirmed+"Окно приложения изменилось.";
                if(plan.Step==Step.Wait||done.Contains(plan.Step)){Thread.Sleep(done.Any(Transfer)?1200:350);continue;}
                progress("NVIDIA App · "+Status(plan.Step));
                var fresh=Root();
                if(fresh==null)return Unconfirmed+"Окно приложения изменилось.";
                var repeat=Read(fresh,target.Pid,expectedVersion,allowUpdate,done,disappeared);
                if(repeat.Step!=plan.Step||repeat.Target is not {Element:{} button} item||plan.Target==null||
                    item.Name!=plan.Target.Name||item.Id!=plan.Target.Id||item.Offer!=plan.Target.Offer)
                    return Unconfirmed+"Элементы управления изменились.";
                beforeStep();
                if(!Same()||!Available(button,target.Pid)||!button.Properties.IsEnabled.ValueOrDefault||
                   button.ControlType!=ControlType.Button||Label(button.Name)!=item.Name||UiaSupport.OptionalId(button)!=item.Id||
                   item.Offer!=null&&OfferAncestor(button,target.Pid)!=item.Offer)
                    return Unconfirmed+"Кнопка недоступна.";
                done.Add(plan.Step);
                lastAction=watch.Elapsed;
                reason=plan.Step switch{
                    Step.Refresh=>"Не получен свежий ответ о версии Game Ready.",
                    Step.Download=>"Загрузка не подтверждена. Проверьте карточку Game Ready.",
                    Step.Install or Step.Express=>"Не подтверждено завершение установки. Проверьте версию в Windows.",
                    _=>"Переход на следующий экран не подтверждён."
                };
                if(plan.Step==Step.Disable){
                    if(State(button)!=true)return Unconfirmed+"Не подтверждено состояние автооптимизации.";
                    button.Patterns.Toggle.Pattern.Toggle();
                }else if(plan.Step==Step.SelectGame&&button.Patterns.Toggle.IsSupported){
                    if(State(button)!=false)return Unconfirmed+"Не подтверждён выбор Studio.";
                    button.Patterns.Toggle.Pattern.Toggle();
                }else if(button.Patterns.Invoke.IsSupported){
                    var invoke=button.Patterns.Invoke.Pattern;
                    if(Transfer(plan.Step))markAttempt();
                    invoke.Invoke();
                }
                else return Unconfirmed+"Кнопка недоступна через UI Automation.";
                if(plan.Step!=Step.Refresh)Thread.Sleep(500);
            }
            return Unconfirmed+reason;
        }catch(Exception e) when(e is not (OperationCanceledException or OutOfMemoryException or InstallerCancellation.ReviewRequired)){
            return Unconfirmed+"Проверьте окно NVIDIA App и доступ к UI Automation.";
        }
    }

    internal static void SelfTest(){
        const string version="621.47";
        Item Text(string name)=>new(ControlType.Text,name);
        Item Button(string name)=>new(ControlType.Button,name);
        void Expect(Step step,Item[] page,bool dialog=true,bool requested=false,bool disappeared=false){
            if(Decide(page,dialog,version,requested,disappeared).Step!=step)throw new InvalidOperationException("NVIDIA App step "+step);
        }
        Item[] drivers=[Text(Driver),Button(Game),Button(Studio),Button(Next)];
        Expect(Step.SelectGame,[..drivers,Text(StudioText+" и других специалистов")]);
        Expect(Step.DriverNext,[..drivers,Text(GameText+" для игр")]);
        Expect(Step.Wait,drivers);
        Expect(Step.Wait,[..drivers,Text(GameText),Text(StudioText)]);
        Expect(Step.Wait,[..drivers,Text(GameText),Button(Next)]);
        var toggle=Button("") with{Id="mat-mdc-slide-toggle-17-button"};
        Item[] optimize=[Text(Optimize),Button(Next),Button("") with{Id="mat-mdc-slide-toggle-17"}];
        Expect(Step.Disable,[..optimize,toggle with{On=true}]);
        Expect(Step.OptimizeNext,[..optimize,toggle with{On=false}]);
        Expect(Step.Wait,[..optimize,toggle]);
        Expect(Step.Wait,[..optimize,toggle with{On=true},toggle with{On=false}]);
        Expect(Step.Wait,[Text(Overlay),Text("Включение..."),Button(Next)]);
        Expect(Step.OverlayNext,[Text(Overlay),Button(Next)]);
        Expect(Step.SkipLogin,[Text(Rewards),Button("ВХОД"),Button(Enter)]);
        Expect(Step.Wait,[Text(Rewards),Button("ВХОД")]);
        Expect(Step.CloseNotes,[Text(Notes),Text("What's new in NVIDIA App 11.0.9"),Button("ЗАКРЫТЬ")]);
        Expect(Step.Stop,[Text(Notes),Button("ЗАКРЫТЬ")]);
        Expect(Step.Stop,[Text("Условия"),Button(Next)]);
        Expect(Step.OpenDrivers,[Button(Drivers)],false);
        Expect(Step.OpenDrivers,[Button("Драйверы, has notification")],false);
        Item[] page=[Text(Drivers),Button("Драйвер Game Ready"),Button(Check),Button("Переустановить"),Text("Обновлено")];
        var installed=new Item(ControlType.Group,"Установлено - Драйвер GeForce Game Ready Версия: 621.47");
        // On an already-open Drivers page, the sidebar may still show a notification.
        // Refresh explicitly instead of opening the same page or trusting a stale label.
        Expect(Step.Refresh,[..page,installed,Button("Драйверы, has notification")],false);
        Expect(Step.Refresh,[..page,installed],false);
        Expect(Step.Wait,[..page,installed],false,true);
        Expect(Step.Success,[..page,installed],false,true,true);
        Expect(Step.Success,[..page,installed with{Name=installed.Name+" - Дата выпуска: Tue Dec 1, 2026"}],false,true,true);
        Expect(Step.Stop,[..page,installed with{Name=installed.Name.Replace("Установлено","Доступно")}],false,true,true);
        Expect(Step.Stop,[..page,installed with{Name=installed.Name.Replace("621.47","621.40")}],false,true,true);
        Expect(Step.Wait,[..page[..^1],installed],false,true,true);
        var offer=installed with{Name=installed.Name.Replace("Установлено","Доступно")};
        var previous=installed with{Name=installed.Name.Replace("621.47","621.40")};
        var download=Button("ЗАГРУЗИТЬ") with{Offer=offer.Name};
        var install=Button("УСТАНОВИТЬ") with{Offer=offer.Name};
        var express=Button("ЭКСПРЕСС-УСТАНОВКА");
        Item[] update=[..page[..^1],previous,offer];
        void Update(Step expected,Item[] snapshot,bool dialog=false,params Step[] completed){
            var done=completed.ToHashSet();
            if(Decide(snapshot,dialog,version,true,true,true,done).Step!=expected)
                throw new InvalidOperationException("NVIDIA App update step "+expected);
        }
        Expect(Step.Stop,[..update,download],false,true,true);
        Update(Step.Download,[..update,download]);
        Update(Step.Wait,[..update,download],false,Step.Download);
        Update(Step.Wait,[..update,Text("Загрузка...")],false,Step.Download);
        Update(Step.Install,[..update,install],false,Step.Download);
        Update(Step.Wait,[..update,install],false,Step.Download,Step.Install);
        Update(Step.Stop,[..update,install,download]);
        Update(Step.Stop,[..update,Button("ЗАГРУЗИТЬ")]);
        Update(Step.Stop,[..update,Button("ПЕРЕУСТАНОВИТЬ") with{Offer=offer.Name}]);
        Update(Step.Stop,[..update,download,Text("Лицензионное соглашение")]);
        Update(Step.Stop,[..update,download,Text("Требуется перезагрузка")]);
        Update(Step.Stop,[..update,download,offer]);
        Update(Step.Stop,[..page[..^1],previous,offer with{Name=offer.Name.Replace("Game Ready","Studio")},download]);
        Update(Step.Stop,[..page[..^1],previous,offer with{Name=offer.Name.Replace(version,"621.48")},download]);
        Update(Step.Stop,[..page[..^1],previous with{Name=previous.Name.Replace("621.40","621.48")},offer,download]);
        Item[] installDialog=[Text("Драйвер GeForce Game Ready"),Text("Версия: "+version),express];
        Update(Step.Stop,installDialog,true);
        Update(Step.Express,installDialog,true,Step.Install);
        Update(Step.Stop,[..installDialog,Text("Условия лицензии")],true,Step.Install);
        Update(Step.Stop,[..installDialog,Text("Версия: 621.48")],true,Step.Install);
        Update(Step.Success,[..page,installed],false,Step.Install,Step.Express);
        Update(Step.Wait,[..update,install],false,Step.Install,Step.Express);
        if(!Transfer(Step.Install)||!Transfer(Step.Download)||!Transfer(Step.Express)||Transfer(Step.Refresh))
            throw new InvalidOperationException("NVIDIA App transfer boundary");
        if(!DialogId.IsMatch("mat-mdc-dialog-32")||DialogId.IsMatch("mat-mdc-dialog-X"))
            throw new InvalidOperationException("NVIDIA App dialog identity");
        Console.WriteLine("PASS: NVIDIA App onboarding, scoped controls and fresh installed Game Ready version");
    }
}
