using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using F5.Shared;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace F5.AgentInternal.Automation;

internal static partial class Program {
    // Recording is initiated from Studio but the operator selects the source on the station.
    // The local service owns authentication; neither an admin secret nor a service key is sent to this process.
    sealed class RecordingWindow : F5Dialog {
        internal RecordingWindow(string session):base("Запись действий",550,445){
            var panel=new RecordingPanel(this,session);
            Topmost=true;Body=panel;
            Opened+=async(_,_)=>{await panel.Run();Close();};
            Closing+=(_,e)=>{if(!panel.Finished){e.Cancel=true;panel.End();}};
            PropertyChanged+=(_,e)=>{
                if(e.Property==WindowStateProperty&&WindowState==WindowState.Minimized||
                   e.Property==IsVisibleProperty&&!IsVisible)panel.End();
            };
        }
    }

    static async Task PresentRecorder(LocalWindow owner,string session,CancellationToken cancel){
        var panel=new RecordingPanel(owner,session);
        var visible=owner.ShowInteractionAsync("Запись действий",panel,cancel:cancel,wide:true,dismissOnDeactivate:false);
        if(visible.IsCompleted)throw new OperationCanceledException();
        var top=owner.Topmost;var prior=owner.WindowState;var position=owner.Position;
        double width=owner.Width,height=owner.Height,minWidth=owner.MinWidth,minHeight=owner.MinHeight;
        try{
            owner.Topmost=true;
            await panel.Run();
        }finally{
            panel.End();owner.Topmost=top;
            owner.MinWidth=minWidth;owner.MinHeight=minHeight;
            owner.Width=width;owner.Height=height;owner.Position=position;
            if(owner.IsVisible&&owner.WindowState!=WindowState.Minimized){
                owner.WindowState=prior;Ui.FitWindow(owner);
            }
            owner.FinishInteraction(panel);
        }
        await visible;
    }

