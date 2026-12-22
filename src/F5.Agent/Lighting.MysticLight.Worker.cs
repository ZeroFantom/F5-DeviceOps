using System.Diagnostics;
using F5.Shared;

static partial class Lighting {
    internal sealed class MissingLedMap(string message):InvalidOperationException(message);
    const int MsiAttemptMilliseconds=10_000;
    static readonly object MsiGate=new();
    sealed record MsiRequest(int Owner,long Started,string Color,bool RepairOnly,bool Direct);
    sealed record MsiReply(string Kind,string Detail="");

    // Both attempts control the same SDK. A managed task timeout cannot stop
    // native code. Run each attempt in a disposable copy of the agent instead.
    public static string Msi(string hex,Func<bool>? permitted=null,bool repairOnly=false){
        if(!MaintenanceJobs.Valid("rgb-pc",hex))throw new FormatException("Ожидается #RRGGBB");
        lock(MsiGate){
            RequirePermission(permitted);
            var elapsed=Stopwatch.StartNew();
            var normal=RunMsiWorker(hex,permitted,repairOnly,false,elapsed);
            if(normal.Kind=="success")return normal.Detail;
            if(normal.Kind!="timeout")throw new InvalidOperationException(normal.Detail);

            // Some MSI versions return MLAPI_TIMEOUT before the full budget.
            // Never start the second method early, even for an immediate -2.
            while(elapsed.ElapsedMilliseconds<MsiAttemptMilliseconds){
                RequirePermission(permitted);
                Thread.Sleep((int)Math.Clamp(MsiAttemptMilliseconds-elapsed.ElapsedMilliseconds,1,100));
            }
            RequirePermission(permitted);
            string reason="Mystic Light · за 10 с нет подтверждения обычной записи"+
                (normal.Detail.Length>0?" ("+normal.Detail+")":"")+". ";
            var fallback=RunMsiWorker(hex,permitted,repairOnly,true,Stopwatch.StartNew());
            if(fallback.Kind=="success")return reason+fallback.Detail;
            if(fallback.Kind=="no-map")throw new MissingLedMap(reason+fallback.Detail);
            throw new InvalidOperationException(reason+"Direct All Sync · "+
                (fallback.Detail.Length>0?fallback.Detail:"нет ответа за 10 с. Проверьте цвет в MSI Center."));
        }
    }

    static MsiReply RunMsiWorker(string hex,Func<bool>? permitted,bool repairOnly,bool direct,Stopwatch elapsed){
        var exe=Environment.ProcessPath??throw new IOException("Не найден исполняемый файл Agent.");
        var info=new ProcessStartInfo(exe){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true
        };
        // Also support framework-dependent launches (dotnet F5.Agent.dll).
        if(Path.GetFileNameWithoutExtension(exe).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(Path.GetFullPath(Environment.GetCommandLineArgs()[0]));
        info.ArgumentList.Add("--msi-rgb-worker");
        using var owner=Process.GetCurrentProcess();
        using var child=Process.Start(info)??throw new IOException("Не удалось запустить исполнитель Mystic Light.");
        int Remaining()=>(int)Math.Max(0,MsiAttemptMilliseconds-elapsed.ElapsedMilliseconds);
        using var deadline=new CancellationTokenSource(Remaining());
        var ct=deadline.Token;
        try{
            var input=child.StandardInput.BaseStream;
            var output=child.StandardOutput.BaseStream;
            var request=new MsiRequest(owner.Id,owner.StartTime.ToUniversalTime().Ticks,hex,repairOnly,direct);
            LocalTransport.Write(input,request,ct).WaitAsync(ct).GetAwaiter().GetResult();
            bool authorized=false;
            while(true){
                var reply=LocalTransport.Read<MsiReply>(output,ct).WaitAsync(ct).GetAwaiter().GetResult();
                if(reply.Kind=="guard"){
                    RequirePermission(permitted);
                    ct.ThrowIfCancellationRequested();
                    LocalTransport.Write(input,true,ct).WaitAsync(ct).GetAwaiter().GetResult();
                    authorized=true;
                    continue;
                }
                if(!child.WaitForExit(Remaining()))return new("timeout");
                if(child.ExitCode!=0||reply.Kind is not ("success" or "error" or "timeout" or "no-map")||
                    (!authorized&&reply.Kind!="error"))
                    throw new InvalidDataException("Mystic Light · неверный ответ исполнителя.");
                return reply;
            }
        }catch(OperationCanceledException) when(ct.IsCancellationRequested){
            return new("timeout");
        }catch(EndOfStreamException){
            throw new IOException("Mystic Light · исполнитель SDK завершился без результата.");
        }finally{
            // Do not release the gate or attempt Direct All Sync while the
            // previous process might still be inside a vendor DLL call.
            try{if(!child.HasExited)child.Kill();}catch(InvalidOperationException) when(child.HasExited){}
            if(!child.WaitForExit(2000))
                throw new IOException("Mystic Light · остановка исполнителя не подтверждена. Повтор отменён.");
        }
    }

    internal static int MsiWorker(){
        // Parent normally enforces the 10 s deadline. Keep an independent
        // ceiling if the parent freezes or its input pipe is left open.
        using var ceiling=new Timer(_=>Environment.Exit(124),null,MsiAttemptMilliseconds+2000,Timeout.Infinite);
        try{
            using var input=Console.OpenStandardInput();
            using var output=Console.OpenStandardOutput();
            var request=LocalTransport.Read<MsiRequest>(input,default).GetAwaiter().GetResult();
            using var parent=Process.GetProcessById(request.Owner);
            using var self=Process.GetCurrentProcess();
            if(!F5.AgentInternal.Automation.ProcessTree.HasParent(self.Id,parent.Id)||
                parent.SessionId!=self.SessionId||parent.StartTime.ToUniversalTime().Ticks!=request.Started||
                !string.Equals(parent.MainModule?.FileName,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase)||
                !MaintenanceJobs.Valid("rgb-pc",request.Color))return 3;
            parent.Exited+=(_,_)=>Environment.Exit(125);
            parent.EnableRaisingEvents=true;
            void Send(MsiReply message)=>LocalTransport.Write(output,message,default).GetAwaiter().GetResult();
            bool Guard(){
                if(parent.HasExited)return false;
                Send(new("guard"));
                return LocalTransport.Read<bool>(input,default).GetAwaiter().GetResult();
            }
            try{
                F5.AgentInternal.RgbLocal.CheckControllers("msi");
                var result=MsiAttempt(request.Color,Guard,request.RepairOnly,request.Direct);
                Send(new("success",result));
            }catch(MsiTimeout ex){Send(new("timeout",ex.Message));}
            catch(MissingLedMap ex){Send(new("no-map",ex.Message));}
            catch(Exception ex){Send(new("error",ex.Message));}
            return 0;
        }catch(Exception){return 2;}
    }
}
