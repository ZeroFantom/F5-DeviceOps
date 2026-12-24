using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Diagnostics;
using F5.Shared;

namespace F5.AgentInternal;

/// <summary>Одноразовый исполнитель UIA с внешним дедлайном и раздельными режимами гостя и административного Recorder.</summary>
/// <remarks>Не принимает команды, пути к программам или произвольные селекторы. Родитель проверяет
/// действующее согласие и политику при каждом запросе guard. Не повторяет вызов после отказа.</remarks>
internal static class GuestUiaIsolation
{
    private sealed record SnapshotWire(long Handle, int Pid, string Kind,
        GuestWindowExplorer.Candidate[] Items, int Visited, bool Complete)
    {
        internal static SnapshotWire From(GuestWindowExplorer.Snapshot s) =>
            new(s.Handle.ToInt64(), s.Pid, s.Kind, s.Items, s.Visited, s.Complete);
        internal GuestWindowExplorer.Snapshot ToSnapshot() => new(new IntPtr(Handle), Pid, Kind, Items, Visited, Complete);
    }
    private sealed record Request(string Operation, int Pid, long Started, string Kind,
        SnapshotWire? Snapshot = null, GuestWindowExplorer.Candidate? Candidate = null,string? Color=null,string? MsiTarget=null);
    private sealed record Message(string Kind, SnapshotWire? Snapshot = null, GuestActionResult? Result = null);
    private sealed record Permit(bool Allowed);
    internal enum Mode { Guest, Recorder, Recovery }

    // Separate launch modes; Recorder never accepts the guest Select operation.
    private static bool ModeAllowed(Mode mode, bool guestDesktop, bool recorderDesktop) =>
        mode == Mode.Recorder ? recorderDesktop : guestDesktop;
    private static bool LightingOperation(Mode mode,string operation)=>
        mode==Mode.Recovery&&operation is "msi-color" or "msi-settings" or "ghub-settings";
    private static bool OperationAllowed(Mode mode, string operation) =>
        mode == Mode.Recovery ? operation is "verify-game" or "update-pilot" or "vodka-setup" or "ghub-settings" or "msi-settings" or "msi-color" : operation is "inspect" or "invoke" || mode == Mode.Guest && operation == "select";
    internal sealed class UncertainException(string message,bool unsupported=false) : IOException(message){
        internal bool Unsupported {get;}=unsupported;
    }

    /// <summary>Сканирует окно в отдельном процессе. При неопределённом результате прерывает весь сценарий.</summary>
    internal static async Task<GuestWindowExplorer.Snapshot?> Inspect(Process target, string kind,
        Func<bool> allowed, CancellationToken ct, TimeSpan? budget = null)
    {
        var result = await Exchange(new("inspect", target.Id, target.StartTime.ToUniversalTime().Ticks, kind),
            allowed, ct, budget ?? TimeSpan.FromSeconds(12));
        return result.Snapshot?.ToSnapshot();
    }

    /// <summary>Выполняет только ранее подтверждённый элемент; неизвестный результат не повторяется.</summary>
    internal static async Task<GuestActionResult> Invoke(Process target, GuestWindowExplorer.Snapshot snapshot,
        GuestWindowExplorer.Candidate candidate, Func<bool> allowed, CancellationToken ct, TimeSpan? budget = null)
    {
        try
        {
            var result = await Exchange(new("invoke", target.Id, target.StartTime.ToUniversalTime().Ticks,
                snapshot.Kind, SnapshotWire.From(snapshot), candidate), allowed, ct, budget ?? TimeSpan.FromSeconds(12));
            return result.Result ?? new(false, "UIA: результат действия неизвестен. Повторного нажатия не было.");
        }
        catch (UncertainException e) { return new(false, e.Message); }
    }