    sealed class RecordingPanel : UserControl {
        readonly Window owner;
        readonly string id;
        string? target,application,sha,problem,verifiedInstaller;
        readonly TextBlock status=Ui.Text("Подключаемся к Studio…",17),info=Ui.Text(""),last=Ui.Text("");
        readonly TextBlock notice=Ui.Text("",13);
        readonly ListBox windows=new(){IsVisible=false,MaxHeight=200};
        readonly Button begin=Ui.ActionButton("Начать запись",true),refresh=Ui.Button("Обновить окна"),pause=Ui.Button("Пауза"),stop=Ui.Button("Отмена");
        WindowCapture? capture;
        Process? source;
        bool stopping,finished,localPause,remotePause,preparing,loading,claimed;
        long lastContact;
        internal RecordingPanel(Window owner,string session){
            this.owner=owner;id=session;
            begin.IsVisible=refresh.IsVisible=pause.IsVisible=false;
            last.IsVisible=notice.IsVisible=false;
            var actions=new WrapPanel{Orientation=Orientation.Horizontal,Children={begin,refresh,pause,stop}};
            var layout=new Grid{Margin=new Thickness(18,12),RowDefinitions=new RowDefinitions("*,Auto"),RowSpacing=10};
            layout.Children.Add(new ScrollViewer{Content=new StackPanel{Spacing=10,Children={status,info,notice,windows,last}}});
            Grid.SetRow(actions,1);layout.Children.Add(actions);Content=layout;
            begin.Click+=async(_,_)=>await Begin();
            refresh.Click+=async(_,_)=>await RefreshWindows();
            windows.SelectionChanged+=(_,_)=>UpdateActions();
            pause.Click+=(_,_)=>{localPause=!localPause;capture?.Pause(localPause||remotePause);pause.Content=localPause?"Продолжить":"Пауза";};
            stop.Click+=(_,_)=>End();
            DetachedFromVisualTree+=(_,_)=>End();
        }
        internal bool Finished=>finished;
        internal void End()=>Stop(capture==null?"cancelled":null);
        bool Presented()=>owner.IsVisible&&owner.WindowState!=WindowState.Minimized&&IsEffectivelyVisible&&
            TopLevel.GetTopLevel(this)==owner&&(owner is not LocalWindow local||local.interactionLayer.Current(this));
        void Stop(string? error=null){
            if(stopping)return;
            stopping=true;problem=error;capture?.Stop();
            begin.IsEnabled=pause.IsEnabled=refresh.IsEnabled=stop.IsEnabled=windows.IsEnabled=false;
            status.Text="Завершаем сеанс…";
        }
        bool CanStart()=>!stopping&&!finished&&Presented()&&Environment.TickCount64-lastContact<5_000&&DesktopReady();
        static string TitleFor(string kind)=>kind switch{
            "free"=>RecordingProtocol.MultiWindow,"application"=>"Одно окно",
            CommandId.UpdateGhub=>"Logitech G HUB",CommandId.UpdateNvidiaApp=>"NVIDIA App",CommandId.UpdateNvidiaDriver=>"Драйвер NVIDIA",
            _=>LauncherWorkflow.FromKind(kind)?.Name??GuestScenarioCatalog.Find(kind)?.Name??"Выбранное приложение"
        };
        void UpdateActions(){
            var ready=!stopping&&!finished&&!preparing&&!loading&&target!=null&&capture==null;
            refresh.IsEnabled=windows.IsEnabled=ready;
            begin.IsEnabled=ready&&(!windows.IsVisible||windows.SelectedItem is WindowChoice);
        }
        void RequestConsent(string kind){
            target=kind;
            begin.IsVisible=notice.IsVisible=true;
            info.Text=TitleFor(kind)+" · Запрос администратора из Studio";
            if(RecordingProtocol.Installer(kind)){
                notice.Text="Выберите официальный установщик. Запуск и запись потребуют вашего подтверждения.";
                begin.Content="Выбрать установщик";
                if(owner is RecordingWindow)owner.Height=270;
            }else if(kind=="free"){
                notice.Text="После вашего согласия запись будет следовать за активным окном. В Studio передаются имена программ, названия нажатых кнопок, вкладок и выбранных ярлыков. Нажатия клавиш и содержимое полей не записываются. Запись можно приостановить или завершить здесь.";
                begin.Content="Разрешить запись в нескольких окнах";
                if(owner is RecordingWindow)owner.Height=310;
            }else{
                notice.Text="Выберите окно. В Studio передаются имя программы и названия кнопок, вкладок и выбранных ярлыков. Ввод с клавиатуры не записывается.";
                begin.Content="Записывать выбранное окно";
                refresh.IsVisible=windows.IsVisible=true;
                _=RefreshWindows();
            }
            UpdateActions();
            Ui.FitWindow(owner);
            owner.Activate();
        }

