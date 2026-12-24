using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using F5.Shared;
using FlaUI.UIA3;

namespace F5.AgentInternal.Automation;

internal static partial class Program
{
    private sealed record StudioClaim([property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("kind")] string Kind, [property: JsonPropertyName("sha")] string Sha);
    private sealed record StudioProcess(int Pid, long Started);
    private sealed record StudioRequest(string Operation, StudioClaim Claim, StudioProcess[] Processes, RecordedStep? Step = null);
    private sealed record StudioReply(string Outcome, RecordedStep[] Candidates);
    private static readonly TimeSpan StudioCallBudget = TimeSpan.FromSeconds(15);

    /// <summary>Сохраняет блокировку записи до запуска реального установщика; существующая блокировка не заменяется.</summary>
    private static void ClaimStudio(string path, StudioClaim claim)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, claim);
        stream.Flush(true);
    }

    private static bool ValidStudioRequest(StudioRequest request)
    {
        if (request.Claim == null || !Guid.TryParseExact(request.Claim.Id, "N", out _) ||
            !CentralAssets.KindValid(request.Claim.Kind) || !CentralAssets.HashValid(request.Claim.Sha) ||
            request.Processes is not { Length: <= 256 } ||
            request.Processes.Any(p => p == null || p.Pid <= 0 || p.Started <= 0 || p.Started > DateTime.MaxValue.Ticks) ||
            request.Processes.Select(p => p.Pid).Distinct().Count() != request.Processes.Length) return false;
        if (request.Operation == "scan") return request.Step == null;
        if (request.Operation != "invoke" || request.Step == null) return false;
        try
        {
            ValidateScenario(new(1,request.Claim.Kind,request.Claim.Sha,[request.Step]));
            return true;
        }
        catch (InvalidDataException) { return false; }
    }

    private static HashSet<int> VerifiedStudioProcesses(StudioProcess[] processes)
    {
        using var self = Process.GetCurrentProcess();
        var living = new HashSet<int>();
        foreach (var item in processes)
        {
            try
            {
                using var process = Process.GetProcessById(item.Pid);
                if (!process.HasExited && process.SessionId == self.SessionId &&
                    process.StartTime.ToUniversalTime().Ticks == item.Started) living.Add(item.Pid);
            }
            catch { }
        }
        return living;
    }

    /// <summary>Выполняет одну операцию UIA отдельно от Studio; при неизвестном результате блокировка сохраняется.</summary>
    private static async Task<StudioReply> StudioExchange(StudioRequest request, TimeSpan budget)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath ?? throw new IOException("Agent executable unavailable"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true };
        using var owner = Process.GetCurrentProcess();
        foreach (var arg in new[] { "--studio-uia-worker",
            owner.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            owner.StartTime.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture) })
            info.ArgumentList.Add(arg);
        using var deadline = new CancellationTokenSource(budget);
        using var child = Process.Start(info) ?? throw new IOException("Studio UIA worker unavailable");
        void Kill(){try{if(!child.HasExited)child.Kill();}catch{}}
        using var kill = deadline.Token.Register(Kill);
        try
        {
            await LocalTransport.Write(child.StandardInput.BaseStream, request, deadline.Token).ConfigureAwait(false);
            var result = await LocalTransport.Read<StudioReply>(child.StandardOutput.BaseStream, deadline.Token).ConfigureAwait(false);
            await child.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            if (child.ExitCode != 0 || result.Candidates == null || result.Candidates.Length > 100)
                throw new InvalidDataException("Invalid Studio UIA reply");
            if (result.Outcome == UiaSupport.Code) throw new UiaSupport.UnsupportedOperation();
            return result;
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or InvalidOperationException)
        {
            throw new IOException("Studio: результат UIA не подтверждён. Запись остановлена; проверьте установщик вручную. Повтора не было.");
        }
        finally
        {
            Kill();
            if (!child.WaitForExit(2000)) throw new IOException("Studio: завершение исполнителя не подтверждено. Требуется ручная проверка.");
        }
    }

    private static StudioRequest StudioCall(string operation, StudioClaim claim, Dictionary<int,DateTime> tracked,
        RecordedStep? step = null)
    {
        var living = ProcessTree.Update(tracked);
        var request = new StudioRequest(operation,claim,living.Select(pid=>new StudioProcess(pid,tracked[pid].Ticks)).ToArray(),step);
        if (!ValidStudioRequest(request)) throw new InvalidDataException("Studio UIA request rejected");
        return request;
    }

    /// <summary>Закрытый вход административного Studio. Не запускает установщик и не принимает путь или команду.</summary>
    internal static int StudioUiaWorker(string parentId,string parentStarted)
    {
        if (!int.TryParse(parentId,out var pid)||!long.TryParse(parentStarted,out var ticks)) return 2;
        try
        {
            using var parent = Process.GetProcessById(pid);
            using var self = Process.GetCurrentProcess();
            if (parent.StartTime.ToUniversalTime().Ticks != ticks || parent.SessionId != self.SessionId ||
                !string.Equals(parent.MainModule?.FileName,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase)) return 3;
            using var timer = new Timer(_=>Environment.Exit(124),null,StudioCallBudget,Timeout.InfiniteTimeSpan);
            _=Task.Run(()=>{try{parent.WaitForExit();}catch{}Environment.Exit(125);});
            using var input=Console.OpenStandardInput();
            using var output=Console.OpenStandardOutput();
            var request=LocalTransport.Read<StudioRequest>(input,CancellationToken.None).GetAwaiter().GetResult();
            void Reply(StudioReply result)=>LocalTransport.Write(output,result,CancellationToken.None).GetAwaiter().GetResult();
            if (request.Operation=="test-hang"){Thread.Sleep(Timeout.Infinite);return 9;}
            if (request.Operation=="test-result"){Reply(new("scanned",[]));return 0;}
            try
            {
                if(request.Operation=="test-unsupported")throw new System.Runtime.InteropServices.COMException("fixture",unchecked((int)0x80004001));
                if(request.Operation=="provider-check")
                {
                    using(var provider=new UIA3Automation())
                        _=InstallerWindows(provider,[self.Id,parent.Id],CommandId.UpdateGhub);
                    Reply(new("provider-ready",[]));return 0;
                }
                using var identity=WindowsIdentity.GetCurrent();
                if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)||!DesktopReady()||
                    !Path.GetFullPath(AppContext.BaseDirectory).StartsWith(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Agent")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||
                    !ValidStudioRequest(request)) return 4;
                var claimPath=Path.Combine(Queue,"studio.claim");
                bool Authorized()=>DesktopReady()&&InstallerProtocol.Read<StudioClaim>(claimPath)==request.Claim;
                if(!Authorized())return 4;
                var living=VerifiedStudioProcesses(request.Processes);
                StudioReply result;
                // Dispose UIA before sending a success frame: a hung provider during disposal is also a failure.
                using(var automation=new UIA3Automation())
                {
                    if(request.Operation=="scan")
                    {
                        var candidates=Buttons(automation,living,request.Claim.Kind).Select(x=>x.Selector).Distinct().Take(100).ToArray();
                        result=new("scanned",candidates);
                    }
                    else
                    {
                        var matches=Match(Buttons(automation,living,request.Claim.Kind),request.Step!);
                        if(matches.Length!=1)result=new("missing",[]);
                        else
                        {
                            var element=matches[0].Button;
                            var pattern=element.Patterns.Invoke.Pattern;
                            if(!Authorized()||!element.IsEnabled||element.IsOffscreen||
                                !VerifiedStudioProcesses(request.Processes).Contains(element.Properties.ProcessId.ValueOrDefault))return 4;
                            pattern.Invoke();
                            result=new("invoked",[]);
                        }
                    }
                }
                if(!Authorized())return 4;
                Reply(result);return 0;
            }
            catch(Exception e) when(UiaSupport.Unsupported(e))
            {
                Reply(new(UiaSupport.Code,[]));return 0;
            }
        }
        catch{return 5;}
    }

    // Run the same read-only UIA query used by installers in a time-bounded child before publishing ready.json.
    private static async Task CheckUiaProvider()
    {
        var request=new StudioRequest("provider-check",new StudioClaim("","",""),[]);
        if((await StudioExchange(request,StudioCallBudget)).Outcome!="provider-ready")
            throw new InvalidOperationException("FlaUI UIA3 desktop provider unavailable");
    }

    /// <summary>Проверяет контракт Studio, отказ запрещённого селектора, доступность UIA3 и таймаут дочернего процесса.</summary>
    internal static async Task StudioWatchdogSelfTest()
    {
        var claim=new StudioClaim(Guid.NewGuid().ToString("N"),CommandId.UpdateGhub,new string('A',64));
        var request=new StudioRequest("invoke",claim,[new(1,1)],new("G HUB Installer","Install","install"));
        if(!ValidStudioRequest(request)||ValidStudioRequest(request with{Step=new("Other window","Install","")})||
            ValidStudioRequest(request with{Step=new("G HUB Installer","Restart now","")})||
            ValidStudioRequest(request with{Processes=[new(1,1),new(1,2)]})||
            ValidStudioRequest(request with{Operation="shell"})||ValidStudioRequest(request with{Claim=claim with{Sha="bad"}}))
            throw new InvalidOperationException("Studio request policy failed");
        var synthetic=new StudioRequest("test-result",claim,[]);
        if((await StudioExchange(synthetic,TimeSpan.FromSeconds(8))).Outcome!="scanned")
            throw new InvalidOperationException("Studio IPC failed");
        try{await StudioExchange(synthetic with{Operation="test-unsupported"},TimeSpan.FromSeconds(8));throw new InvalidOperationException("Unsupported Studio operation accepted");}
        catch(UiaSupport.UnsupportedOperation){}
        await CheckUiaProvider();
        var watch=Stopwatch.StartNew();
        try{await StudioExchange(synthetic with{Operation="test-hang"},TimeSpan.FromSeconds(2));throw new InvalidOperationException("Hanging Studio accepted");}
        catch(IOException){}
        if(watch.Elapsed>TimeSpan.FromSeconds(8))throw new InvalidOperationException("Studio deadline failed");
        if((await StudioExchange(synthetic,TimeSpan.FromSeconds(8))).Outcome!="scanned")
            throw new InvalidOperationException("Studio recovery failed");
    }
}