    /// <summary>Изолирует выбор одной разрешённой вкладки звука.</summary>
    internal static async Task<GuestActionResult> Select(Process target, string action, Func<bool> allowed, CancellationToken ct)
    {
        try
        {
            var result = await Exchange(new("select", target.Id, target.StartTime.ToUniversalTime().Ticks, action),
                allowed, ct, TimeSpan.FromSeconds(12));
            return result.Result ?? new(false, "UIA: выбор вкладки не подтверждён.");
        }
        catch (UncertainException e) { return new(false, e.Message); }
    }

    /// <summary>Исследование окна в отдельном административном процессе с уже имеющимися правами.</summary>
    internal static async Task<GuestWindowExplorer.Snapshot?> InspectRecorder(Process target, string kind,
        Func<bool> allowed, CancellationToken ct)
    {
        if (!GuestWindowExplorer.RecorderDesktop()) throw new UncertainException("UIA: требуется активный сеанс администратора.");
        var result = await Exchange(new("inspect", target.Id, target.StartTime.ToUniversalTime().Ticks, kind),
            allowed, ct, TimeSpan.FromSeconds(12), Mode.Recorder);
        return result.Snapshot?.ToSnapshot();
    }

    /// <summary>Выполняет один выбранный администратором шаг; при неопределённости запись не продолжается.</summary>
    internal static async Task<GuestActionResult> InvokeRecorder(Process target, GuestWindowExplorer.Snapshot snapshot,
        GuestWindowExplorer.Candidate candidate, Func<bool> allowed, CancellationToken ct)
    {
        if (!GuestWindowExplorer.RecorderDesktop()) return new(false, "UIA: требуется активный сеанс администратора.");
        try
        {
            var result = await Exchange(new("invoke", target.Id, target.StartTime.ToUniversalTime().Ticks,
                snapshot.Kind, SnapshotWire.From(snapshot), candidate), allowed, ct, TimeSpan.FromSeconds(12), Mode.Recorder);
            return result.Result ?? new(false, "UIA: результат шага неизвестен. Повторного нажатия не было.");
        }
        catch (UncertainException e) { return new(false, e.Message); }
    }

    /// <summary>Один подтверждённый вызов проверки файлов игры в стандартном сеансе Windows.</summary>
    /// <param name="kind">Разрешённый фиксированный идентификатор игры.</param>
    /// <param name="allowed">Ограниченная по времени проверка PIN и согласия родителем.</param>
    /// <param name="ct">Отмена при отзыве согласия, закрытии окна или остановке Agent.</param>
    /// <returns>Подтверждение вызова кнопки либо безопасный отказ; не результат проверки файлов.</returns>
    /// <remarks>Таймаут не отменяет уже переданное действие; повтор автоматически не выполняется.</remarks>
    internal static async Task<GuestActionResult> VerifyGame(string kind,Func<bool> allowed,CancellationToken ct)
    {
        if(!SteamGameVerification.Supports(kind)&&!LauncherGameVerification.Supports(kind))
            return new(false,"Игра не поддерживается.");
        try
        {
            var result=await Exchange(new("verify-game",0,0,kind),allowed,ct,TimeSpan.FromSeconds(12),Mode.Recovery);
            return result.Result??new(false,"FlaUI: результат неизвестен; проверьте лаунчер вручную.");
        }
        catch(UncertainException e){return new(false,e.Message);}
    }

