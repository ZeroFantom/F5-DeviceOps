using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using F5.Shared;

namespace F5.AgentInternal.Automation;

internal static partial class Program
{
    private sealed record InstallerWorkerMessage(string Kind, string? Text = null, bool Finished = false);
    private static readonly TimeSpan InstallerBudget = TimeSpan.FromMinutes(36);
    private static readonly TimeSpan InstallerSilence = TimeSpan.FromSeconds(45);
    private static string InterruptCode(Exception e)=>e switch{
        UnauthorizedAccessException=>"worker-denied",
        System.Runtime.InteropServices.COMException or FlaUI.Core.Exceptions.ElementNotAvailableException=>"worker-ui",
        IOException=>"worker-io",
        InvalidOperationException=>"worker-state",
        _=>"worker-error"
    };
    private static string? Interrupted(string? code)=>code switch{
        "worker-denied"=>"Windows отказала исполнителю в доступе",
        "worker-ui"=>"прервалась связь с элементом окна установщика",
        "worker-io"=>"ошибка ввода-вывода в исполнителе",
        "worker-state"=>"изменилось состояние сеанса, процесса или окна",
        "worker-error"=>"внутренняя ошибка исполнителя",
        _=>null
    };
    // Only fixed messages cross the worker boundary. Do not expose UI text or paths.
    private sealed class InstallerWorkerFailure(string reason,bool vendor=false):IOException(
        vendor?reason:"FlaUI · "+reason+". Установка могла продолжиться. Проверьте окно и версию на ПК перед повтором.");

    static bool RunNvidiaApp(Func<bool> run){
        try{return run();}
        catch(IOException){throw new NvidiaAppWorker.Review(NvidiaAppWorker.IoCode);}
    }

    /// <summary>Запускает один изолированный исполнитель для уже захваченного задания.</summary>
    /// <remarks>Не повторяет установку. При отказе внешний claim сохраняется; дерево установщика не завершается.</remarks>
    private static bool IsolatedInstall(string id, Action<string> progress, Action<string>? nativeResult,Action<string>? nvidiaResult=null) =>
        RunInstallerChild(id, progress, nativeResult==null ? InstallerBudget : TimeSpan.FromMinutes(6),
            TimeSpan.FromSeconds(80), nativeResult==null ? InstallerSilence : TimeSpan.FromSeconds(85),nativeResult,nvidiaResult).GetAwaiter().GetResult();

