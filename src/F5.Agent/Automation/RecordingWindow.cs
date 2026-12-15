using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using F5.Shared;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;

namespace F5.AgentInternal.Automation;

internal static partial class Program {
    // Recording is initiated from Studio but the operator selects the source on the station.
    // The local service owns authentication; neither an admin secret nor a service key is sent to this process.
    sealed class RecordingWindow : F5Dialog {
        readonly string id;
        string? target,application,sha,problem;
        readonly TextBlock status=Ui.Text("Подключаемся к Studio…",17),info=Ui.Text(""),last=Ui.Text("");
        readonly Button begin=Ui.ActionButton("Выбрать окно",true),pause=Ui.Button("Пауза"),stop=Ui.Button("Завершить");
        WindowCapture? capture;
        Process? source;
        bool stopping,finished,localPause,remotePause,preparing,claimed;
        long lastContact;
        public RecordingWindow(string session):base("Запись действий",510,330){
            id=session;Topmost=true;
            begin.IsEnabled=pause.IsEnabled=false;
            var actions=new WrapPanel{Orientation=Orientation.Horizontal,Children={begin,pause,stop}};
            Body=new ScrollViewer{Content=new StackPanel{Margin=new Thickness(18),Spacing=12,Children={
                status,info,Ui.Text("В Studio передаются названия кнопок, вкладок и выбранных ярлыков. Ввод с клавиатуры не записывается.",13),last,actions}}};
            begin.Click+=async(_,_)=>await Begin();
            pause.Click+=(_,_)=>{localPause=!localPause;capture?.Pause(localPause||remotePause);pause.Content=localPause?"Продолжить":"Пауза";};
            stop.Click+=(_,_)=>Stop();
            Closing+=(_,e)=>{if(!finished){e.Cancel=true;Stop();}};
            PropertyChanged+=(_,e)=>{if(e.Property==WindowStateProperty&&WindowState==WindowState.Minimized)Stop();};
            Opened+=async(_,_)=>await Run();
        }
        void Stop(string? error=null){
            if(stopping)return;
            stopping=true;problem=error;capture?.Stop();begin.IsEnabled=pause.IsEnabled=false;
        }
        bool CanStart()=>!stopping&&!finished&&Environment.TickCount64-lastContact<5_000&&DesktopReady()&&!GuestResources.GameRunning();
        static string TitleFor(string kind)=>kind switch{
            "update-ghub"=>"Logitech G HUB","update-nvidia-app"=>"NVIDIA App","update-nvidia-driver"=>"Драйвер NVIDIA",
            _=>LauncherWorkflow.FromKind(kind)?.Name??GuestScenarioCatalog.Find(kind)?.Name??"Выбранное приложение"
        };
        async Task<FileStream?> TakeRecordingLock(){
            // The service briefly owns this file during each heartbeat. Never wait
            // indefinitely or claim an installer after the operator stops the session.
            for(int i=0;i<24&&CanStart();i++){
                try{return new FileStream(Path.Combine(Root,"operation.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
                catch(IOException){await Task.Delay(150);}
            }
            return null;
        }
        async Task Begin(){
            if(!CanStart()||target==null||preparing||capture!=null)return;
            preparing=true;begin.IsEnabled=false;
            try{
                IntPtr handle=IntPtr.Zero;
                if(RecordingProtocol.Installer(target)){
                    var path=await Ui.Pick(this,"Официальный установщик (*.exe)|*.exe");
                    if(path==null||!CanStart())return;
                    info.Text="Проверяем подпись, издателя и SHA-256…";
                    var kind=target;
                    var file=Path.Combine(Root,"packages",id,"installer.exe");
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
                    if(!CanStart()||!await Ui.Confirm(this,"Запустить проверенный установщик «"+TitleFor(kind)+"» и записать нажатия? Установка реальная. Остановка записи не закрывает установщик.")){
                        Stop("cancelled");return;
                    }
                    if(!CanStart()){Stop("expired");return;}
                    using(var gate=await TakeRecordingLock()){
                        if(gate==null||!CanStart()||Directory.EnumerateFiles(Queue,"*.request.json").Any()||Directory.EnumerateFiles(Queue,"*.claimed.json").Any()||
                           File.Exists(Path.Combine(Root,"migration.json"))){Stop("busy");return;}
                        ClaimStudio(Path.Combine(Queue,"studio.claim"),new StudioClaim(id,kind,digest));
                        claimed=true;
                    }
                    source=Process.Start(new ProcessStartInfo(file){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(file)!})??throw new IOException();
                    application=TitleFor(kind);sha=digest;
                }else {
                    for(int i=4;i>0;i--){
                        if(!CanStart())return;
                        info.Text="Переключитесь на нужное окно. Выбор через "+i+" с.";
                        await Task.Delay(1000);
                    }
                    if(!CanStart())return;
                    handle=GetForegroundWindow();GetWindowThreadProcessId(handle,out var pid);
                    if(pid==0||pid==Environment.ProcessId){info.Text="Окно не выбрано. Повторите выбор.";return;}
                    using var self=Process.GetCurrentProcess();
                    var candidate=Process.GetProcessById((int)pid);
                    var name=candidate.ProcessName;
                    if(candidate.SessionId!=self.SessionId||name.StartsWith("F5.",StringComparison.OrdinalIgnoreCase)||
                       name is "LogonUI" or "CredentialUIBroker" or "consent" or "winlogon"||
                       target!="application"&&!string.Equals(candidate.MainModule?.FileName,Path.Combine(Environment.SystemDirectory,"rundll32.exe"),StringComparison.OrdinalIgnoreCase)){
                        candidate.Dispose();info.Text="Выберите окно указанного приложения.";return;
                    }
                    if(!await Ui.Confirm(this,"Записать нажатия в выбранном окне "+name+"? Во время записи держите это окно на переднем плане.")||!CanStart()){
                        candidate.Dispose();return;
                    }
                    source=candidate;application=name;
                }
                capture=new WindowCapture(target,source,handle,sha);
                begin.IsVisible=false;pause.IsEnabled=true;
                _=Task.Run(capture.Listen);
            }catch(Exception e) when(e is not OutOfMemoryException){Stop(target!=null&&RecordingProtocol.Installer(target)?"package":"unavailable");}
            finally{preparing=false;begin.IsEnabled=!stopping&&capture==null;}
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
        async Task Run(){
            var until=Environment.TickCount64+RecordingProtocol.Minutes*60_000;
            try{
                while(true){
                    if(!DesktopReady()||GuestResources.GameRunning())Stop("busy");
                    if(Environment.TickCount64>=until)Stop("expired");
                    if(capture?.Problem is {} error)Stop(error);
                    if(capture?.Stalled==true)Stop("unavailable");
                    if(capture?.State=="closed")Stop();
                    var steps=capture?.Snapshot()??[];
                    if(steps.Length>=RecordingProtocol.Limit)Stop();
                    string phase=problem!=null?"failed":stopping?"stopped":capture==null?"waiting":localPause||remotePause?"paused":"recording";
                    var order=await Exchange(new(id,phase,steps,application,sha,problem,localPause?"local-pause":capture?.State));
                    if(RecordingProtocol.Done(phase))break;
                    if(order.Command=="stop"){Stop();continue;}
                    if(target==null){
                        target=order.Target;
                        info.Text=TitleFor(target)+" · Запрос администратора из Studio.";
                        begin.Content=RecordingProtocol.Installer(target)?"Выбрать установщик":"Выбрать окно";
                        begin.IsEnabled=!stopping;
                    }
                    remotePause=order.Command=="pause";
                    capture?.Pause(remotePause||localPause);
                    status.Text=capture==null?"Запрос на запись":localPause||remotePause?"II   Запись приостановлена":"●   Идёт запись   ·   "+steps.Length+" / 40";
                    status.Foreground=Brush.Parse(capture!=null&&!localPause&&!remotePause?"#FF889D":"#B3A0FF");
                    if(capture!=null){
                        info.Text=application+" · "+(capture.State switch{
                            "listening"=>"Окно подключено","missed"=>"Не удалось прочитать действие. Проверьте шаги.",
                            _=>"Вернитесь в выбранное окно и дождитесь подключения."});
                        last.Text=steps.Length>0?"Последнее действие · "+steps[^1].Name:"Ожидаем первое действие";
                    }
                    await Task.Delay(650);
                }
            }catch(Exception e) when(e is not OutOfMemoryException){Stop("unavailable");}
            finally{
                capture?.Stop();
                if(claimed&&source!=null&&capture?.State=="closed"&&problem==null){
                    try{
                        if(source.HasExited&&source.ExitCode is 0 or 3010&&InstallerProtocol.Read<StudioClaim>(Path.Combine(Queue,"studio.claim")).Id==id)
                            File.Delete(Path.Combine(Queue,"studio.claim"));
                    }catch(Exception e) when(e is not OutOfMemoryException){/* Leave for explicit review. */}
                }
                source?.Dispose();
                finished=true;Close();
            }
        }
    }
}