    internal static async Task<GuestActionResult> UpdatePilot(Func<bool> allowed,CancellationToken ct,string kind=SteamUpdatePilot.Kind){
        try{
            var result=await Exchange(new("update-pilot",0,0,kind),allowed,ct,TimeSpan.FromSeconds(12),Mode.Recovery);
            return result.Result??new(false,"Результат вызова неизвестен. Проверьте Steam вручную.");
        }catch(UncertainException e){return new(false,e.Message);}
    }
    private static void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(); } catch { }
    }

    internal static async Task<string> ConfigureLighting(Process target,IntPtr window,Func<bool> allowed,CancellationToken ct,bool msi=false,string? color=null,string? targetKind=null)
    {
        try{
            var response=await Exchange(new(color!=null?"msi-color":msi?"msi-settings":"ghub-settings",target.Id,target.StartTime.ToUniversalTime().Ticks,
                window.ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture),Color:color,MsiTarget:targetKind),allowed,ct,TimeSpan.FromSeconds(60),Mode.Recovery);
            return response.Result?.Message??"uncertain";
        }catch(UncertainException e){return e.Unsupported?"unsupported":"uncertain";}
    }

    internal static async Task<bool> ConfigureVodka(Process child,string plan,Func<bool> allowed,CancellationToken ct){
        if(!VodkaSetup.ValidPlan(plan))return false;
        var response=await Exchange(new("vodka-setup",child.Id,child.StartTime.ToUniversalTime().Ticks,plan),
            allowed,ct,TimeSpan.FromSeconds(35),Mode.Recovery);
        return response.Result?.Ok==true;
    }

    private static async Task<Message> Exchange(Request request, Func<bool> allowed, CancellationToken ct, TimeSpan budget, Mode mode = Mode.Guest)
    {
        ct.ThrowIfCancellationRequested();
        if (budget <= TimeSpan.Zero) throw new UncertainException("UIA: бюджет времени исчерпан; сценарий остановлен.");
        var exe = Environment.ProcessPath ?? throw new IOException("Agent executable unavailable");
        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true
        };
        info.ArgumentList.Add(mode switch {Mode.Recorder=>"--recorder-uia-worker",Mode.Recovery=>"--recovery-uia-worker",_=>"--guest-uia-worker"});
        using var owner = Process.GetCurrentProcess();
        info.ArgumentList.Add(owner.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        info.ArgumentList.Add(owner.StartTime.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
        // Independent child deadline also protects against a parent that freezes or dies.
        var milliseconds = (int)Math.Clamp(budget.TotalMilliseconds, 1, request.Operation is "ghub-settings" or "msi-color" or "msi-settings" ? 60000 : request.Operation=="vodka-setup"?35000:12000);
        info.ArgumentList.Add(milliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(milliseconds);
        using var process = Process.Start(info) ?? throw new IOException("UIA worker unavailable");
        using var kill = deadline.Token.Register(() => Kill(process));
        try
        {
            var input = process.StandardInput.BaseStream;
            var output = process.StandardOutput.BaseStream;
            await LocalTransport.Write(input, request, deadline.Token).ConfigureAwait(false);
            bool permissionGranted = false;
            while (true)
            {
                var message = await LocalTransport.Read<Message>(output, deadline.Token).ConfigureAwait(false);
                if (message.Kind == "guard")
                {
                    if (message.Snapshot != null || message.Result != null)
                        throw new InvalidDataException("Unexpected UIA guard payload");
                    deadline.Token.ThrowIfCancellationRequested();
                    bool permit;
                    try { permit = await Task.Run(allowed, deadline.Token).WaitAsync(deadline.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (deadline.IsCancellationRequested) { throw; }
                    catch (Exception) { throw new UncertainException("UIA: проверка разрешения не завершилась; исполнитель остановлен. Повтора не было."); }
                    deadline.Token.ThrowIfCancellationRequested();
                    await LocalTransport.Write(input, new Permit(permit), deadline.Token).ConfigureAwait(false);
                    if (!permit) throw new UncertainException("UIA: разрешение отозвано; результат действия может быть неизвестен. Повтора не было.");
                    permissionGranted = true;
                    continue;
                }
                if (message.Kind == Automation.UiaSupport.Code) throw new UncertainException(Automation.UiaSupport.Detail,unsupported:true);
                if (message.Kind != "result" || !permissionGranted)
                    throw new InvalidDataException("Unexpected or unauthorized UIA worker reply");
                // An inspection may return an empty snapshot; a mutating operation must
                // return an action result, never a snapshot or an ambiguous payload.
                if (request.Operation == "inspect")
                {
                    if (message.Result != null || message.Snapshot is {} wire &&
                        (wire.Pid != request.Pid || wire.Kind != request.Kind || wire.Items is not {Length: <= GuestScenarioCatalog.MaxCandidates}))
                        throw new InvalidDataException("Unexpected UIA inspection payload");
                }
                else if (message.Result == null || message.Snapshot != null)
                    throw new InvalidDataException("Unexpected UIA action payload");
                await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
                deadline.Token.ThrowIfCancellationRequested();
                if (process.ExitCode != 0) throw new IOException("UIA worker failed");
                return message;
            }
        }
        catch (UncertainException) { throw; }
        catch (Exception e) when (e is IOException or InvalidDataException or OperationCanceledException or InvalidOperationException)
        {
            if (ct.IsCancellationRequested)
                throw new UncertainException("UIA: отменено; результат начатого действия может быть неизвестен. Повтора не было.");
            throw new UncertainException("UIA: исполнитель завершён или не ответил в пределах таймаута. Результат действия неизвестен; проверьте окно вручную. Повтора не было.");
        }
        finally
        {
            Kill(process);
            // Do not continue another action unless termination is confirmed. Never kill the target process.
            if (!process.WaitForExit(2000))
                throw new UncertainException("UIA: завершение исполнителя не подтверждено. Сценарий остановлен; обратитесь к администратору.");
        }
    }

    /// <summary>Вход дочернего процесса. Только закрытый протокол родителя, одна операция за запуск.</summary>
    /// <param name="ownerId">PID родителя.</param>
    /// <param name="ownerStarted">Время запуска родителя UTC в ticks.</param>
    /// <param name="budget">Дедлайн в миллисекундах, до 60000 для подсветки, до 35000 для VODKA, иначе до 12000.</param>
    /// <param name="recorder">Режим административного Recorder.</param>
    /// <param name="recovery">Режим проверки файлов игры в обычном сеансе.</param>
    /// <returns>Ноль при корректном ответе, ненулевой код при отказе или ошибке.</returns>
    internal static int Worker(string ownerId, string ownerStarted, string budget, bool recorder = false, bool recovery = false)
    {
        if (!int.TryParse(ownerId, out var parentId) || !long.TryParse(ownerStarted, out var parentTicks) ||
            !int.TryParse(budget, out var ms) || ms<1 || ms>(recovery?60000:12000) || (recorder && recovery)) return 2;
        try
        {
            using var parent = Process.GetProcessById(parentId);
            using var self = Process.GetCurrentProcess();
            if (parent.StartTime.ToUniversalTime().Ticks != parentTicks || parent.SessionId != self.SessionId ||
                !string.Equals(parent.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return 3;
            using var limit = new CancellationTokenSource(ms);
            using var timer = new Timer(_ => Environment.Exit(124), null, ms, Timeout.Infinite);
            _ = Task.Run(() => { try { parent.WaitForExit(); Environment.Exit(125); } catch { Environment.Exit(125); } });
            using var input = Console.OpenStandardInput();
            using var output = Console.OpenStandardOutput();
            var ct = limit.Token;
            var request = LocalTransport.Read<Request>(input, ct).GetAwaiter().GetResult();
            bool Guard()
            {
                ct.ThrowIfCancellationRequested();
                LocalTransport.Write(output, new Message("guard"), ct).GetAwaiter().GetResult();
                return LocalTransport.Read<Permit>(input, ct).GetAwaiter().GetResult().Allowed;
            }
            try
            {
                if(request.Operation=="test-unsupported")throw new NotImplementedException();
                // Synthetic self-tests never touch UIA or any target. They still use the real process/IPC/watchdog.
                if (request.Operation == "test-hang") { Thread.Sleep(Timeout.Infinite); return 9; }
                if (request.Operation == "test-hang-after-guard")
                {
                    if (!Guard()) return 4;
                    Thread.Sleep(Timeout.Infinite);
                    return 9;
                }
                if (request.Operation == "test-deny")
                {
                    if (!Guard()) return 4;
                    return 9;
                }
                if (request.Operation == "test-result-without-guard")
                {
                    LocalTransport.Write(output, new Message("result", Result: new(true, "test")), ct).GetAwaiter().GetResult();
                    return 0;
                }
                if (request.Operation == "test-invalid-result")
                {
                    if (!Guard()) return 4;
                    LocalTransport.Write(output, new Message("result"), ct).GetAwaiter().GetResult();
                    return 0;
                }
                if (request.Operation == "test-invalid-guard")
                {
                    LocalTransport.Write(output, new Message("guard", Result: new(true, "test")), ct).GetAwaiter().GetResult();
                    return 0;
                }
                if (request.Operation == "test-result")
                {
                    if (!Guard()) return 4;
                    LocalTransport.Write(output, new Message("result", Result: new(true, "test")), ct).GetAwaiter().GetResult();
                    return 0;
                }
                var mode = recovery ? Mode.Recovery : recorder ? Mode.Recorder : Mode.Guest;
                if (!OperationAllowed(mode, request.Operation) ||
                    !(LightingOperation(mode,request.Operation)?Automation.Program.DesktopReady():
                        ModeAllowed(mode, GuestUiAutomation.GuestDesktop(), GuestWindowExplorer.RecorderDesktop())) || !Guard()) return 4;
                if(ms>12000&&request.Operation is not ("ghub-settings" or "msi-color" or "msi-settings" or "vodka-setup"))return 4;
                if(mode==Mode.Recovery)
                {
                    if(request.Operation=="vodka-setup"){
                        if(ms>35000||request.Snapshot!=null||request.Candidate!=null||request.Color!=null||request.MsiTarget!=null||
                           request.Pid<=0||request.Started<=0||!VodkaSetup.ValidPlan(request.Kind)||
                           !Automation.ProcessTree.HasParent(self.Id,parent.Id)||!Automation.ProcessTree.HasParent(request.Pid,parent.Id))return 4;
                        var invoked=VodkaSetup.Invoke(request.Pid,request.Started,request.Kind,Guard,ct);
                        LocalTransport.Write(output,new Message("result",Result:new(invoked,"vodka-setup")),ct).GetAwaiter().GetResult();
                        return 0;
                    }
                    if(LightingOperation(mode,request.Operation)){
                        if(request.Snapshot!=null||request.Candidate!=null||request.Pid<=0||request.Started<=0||
                            !long.TryParse(request.Kind,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out long handle)||handle<=0||
                            !Automation.ProcessTree.Update(new(){[parent.Id]=parent.StartTime.ToUniversalTime()}).Contains(self.Id))return 4;
                        if(request.Operation=="msi-color"?!MaintenanceJobs.Valid(CommandId.RgbPc,request.Color)||!MaintenanceJobs.MsiColor(request.MsiTarget):request.Color!=null||request.MsiTarget!=null)return 4;
                        var code=request.Operation is "msi-settings" or "msi-color"
                            ?MsiSettings.Configure(request.Pid,request.Started,new IntPtr(handle),Guard,ct,request.Color,request.MsiTarget)
                            :GHubSettings.Configure(request.Pid,request.Started,new IntPtr(handle),Guard,ct);
                        LocalTransport.Write(output,new Message("result",Result:new(code is "ready" or "applied",code)),ct).GetAwaiter().GetResult();
                        return 0;
                    }
                    if(request.Operation=="update-pilot"){
                        if(request.Pid!=0||request.Started!=0||request.Snapshot!=null||request.Candidate!=null||!SteamUpdatePilot.Supports(request.Kind))return 4;
                        var pilot=SteamUpdatePilot.TryInvoke(request.Kind,ct,Guard);
                        LocalTransport.Write(output,new Message("result",Result:new(pilot.Invoked,pilot.Message)),ct).GetAwaiter().GetResult();
                        return 0;
                    }
                    if(request.Pid!=0||request.Started!=0||request.Snapshot!=null||request.Candidate!=null||
                        (!SteamGameVerification.Supports(request.Kind)&&!LauncherGameVerification.Supports(request.Kind)))return 4;
                    var outcome=SteamGameVerification.Supports(request.Kind)
                        ?SteamGameVerification.TryInvoke(request.Kind,ct,Guard)
                        :LauncherGameVerification.TryInvoke(request.Kind,ct,Guard);
                    LocalTransport.Write(output,new Message("result",Result:new(outcome.Invoked,outcome.Message)),ct).GetAwaiter().GetResult();
                    return 0;
                }
                using var target = Process.GetProcessById(request.Pid);
                if (target.StartTime.ToUniversalTime().Ticks != request.Started || target.SessionId != self.SessionId) return 4;
                Message result;
                var app = mode == Mode.Guest && GuestAppPilot.Supports(request.Kind);
                if (request.Operation == "inspect" && (app || request.Kind is "sound" or "mouse" or "application") && request.Snapshot == null && request.Candidate == null)
                {
                    var snapshot = app ? GuestAppPilot.Inspect(target, request.Kind, Guard, ct) : request.Kind=="application"
                        ?GuestWindowExplorer.InspectApplication(target,Guard,ct)
                        :GuestWindowExplorer.Inspect(target, request.Kind, Guard, ct, recorder);
                    result = new("result", snapshot == null ? null : SnapshotWire.From(snapshot));
                }
                else if (request.Operation == "invoke" && (app || request.Kind is "sound" or "mouse") &&
                    request.Snapshot is {} wire && request.Candidate is {} candidate && wire.Kind == request.Kind &&
                    wire.Pid == target.Id && wire.Items is {Length: <= GuestScenarioCatalog.MaxCandidates})
                    result = new("result", Result: app
                        ? GuestAppPilot.Invoke(target, wire.ToSnapshot(), candidate, Guard, ct)
                        : GuestWindowExplorer.Invoke(target, wire.ToSnapshot(), candidate, Guard, ct, recorder));
                else if (request.Operation == "select" && request.Kind is GuestPlanner.Recording or GuestPlanner.Playback &&
                    request.Snapshot == null && request.Candidate == null)
                    result = new("result", Result: GuestUiAutomation.Select(target, request.Kind, Guard, ct));
                else return 4;
                LocalTransport.Write(output, result, ct).GetAwaiter().GetResult();
                return 0;
            }
            catch(Exception e) when(Automation.UiaSupport.Unsupported(e))
            {
                LocalTransport.Write(output,new Message(Automation.UiaSupport.Code),ct).GetAwaiter().GetResult();
                return 0;
            }
        }
        catch { return 5; }
    }

    /// <summary>Проверяет реальный IPC, жёсткий таймаут зависшего процесса, отказ и отмену без UIA.</summary>
    internal static async Task SelfTestAsync()
    {
        if (LightingOperation(Mode.Guest,"msi-color")||LightingOperation(Mode.Recovery,"verify-game")||
            !LightingOperation(Mode.Recovery,"msi-color")||ModeAllowed(Mode.Guest,false,true) || ModeAllowed(Mode.Recorder,true,false) ||
            !ModeAllowed(Mode.Guest,true,false) || !ModeAllowed(Mode.Recorder,false,true) ||
            !OperationAllowed(Mode.Recorder,"inspect") || !OperationAllowed(Mode.Recorder,"invoke") ||
            OperationAllowed(Mode.Recorder,"select") || OperationAllowed(Mode.Guest,"execute"))
            throw new InvalidOperationException("UIA mode isolation failed");
        GHubSettings.SelfTest();
        if(!OperationAllowed(Mode.Recovery,"msi-color")||OperationAllowed(Mode.Guest,"msi-color")||
           OperationAllowed(Mode.Recorder,"msi-color"))throw new InvalidOperationException("MSI color isolation failed");
        if(!OperationAllowed(Mode.Recovery,"msi-settings")||OperationAllowed(Mode.Guest,"msi-settings")||
           OperationAllowed(Mode.Recorder,"msi-settings"))throw new InvalidOperationException("MSI isolation failed");
        if(!OperationAllowed(Mode.Recovery,"ghub-settings")||OperationAllowed(Mode.Guest,"ghub-settings")||
           OperationAllowed(Mode.Recorder,"ghub-settings"))throw new InvalidOperationException("G HUB isolation failed");
        SteamUpdatePilot.SelfTest();
        if(!OperationAllowed(Mode.Recovery,"vodka-setup")||OperationAllowed(Mode.Guest,"vodka-setup")||OperationAllowed(Mode.Recorder,"vodka-setup"))throw new InvalidOperationException("VODKA isolation failed");
        if(!OperationAllowed(Mode.Recovery,"update-pilot")||OperationAllowed(Mode.Guest,"update-pilot")||OperationAllowed(Mode.Recorder,"update-pilot"))throw new InvalidOperationException("Pilot isolation failed");
        if(!OperationAllowed(Mode.Recovery,"verify-game")||OperationAllowed(Mode.Recovery,"inspect")||
            OperationAllowed(Mode.Guest,"verify-game")||OperationAllowed(Mode.Recorder,"verify-game")||
            ModeAllowed(Mode.Recovery,false,true))throw new InvalidOperationException("Recovery mode isolation failed");
        try{await Exchange(new("test-unsupported",0,0,""),()=>true,CancellationToken.None,TimeSpan.FromSeconds(8),Mode.Guest);throw new InvalidOperationException("Unsupported guest operation accepted");}
        catch(UncertainException e) when(e.Unsupported&&e.Message==Automation.UiaSupport.Detail){}
        var recoveryOk=await Exchange(new("test-result",0,0,""),()=>true,CancellationToken.None,TimeSpan.FromSeconds(8),Mode.Recovery);
        if(recoveryOk.Result?.Ok!=true)throw new InvalidOperationException("Recovery worker IPC failed");
        try{await Exchange(new("test-hang",0,0,""),()=>true,CancellationToken.None,TimeSpan.FromSeconds(2),Mode.Recovery);throw new InvalidOperationException("Hanging recovery accepted");}
        catch(UncertainException){}
        int recoveryGuards=0;
        try{await Exchange(new("test-deny",0,0,""),()=>{recoveryGuards++;return false;},CancellationToken.None,TimeSpan.FromSeconds(8),Mode.Recovery);throw new InvalidOperationException("Recovery consent bypass");}
        catch(UncertainException){}
        if(recoveryGuards!=1)throw new InvalidOperationException("Recovery repeated guard");
        var recorderOk = await Exchange(new("test-result", 0, 0, ""), () => true, CancellationToken.None, TimeSpan.FromSeconds(8), Mode.Recorder);
        if (recorderOk.Result?.Ok != true) throw new InvalidOperationException("Recorder worker IPC failed");
        try { await Exchange(new("test-hang", 0, 0, ""), () => true, CancellationToken.None, TimeSpan.FromSeconds(2), Mode.Recorder); throw new InvalidOperationException("Hanging recorder accepted"); }
        catch (UncertainException) { }
        var ok = await Exchange(new("test-result", 0, 0, ""), () => true, CancellationToken.None, TimeSpan.FromSeconds(8));
        if (ok.Result?.Ok != true) throw new InvalidOperationException("UIA worker IPC failed");
        // No success without a host grant, even if a worker returns exit code zero.
        foreach (var mode in new[]{Mode.Guest, Mode.Recorder, Mode.Recovery})
        {
            foreach (var (operation, expectedChecks) in new[]{
                ("test-result-without-guard",0),("test-invalid-result",1),("test-invalid-guard",0)})
            {
                int checks = 0;
                try
                {
                    await Exchange(new(operation, 0, 0, ""), () => { checks++; return true; },
                        CancellationToken.None, TimeSpan.FromSeconds(8), mode);
                    throw new InvalidOperationException("Invalid UIA protocol accepted: " + operation);
                }
                catch (UncertainException) { }
                if (checks != expectedChecks) throw new InvalidOperationException("Unexpected UIA permission checks: " + operation);
            }
        }
        var watch = Stopwatch.StartNew();
        try { await Exchange(new("test-hang", 0, 0, ""), () => true, CancellationToken.None, TimeSpan.FromSeconds(2)); throw new InvalidOperationException("Hanging worker accepted"); }
        catch (UncertainException) { }
        if (watch.Elapsed > TimeSpan.FromSeconds(8)) throw new InvalidOperationException("UIA deadline failed");
        int calls = 0;
        try { await Exchange(new("test-deny", 0, 0, ""), () => { calls++; return false; }, CancellationToken.None, TimeSpan.FromSeconds(8)); throw new InvalidOperationException("Worker executed without permission"); }
        catch (UncertainException) { }
        if (calls != 1) throw new InvalidOperationException("Unexpected permission retries");
        // A provider can hang after permission was already granted. Never replay that call.
        int granted = 0;
        try { await Exchange(new("test-hang-after-guard", 0, 0, ""), () => { granted++; return true; }, CancellationToken.None, TimeSpan.FromSeconds(4)); throw new InvalidOperationException("Post-consent hang accepted"); }
        catch (UncertainException) { }
        if (granted != 1) throw new InvalidOperationException("Post-consent worker guard repeated or not exercised");
        int brokenGuard = 0;
        try { await Exchange(new("test-result", 0, 0, ""), () => { brokenGuard++; throw new ApplicationException("Synthetic guard failure"); }, CancellationToken.None, TimeSpan.FromSeconds(8)); throw new InvalidOperationException("Failed consent check accepted"); }
        catch (UncertainException) { }
        if (brokenGuard != 1) throw new InvalidOperationException("Failed consent check repeated or not exercised");
        if (Worker("0","0","1000",recorder:true,recovery:true)!=2) throw new InvalidOperationException("Ambiguous worker mode accepted");
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        try { await Exchange(new("test-hang", 0, 0, ""), () => true, cancel.Token, TimeSpan.FromSeconds(8)); throw new InvalidOperationException("Cancelled worker accepted"); }
        catch (UncertainException) { }
        // Even a blocked parent-side permission callback must not hold the exchange open.
        using var releaseGuard = new ManualResetEventSlim(false);
        var guardEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var guardFinished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockedWatch = Stopwatch.StartNew();
        try
        {
            await Exchange(new("test-result", 0, 0, ""), () =>
            {
                guardEntered.TrySetResult(true);
                try { releaseGuard.Wait(); return true; }
                finally { guardFinished.TrySetResult(true); }
            }, CancellationToken.None, TimeSpan.FromSeconds(4));
            throw new InvalidOperationException("Blocked permission callback accepted");
        }
        catch (UncertainException) { }
        finally
        {
            releaseGuard.Set();
            if (guardEntered.Task.IsCompleted)
                await guardFinished.Task.WaitAsync(TimeSpan.FromSeconds(2));
        }
        if (!guardEntered.Task.IsCompleted || blockedWatch.Elapsed > TimeSpan.FromSeconds(8))
            throw new InvalidOperationException("Parent permission deadline failed");
        var recovered = await Exchange(new("test-result", 0, 0, ""), () => true, CancellationToken.None, TimeSpan.FromSeconds(8));
        if (recovered.Result?.Ok != true) throw new InvalidOperationException("UIA worker recovery failed");
    }
}