    private static async Task<bool> RunInstallerChild(string id, Action<string> progress, TimeSpan budget,
        TimeSpan startup, TimeSpan silence, Action<string>? nativeResult=null,Action<string>? nvidiaResult=null)
    {
        if (!Guid.TryParseExact(id, "N", out _) && id is not ("test-hang" or "test-result" or "test-fail" or "test-unsupported" or "test-stop" or "test-nv-io" or "test-ui-interrupted"))
            throw new InvalidDataException("Invalid worker job");
        var channel = "F5.Install." + Guid.NewGuid().ToString("N");
        await using var pipe = new NamedPipeServerStream(channel, PipeDirection.In, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var owner = Process.GetCurrentProcess();
        var info = new ProcessStartInfo(Environment.ProcessPath ?? throw new IOException("Agent executable unavailable"))
        { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "--installer-uia-worker", owner.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            owner.StartTime.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture), id, channel })
            info.ArgumentList.Add(arg);
        using var overall = new CancellationTokenSource(budget);
        using var child = Process.Start(info) ?? throw new IOException("Installer worker did not start");
        void Kill(){try{if(!child.HasExited)child.Kill();}catch{}}
        using var kill = overall.Token.Register(Kill);
        try
        {
            using var connect = CancellationTokenSource.CreateLinkedTokenSource(overall.Token);
            connect.CancelAfter(TimeSpan.FromSeconds(10));
            await pipe.WaitForConnectionAsync(connect.Token).ConfigureAwait(false);
            bool initial = true;
            while (true)
            {
                using var read = CancellationTokenSource.CreateLinkedTokenSource(overall.Token);
                read.CancelAfter(initial ? startup : silence);
                var message = await LocalTransport.Read<InstallerWorkerMessage>(pipe, read.Token).ConfigureAwait(false);
                initial = false;
                if (message.Kind == "pulse") continue;
                if (message.Kind == "progress" && message.Text is { Length: >0 and <=450 })
                {
                    progress(message.Text);
                    continue;
                }
                if (message.Kind != "result") throw new InvalidDataException("Invalid installer worker reply");
                await child.WaitForExitAsync(read.Token).ConfigureAwait(false);
                if(child.ExitCode==0&&!message.Finished&&Interrupted(message.Text) is {} reason)
                    throw new InstallerWorkerFailure(reason);
                if(child.ExitCode==0&&!message.Finished&&message.Text==InstallerCancellation.Stopped)
                    throw new InstallerCancellation.ReviewRequired();
                if (child.ExitCode == 0 && !message.Finished && message.Text == UiaSupport.Code)
                    throw new UiaSupport.UnsupportedOperation();
                if(child.ExitCode==0&&!message.Finished&&message.Text is NvidiaAppWorker.ErrorCode or NvidiaAppWorker.CppCode or NvidiaAppWorker.DecisionCode
                    or NvidiaAppWorker.FailedCode or NvidiaAppWorker.RebootCode or NvidiaAppWorker.IoCode or NvidiaAppWorker.MissingCode
                    or NvidiaAppWorker.IntegrityCode)
                    throw new InstallerWorkerFailure(NvidiaAppWorker.Detail(message.Text),vendor:true);
                if(child.ExitCode==0&&!message.Finished&&message.Text is GameReadyWizard.Failed or GameReadyWizard.Package or GameReadyWizard.Cpp or GameReadyWizard.Reboot)
                    throw new InstallerWorkerFailure(GameReadyWizard.Detail(message.Text),vendor:true);
                if(child.ExitCode==0&&nvidiaResult!=null&&message.Text is GameReadyClient.Verified or GameReadyClient.NoChange or GameReadyClient.Unverified){
                    if(message.Finished&&message.Text==GameReadyClient.NoChange||!message.Finished&&message.Text==GameReadyClient.Verified)
                        throw new InvalidDataException("Invalid NVIDIA App result");
                    nvidiaResult(message.Text);
                }
                if(nativeResult!=null){
                    if(child.ExitCode!=0||!message.Finished||!InstallerProtocol.GHubResult(message.Text))return false;
                    nativeResult(message.Text!);
                }
                return child.ExitCode == 0 && message.Finished;
            }
        }
        catch(InstallerWorkerFailure){throw;}
        catch (Exception e) when (e is IOException or InvalidDataException or OperationCanceledException or InvalidOperationException)
        {
            throw new InstallerWorkerFailure(e switch{
                OperationCanceledException=>"превышено время ожидания ответа исполнителя",
                EndOfStreamException=>"исполнитель закрыл канал без результата",
                InvalidDataException=>"некорректный ответ исполнителя",
                _=>"нет подтверждения завершения исполнителя"
            });
        }
        finally
        {
            Kill();
            if (!child.WaitForExit(2000)) throw new IOException("FlaUI: завершение исполнителя не подтверждено.");
        }
    }

    /// <summary>Вход установочного процесса. Использует только защищённый claim, точный пакет и прежние правила подписи.</summary>
    internal static int InstallerWorker(string parentId, string parentStarted, string id, string channel)
    {
        if (!int.TryParse(parentId,out var pid) || !long.TryParse(parentStarted,out var ticks) ||
            !channel.StartsWith("F5.Install.",StringComparison.Ordinal) || !Guid.TryParseExact(channel[11..],"N",out _)) return 2;
        try
        {
            using var parent = Process.GetProcessById(pid);
            using var self = Process.GetCurrentProcess();
            if (parent.StartTime.ToUniversalTime().Ticks != ticks || parent.SessionId != self.SessionId ||
                !string.Equals(parent.MainModule?.FileName,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase)) return 3;
            using var pipe = new NamedPipeClientStream(".",channel,PipeDirection.Out,PipeOptions.Asynchronous);
            pipe.Connect(5000);
            using var watchdog = new Timer(_=>Environment.Exit(124),null,TimeSpan.FromSeconds(80),Timeout.InfiniteTimeSpan);
            using var overall = new Timer(_=>Environment.Exit(124),null,InstallerBudget,Timeout.InfiniteTimeSpan);
            _=Task.Run(()=>{try{parent.WaitForExit();}catch{} Environment.Exit(125);});
            void Send(InstallerWorkerMessage message) =>
                LocalTransport.Write(pipe,message,CancellationToken.None).GetAwaiter().GetResult();
            void Pulse(){watchdog.Change(InstallerSilence,Timeout.InfiniteTimeSpan);Send(new("pulse"));}
            void Progress(string text){Pulse();Send(new("progress",text.Length>450?text[..450]:text));}
            if(id=="test-hang"){Pulse();Thread.Sleep(Timeout.Infinite);return 9;}
            if(id=="test-result"){Send(new("result",Finished:true));return 0;}
            if(id=="test-fail"){Send(new("result",Finished:false));return 0;}
            try
            {
                if(id=="test-stop")throw new InstallerCancellation.ReviewRequired();
                if(id=="test-ui-interrupted")throw new System.Runtime.InteropServices.COMException("sensitive diagnostic");
                if(id=="test-nv-io")RunNvidiaApp(()=>throw new IOException("test only"));
                if(id=="test-unsupported")throw new InvalidOperationException("wrapper",new NotImplementedException());
                using var identity=WindowsIdentity.GetCurrent();
                if(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)||!DesktopReady()||
                    !Path.GetFullPath(AppContext.BaseDirectory).StartsWith(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Agent")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||
                    !Guid.TryParseExact(id,"N",out _))return 4;
                var claim=Path.Combine(Queue,id+".claimed.json");
                var r=InstallerProtocol.Read<InstallerRequest>(claim);
                if(!InstallerProtocol.Valid(r)||r.Id!=id||r.Expires<DateTimeOffset.UtcNow||r.Expires>DateTimeOffset.UtcNow.AddMinutes(3))return 4;
                void BeforeStep()=>InstallerCancellation.BeforeStep(Queue,r);
                BeforeStep();
                // Do not allow a second child for the same claimed ID, even after the first child exits.
                using(var mark=new FileStream(Path.Combine(Queue,id+".execution.json"),FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {JsonSerializer.Serialize(mark,new{Id=id,Started=DateTimeOffset.UtcNow});mark.Flush(true);}
                void ClientCheck(){Pulse();BeforeStep();CheckLauncherDesktop();}
                if(InstallerProtocol.NvidiaClient(r)){
                    var exe=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                        "NVIDIA Corporation","NVIDIA App","CEF","NVIDIA App.exe");
                    LauncherWorkflow.RequireOrdinaryFile(exe);
                    using var pin=File.OpenRead(exe);
                    VerifyLauncherFile(exe,["NVIDIA Corporation"],r.Sha256,ClientCheck);
                    ClientCheck();
                    Progress("NVIDIA App · открываем клиент для проверки Game Ready");
                    var code=GameReadyClient.Verify(r.NvidiaTarget!,ClientCheck,Progress,allowUpdate:true);
                    Send(new("result",code,code==GameReadyClient.Verified));
                    return 0;
                }
                if(InstallerProtocol.GHubClient(r)){
                    Progress("G HUB · проверка подписи приложения и поиск обновления в окне G HUB");
                    watchdog.Change(TimeSpan.FromSeconds(85),Timeout.InfiniteTimeSpan);
                    void Check(){BeforeStep();Pulse();}
                    var code=GHubSettings.StartUpdateAsync(r.Sha256,CancellationToken.None,Check,Progress).GetAwaiter().GetResult();
                    Send(new("result",code,InstallerProtocol.GHubResult(code)));
                    return 0;
                }
                if(LauncherWorkflow.FromKind(r.Kind)!=null){
                    Pulse();var done=RunLauncherClient(r,Progress,Pulse,BeforeStep);
                    Send(new("result",Finished:done));return 0;
                }
                var file=Path.Combine(Root,"packages",id,"installer.exe");
                Verify(file,r);
                if(r.Expires<DateTimeOffset.UtcNow||!DesktopReady())return 4;
                Pulse();
                ComponentEventSpool.Add(Root,"worker","worker-verified",id);
                bool fromCentral=false;
                // The operator approved this exact built-in screen, never an arbitrary recording.
                var scenario=r.ConfirmNvidiaAppTerms&&NvidiaAppPayload.Known(r.Kind,r.Sha256)
                    ?null:LoadScenario(r.Kind,r.Sha256,id,out fromCentral);
                if(r.Kind==CommandId.UpdateSteam&&scenario==null)return 4;
                Progress(scenario==null?"FlaUI: встроенный сценарий":fromCentral?"FlaUI: центральный сценарий SHA-256":"FlaUI: локально утверждённый сценарий SHA-256");
                // Pulse is issued from the actual executor loop, not an independent heartbeat thread.
                bool BuiltIn(){
                    var launcher=NvidiaAppPayload.Known(r.Kind,r.Sha256)?
                        NvidiaAppPayload.Prepare(file,r.Sha256,Progress,Pulse,BeforeStep):file;
                    return RunInstaller(launcher,r.Kind,Progress,Pulse,BeforeStep,r.Sha256,r.ConfirmNvidiaBundle,r.ConfirmNvidiaAppTerms);
                }
                var outcome=scenario!=null?Replay(file,scenario,Progress,Pulse,BeforeStep):
                    r.Kind==CommandId.UpdateNvidiaApp?RunNvidiaApp(BuiltIn):BuiltIn();
                string? client=null;
                if(outcome&&r.ConfirmNvidiaBundle&&r.Kind==CommandId.UpdateNvidiaDriver&&
                   InstallerProtocol.GameReady62147.Equals(r.Sha256,StringComparison.OrdinalIgnoreCase)){
                    Progress("NVIDIA App · сверяем Game Ready в разделе «Драйверы»");
                    client=GameReadyClient.Verify("621.47",ClientCheck,Progress)==GameReadyClient.Verified?
                        GameReadyClient.Verified:GameReadyClient.Unverified;
                }
                Send(new("result",client,outcome));
                return 0;
            }
            catch(NvidiaAppWorker.Review failure){
                Send(new("result",failure.Reason));return 0;
            }
            catch(GameReadyWizard.Review failure){
                Send(new("result",failure.Code));return 0;
            }
            catch(InstallerCancellation.ReviewRequired)
            {
                Send(new("result",InstallerCancellation.Stopped));
                return 0;
            }
            catch(Exception e) when(UiaSupport.Unsupported(e))
            {
                Send(new("result",UiaSupport.Code));
                return 0;
            }
            catch(Exception e) when(e is not OutOfMemoryException)
            {
                // Do not expose installer text, paths or raw exception messages to the panel.
                Send(new("result",InterruptCode(e)));
                return 0;
            }
        }
        catch{return 5;}
    }

    /// <summary>Проверяет изолированный процесс и отсутствие ложного успеха без запуска установщика.</summary>
    internal static async Task InstallerWatchdogSelfTest()
    {
        NvidiaAppWorker.SelfTest();
        NvidiaAppPayload.SelfTest();
        GameReadyWizard.SelfTest();
        GameReadyClient.SelfTest();
        NvidiaClientLaunch.SelfTest();
        GHubInstaller.SelfTest();
        if(IsActionProgress(InstallerProgress(1,1,[]))||IsActionProgress(ConsentMessage)||
           !IsActionProgress("MSAA: Установка")||!IsActionProgress("FlaUI: шаг 2/3"))
            throw new InvalidOperationException("Worker step attribution");
        var steps=Steps(CommandId.UpdateNvidiaApp);
        if(!NativeAppTitle(CommandId.UpdateNvidiaApp,"NVIDIA")||NativeAppTitle(CommandId.UpdateNvidiaDriver,"NVIDIA")||
           NativeAppTitle(CommandId.UpdateNvidiaApp,"NVIDIA Other")||AllowedTitle(CommandId.UpdateNvidiaApp,"NVIDIA")||
           !NativeAppPath(@"C:\NVIDIA\NVAPP2\setup.exe",@"C:\")||NativeAppPath(@"C:\temp\setup.exe",@"C:\")||
           !steps.Any(s=>s.Names.Contains("ОБНОВИТЬ ВЕРСИЮ")&&s.Names.Contains("UPGRADE"))||
           steps.SelectMany(s=>s.Names).Any(s=>InstallerConsent.Required(s,null)||s.Contains("RESTART")||s.Contains("ПЕРЕЗАГРУЗ"))||
           !InstallerProgress(1,0,[]).Contains("ожидаем")||!InstallerProgress(0,0,[]).Contains("завершения"))
            throw new InvalidOperationException("NVIDIA App installer boundaries");
        var budget=TimeSpan.FromSeconds(12);var initial=TimeSpan.FromSeconds(8);
        var silence=TimeSpan.FromSeconds(2);
        if(!await RunInstallerChild("test-result",_=>{},budget,initial,silence)||
            await RunInstallerChild("test-fail",_=>{},budget,initial,silence))
            throw new InvalidOperationException("Installer child result contract failed");
        try{await RunInstallerChild("test-unsupported",_=>{},budget,initial,silence);throw new InvalidOperationException("Unsupported installer accepted");}
        catch(UiaSupport.UnsupportedOperation){}
        try{await RunInstallerChild("test-stop",_=>{},budget,initial,silence);throw new InvalidOperationException("Stopped installer accepted");}
        catch(InstallerCancellation.ReviewRequired){}
        try{await RunInstallerChild("test-nv-io",_=>{},budget,initial,silence);throw new InvalidOperationException("NVIDIA I/O error accepted");}
        catch(InstallerWorkerFailure e) when(e.Message==NvidiaAppWorker.Detail(NvidiaAppWorker.IoCode)){}
        try{await RunInstallerChild("test-ui-interrupted",_=>{},budget,initial,silence);throw new InvalidOperationException("UI loss accepted");}
        catch(InstallerWorkerFailure e) when(e.Message.Contains("связь с элементом")&&!e.Message.Contains("sensitive diagnostic")){}
        var watch=Stopwatch.StartNew();
        try{await RunInstallerChild("test-hang",_=>{},budget,initial,silence);throw new InvalidOperationException("Hanging installer worker accepted");}
        catch(IOException){}
        if(watch.Elapsed>budget+TimeSpan.FromSeconds(3))throw new InvalidOperationException("Installer watchdog deadline failed");
        if(!await RunInstallerChild("test-result",_=>{},budget,initial,silence))
            throw new InvalidOperationException("Installer child recovery failed");
    }
}