        // Captions are only shown to the person choosing the window. Never send them to Studio.
        sealed record WindowChoice(IntPtr Handle,int Pid,DateTime Started,string Name,string Caption){
            public override string ToString()=>Name+"  ·  "+Caption;
        }
        delegate bool WindowCallback(IntPtr hwnd,IntPtr data);
        [DllImport("user32.dll")]static extern bool EnumWindows(WindowCallback callback,IntPtr data);
        [DllImport("user32.dll")]static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")]static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")]static extern bool ShowWindowAsync(IntPtr hwnd,int command);
        [DllImport("user32.dll")]static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetWindowText(IntPtr hwnd,StringBuilder text,int count);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string cls,string? title);
        [DllImport("dwmapi.dll")]static extern int DwmGetWindowAttribute(IntPtr hwnd,int attribute,out int value,int size);
        static WindowChoice? DescribeWindow(IntPtr hwnd,Process process,int session,string kind){
            if(!IsWindowVisible(hwnd)||GetWindowThreadProcessId(hwnd,out var owner)==0||owner!=process.Id||
               process.HasExited||process.SessionId!=session||process.Id==Environment.ProcessId||
               DwmGetWindowAttribute(hwnd,14,out var cloaked,sizeof(int))==0&&cloaked!=0)return null; // DWMWA_CLOAKED
            var name=process.ProcessName;
            if(!RecordingProtocol.AllowedApplication(name))return null;
            var text=new StringBuilder(160);
            GetWindowText(hwnd,text,text.Capacity);
            var caption=text.ToString().Trim();
            if(kind!="application"){
                if(!GuestScenarioCatalog.Title(kind,caption)||
                   !string.Equals(process.MainModule?.FileName,Path.Combine(Environment.SystemDirectory,"rundll32.exe"),StringComparison.OrdinalIgnoreCase))return null;
            }else if(name.Equals("explorer",StringComparison.OrdinalIgnoreCase)&&
                     FindWindowEx(hwnd,IntPtr.Zero,"SHELLDLL_DefView",null)!=IntPtr.Zero){
                var cls=new StringBuilder(64);
                GetClassName(hwnd,cls,cls.Capacity);
                if(cls.ToString() is "WorkerW" or "Progman")caption="Рабочий стол";
            }
            if(string.IsNullOrWhiteSpace(caption))return null;
            return new(hwnd,process.Id,process.StartTime.ToUniversalTime(),name,caption);
        }
        static List<WindowChoice> VisibleWindows(string kind){
            using var self=Process.GetCurrentProcess();
            var session=self.SessionId;
            List<WindowChoice> choices=[];
            EnumWindows((hwnd,_)=>{
                try{
                    if(!IsWindowVisible(hwnd)||GetWindowThreadProcessId(hwnd,out var pid)==0||pid==0||pid==Environment.ProcessId)return true;
                    using var process=Process.GetProcessById((int)pid);
                    if(DescribeWindow(hwnd,process,session,kind) is {} choice)choices.Add(choice);
                }catch(Exception e) when(e is not OutOfMemoryException){/* Closed or inaccessible window. */}
                return true;
            },IntPtr.Zero);
            return choices;
        }
        async Task RefreshWindows(){
            if(loading||preparing||target==null||stopping||capture!=null)return;
            var kind=target;
            loading=true;windows.ItemsSource=null;UpdateActions();
            info.Text="Ищем открытые окна…";
            try{
                var items=await Task.Run(()=>VisibleWindows(kind));
                if(stopping||finished)return;
                windows.ItemsSource=items;
                info.Text=items.Count>0?TitleFor(kind)+" · Запрос администратора из Studio":
                    kind=="application"?"Откройте нужное приложение и обновите список.":"Откройте «"+TitleFor(kind)+"» и обновите список.";
            }catch(Exception e) when(e is not OutOfMemoryException){info.Text="Не удалось получить список окон. Обновите список.";}
            finally{loading=false;UpdateActions();}
            if(owner.IsActive&&windows.IsEnabled&&windows.ItemCount>0)windows.Focus();
        }
        async Task<FileStream?> TakeRecordingLock(){
            // The service briefly owns this file during each heartbeat. Never wait
            // indefinitely or claim an installer after the operator stops the session.
            for(int i=0;i<24&&CanStart();i++){
                try{return new FileStream(Path.Combine(Root,StationFiles.OperationLock),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
                catch(IOException){await Task.Delay(150);}
            }
            return null;
        }
        async Task ChooseInstaller(string kind,string file){
            string? path;
            // Keep the native file chooser above its owner. All consent stays in this window.
            owner.Topmost=false;
            try{path=await Ui.Pick(owner,"Официальный установщик (*.exe)|*.exe");}
            finally{if(!stopping&&!finished&&Presented()){owner.Topmost=true;owner.Activate();}}
            if(path==null||!CanStart())return;
            info.Text="Проверяем подпись, издателя и SHA-256…";
            var digest=await Task.Run(()=>{
                if(!Path.GetExtension(path).Equals(".exe",StringComparison.OrdinalIgnoreCase)||
                   new FileInfo(path).Length is <=0 or >CentralAssets.MaxPackage)throw new InvalidDataException();
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.Copy(path,file,false);
                using var stream=File.OpenRead(file);
                var hash=Convert.ToHexString(SHA256.HashData(stream));
                Verify(file,new InstallerRequest(id,kind,hash,DateTimeOffset.UtcNow.AddMinutes(2)));
                return hash;
            });
            if(!CanStart()){Stop("expired");return;}
            verifiedInstaller=digest;
            info.Text="Проверенный установщик · "+TitleFor(kind);
            notice.Text="Установка реальная. В Studio передаются названия шагов и кнопок установщика. Завершение записи не закроет установщик.";
            begin.Content="Запустить установщик и записать";
        }
        static Process? CheckSelection(WindowChoice choice,string kind){
            Process? candidate=null;
            try{
                using var self=Process.GetCurrentProcess();
                candidate=Process.GetProcessById(choice.Pid);
                var current=DescribeWindow(choice.Handle,candidate,self.SessionId,kind);
                if(current!=null&&current.Started==choice.Started&&current.Name==choice.Name)return candidate;
            }catch(Exception e) when(e is not OutOfMemoryException){/* Window closed while the user was choosing. */}
            candidate?.Dispose();
            return null;
        }
        void ShowControls(){
            begin.IsVisible=refresh.IsVisible=windows.IsVisible=notice.IsVisible=false;
            windows.ItemsSource=null;
            pause.IsVisible=last.IsVisible=true;
            stop.Content="Завершить";
            status.Text="Подключаемся к приложению…";info.Text=application;
            // Keep the pause/stop controls visible without covering the centre of the chosen window.
            owner.WindowState=WindowState.Normal;
            if(owner is LocalWindow){
                owner.MinWidth=440;owner.MinHeight=320;
                owner.Width=510;owner.Height=390;
            }else{owner.Width=440;owner.Height=260;}
            if(owner.Screens.ScreenFromWindow(owner) is {} screen){
                var area=screen.WorkingArea;
                owner.Position=new PixelPoint(area.Right-(int)Math.Ceiling(owner.Width*screen.Scaling)-12,area.Y+12);
            }
            Ui.FitWindow(owner);
        }
        async Task Begin(){
            if(!CanStart()||target==null||loading||preparing||capture!=null)return;
            preparing=true;UpdateActions();
            try{
                var handle=IntPtr.Zero;
                if(RecordingProtocol.Installer(target)){
                    var kind=target;
                    var file=Path.Combine(Root,"packages",id,"installer.exe");
                    if(verifiedInstaller==null){await ChooseInstaller(kind,file);return;}
                    using(var gate=await TakeRecordingLock()){
                        if(gate==null||!CanStart()||Directory.EnumerateFiles(Queue,"*.request.json").Any()||Directory.EnumerateFiles(Queue,"*.claimed.json").Any()||
                           File.Exists(Path.Combine(Root,"migration.json"))){Stop("busy");return;}
                        ClaimStudio(Path.Combine(Queue,"studio.claim"),new StudioClaim(id,kind,verifiedInstaller));
                        claimed=true;
                    }
                    source=Process.Start(new ProcessStartInfo(file){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(file)!})??throw new IOException();
                    application=TitleFor(kind);sha=verifiedInstaller;
                }else if(target=="free"){
                    application=RecordingProtocol.MultiWindow;
                }else{
                    if(windows.SelectedItem is not WindowChoice choice)return;
                    source=CheckSelection(choice,target);
                    if(source==null){
                        windows.SelectedItem=null;
                        info.Text="Окно закрыто или недоступно. Обновите список и выберите окно заново.";
                        return;
                    }
                    handle=choice.Handle;
                    application=choice.Name;
                }
                capture=target=="free"?new WindowCapture("free",null,IntPtr.Zero,null):new WindowCapture(target,source,handle,sha);
                capture.Pause(localPause||remotePause);
                ShowControls();
                _=Task.Run(capture.Listen);
                if(handle!=IntPtr.Zero&&source!=null&&GetWindowThreadProcessId(handle,out var owner)!=0&&owner==source.Id){
                    if(IsIconic(handle))ShowWindowAsync(handle,9); // SW_RESTORE
                    if(!SetForegroundWindow(handle))info.Text="Переключитесь в выбранное окно · "+application;
                }
            }catch(Exception e) when(e is not OutOfMemoryException){Stop(target!=null&&RecordingProtocol.Installer(target)?"package":"unavailable");}
            finally{preparing=false;UpdateActions();}
        }
        async Task<RecordingOrder> Exchange(RecordingFrame frame){
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var ct=timeout.Token;
            await using var ipc=new NamedPipeClientStream(".",LocalTransport.PipeName,PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Impersonation);
            await ipc.ConnectAsync(1800,ct);
            await LocalTransport.Write(ipc,new LocalAgentRequest("","","RECORD","recording",JsonSerializer.Serialize(frame)),ct);
            var reply=await LocalTransport.Read<LocalAgentReply>(ipc,ct);
            var order=reply.Status==200&&reply.Body!=null?JsonSerializer.Deserialize<RecordingOrder>(reply.Body,new JsonSerializerOptions(JsonSerializerDefaults.Web)):null;
            if(order==null||!RecordingProtocol.ValidOrder(order)||order.Id!=id||target!=null&&order.Target!=target)throw new IOException();
            lastContact=Environment.TickCount64;
            return order;
        }
        internal async Task Run(){
            // The IPC exchange can take several seconds. Never keep listening
            // under a different sheet, after a lock or without visible controls.
            var guard=new Avalonia.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(150)};
            guard.Tick+=(_,_)=>{if(!Presented()||!DesktopReady())End();};
            guard.Start();
            var until=Environment.TickCount64+RecordingProtocol.Minutes*60_000;
            try{
                while(true){
                    if(!Presented()||!DesktopReady())Stop("busy");
                    if(Environment.TickCount64>=until)Stop("expired");
                    if(capture?.Problem is {} error)Stop(error);
                    if(capture?.Stalled==true)Stop("unavailable");
                    if(capture?.State=="closed")Stop();
                    var steps=capture?.Snapshot()??[];
                    if(steps.Length>=RecordingProtocol.Limit)Stop();
                    string phase=problem!=null?"failed":stopping?"stopped":capture==null?"waiting":localPause||remotePause?"paused":"recording";
                    var order=await Exchange(new(id,phase,steps,application,sha,problem,localPause?"local-pause":capture?.State));
                    if(RecordingProtocol.Done(phase))break;
                    if(stopping||order.Command=="stop"){Stop();continue;}
                    if(target==null)RequestConsent(order.Target);
                    remotePause=order.Command=="pause";
                    capture?.Pause(remotePause||localPause);
                    var state=capture?.State;
                    var listening=state=="listening"&&!localPause&&!remotePause;
                    status.Text=capture==null?"Запрос на запись":localPause||remotePause?"Запись приостановлена":
                        (listening?"●   Идёт запись":"Ожидание окна")+"   ·   "+steps.Length+" / "+RecordingProtocol.Limit;
                    status.Foreground=Brush.Parse(listening?"#FF889D":"#B3A0FF");
                    if(capture!=null){
                        var current=target=="free"?capture.CurrentApplication??application:application;
                        info.Text=localPause?"Нажмите «Продолжить», чтобы возобновить запись.":remotePause?"Пауза из Studio.":
                            state switch{
                                "listening"=>current+" · Окно подключено",
                                "missed"=>current+" · Не удалось прочитать действие. Проверьте шаги.",
                                _=>target=="free"?"Перейдите в обычное окно программы или на рабочий стол.":"Перейдите в выбранное окно · "+application
                            };
                        last.Text=steps.Length>0?"Последнее действие · "+steps[^1].Name:"Ожидаем первое действие";
                    }
                    await Task.Delay(650);
                }
            }catch(Exception e) when(e is not OutOfMemoryException){Stop("unavailable");}
            finally{
                guard.Stop();capture?.Stop();
                if(claimed&&source!=null&&capture?.State=="closed"&&problem==null){
                    try{
                        if(source.HasExited&&source.ExitCode is 0 or 3010&&InstallerProtocol.Read<StudioClaim>(Path.Combine(Queue,"studio.claim")).Id==id)
                            File.Delete(Path.Combine(Queue,"studio.claim"));
                    }catch(Exception e) when(e is not OutOfMemoryException){/* Leave for explicit review. */}
                }
                source?.Dispose();
                finished=true;
            }
        }
    }
}
