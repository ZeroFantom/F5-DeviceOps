using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace F5.Shared;

// Service (session 0) and the tray must never interleave an identity request
// and a direct RGB stream. The kernel object's lifetime is the reservation.
// No mutex ownership, waits, ACL changes or shared model data are required.
/// <summary>Согласует чтение модели UCAL и передачу цвета между службой станции и работающим в трее агентом.</summary>
internal sealed class UcalControl(string name,Func<long> ticks) {
    internal static readonly UcalControl Shared=new(@"Global\F5.DeviceOps.Ucal.Control",()=>Environment.TickCount64);
    const int Recheck=60_000,DisplayLifetime=600_000;
    readonly Dictionary<Guid,(long At,string? Model)> labels=[];
    (Guid Container,string Model)? streaming;
    /// <summary>Хранит сведения о модели до завершения активного потока подсветки.</summary>
    sealed class DisplayScope(UcalControl owner):IDisposable{
        /// <summary>Снимает отметку о передаче цвета под блокировкой кэша моделей.</summary>
        public void Dispose(){lock(owner.labels)owner.streaming=null;}
    }
    internal IDisposable DisplayWhileConnected(Guid container,string model){
        lock(labels){
            Remember(container,model);
            streaming=(container,model);
            return new DisplayScope(this);
        }
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    static extern SafeWaitHandle CreateMutexExW(IntPtr security,string name,uint flags,uint access);

    SafeWaitHandle? Reserve(){
        const uint Synchronize=0x00100000;
        const int AlreadyExists=183;
        var handle=CreateMutexExW(IntPtr.Zero,name,0,Synchronize);
        int error=Marshal.GetLastPInvokeError();
        if(!handle.IsInvalid&&error!=AlreadyExists)return handle;
        // The other security context may deny even SYNCHRONIZE. Treat that
        // exactly like an existing reservation, never fall back to local access.
        handle.Dispose();
        return null;
    }

    internal IDisposable ForStream(CancellationToken token){
        token.ThrowIfCancellationRequested();
        return Reserve()??throw new InvalidOperationException(
            "Контроллер Redragon занят или недоступен. Дождитесь окончания проверки или остановите другую передачу цвета.");
    }

    internal void Remember(Guid id,string? model){
        lock(labels){
            if(labels.Count>=8&&!labels.ContainsKey(id))labels.Remove(labels.MinBy(x=>x.Value.At).Key);
            labels[id]=(ticks(),model);
        }
    }

    internal string? Probe(Guid id,bool fresh,Func<CancellationToken,string?> read,CancellationToken token){
        token.ThrowIfCancellationRequested();
        string? display=null;
        lock(labels){
            if(!fresh&&streaming is {} live&&live.Container==id)return live.Model;
            if(!fresh&&labels.TryGetValue(id,out var last)){
                long age=ticks()-last.At;
                if(age is >=0 and <Recheck)return last.Model;
                if(age is >=0 and <DisplayLifetime)display=last.Model;
            }
        }
        // A fresh check never reuses even an in-flight inventory lookup.
        var lease=Reserve();
        if(lease==null)return display;
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(800);
        var ct=deadline.Token;
        // Only the reader releases the reservation, including when a blocked
        // HID call outlives this caller's timeout. Do not cancel task scheduling.
        var work=Task.Run(()=>{
            using(lease){
                try{
                    ct.ThrowIfCancellationRequested();
                    string? model=read(ct);
                    ct.ThrowIfCancellationRequested();
                    Remember(id,model);
                    return model;
                }catch(Exception e) when(e is not OutOfMemoryException){return null;}
            }
        });
        try{
            if(!work.Wait(800,token)){deadline.Cancel();return null;}
            token.ThrowIfCancellationRequested();
            return work.Result;
        }catch(OperationCanceledException){deadline.Cancel();throw;}
    }

    internal static void SelfTest(){
        if(!OperatingSystem.IsWindows())return;
        var key=@"Global\F5.DeviceOps.Ucal.Test."+Guid.NewGuid().ToString("N");
        long now=0;
        var agent=new UcalControl(key,()=>now);
        var service=new UcalControl(key,()=>now);
        var container=Guid.NewGuid();
        int calls=0;
        string Read(CancellationToken token){token.ThrowIfCancellationRequested();calls++;return "verified";}
        if(service.Probe(container,true,Read,default)!="verified")throw new Exception("UCAL initial probe");
        using(agent.ForStream(default)){
            now=Recheck+1;
            if(service.Probe(container,false,Read,default)!="verified"||service.Probe(container,true,Read,default)!=null||
               service.Probe(Guid.NewGuid(),false,Read,default)!=null||agent.Probe(container,false,Read,default)!=null)
                throw new Exception("UCAL identity cache isolation");
            now=DisplayLifetime;
            if(service.Probe(container,false,Read,default)!=null||calls!=1)throw new Exception("UCAL cache expiry");
            using(agent.DisplayWhileConnected(container,"live")){
                now+=DisplayLifetime;
                if(agent.Probe(container,false,Read,default)!="live"||agent.Probe(container,true,Read,default)!=null||
                   agent.Probe(Guid.NewGuid(),false,Read,default)!=null)throw new Exception("UCAL long-running stream");
            }
            if(agent.Probe(container,false,Read,default)!=null)throw new Exception("Stale live model");
            try{using var second=service.ForStream(default);throw new Exception("Concurrent UCAL stream");}
            catch(InvalidOperationException){}
        }
        if(service.Probe(container,true,Read,default)!="verified"||service.Probe(container,true,Read,default)!="verified"||calls!=3)
            throw new Exception("UCAL fresh checks reused a model");
        using var cancelled=new CancellationTokenSource();
        cancelled.Cancel();
        try{service.Probe(container,true,Read,cancelled.Token);throw new Exception("Cancelled UCAL probe");}
        catch(OperationCanceledException){}
        if(service.Probe(container,true,_=>{
            try{using var stream=agent.ForStream(default);throw new Exception("Reader lost reservation");}
            catch(InvalidOperationException){return "exclusive";}
        },default)!="exclusive")throw new Exception("UCAL reader exclusion");
        service.Probe(container,true,_=>throw new IOException(),default);
        using var released=agent.ForStream(default);
        Console.WriteLine("PASS: UCAL exclusive session, display-only TTL and fresh software checks");
    }
}
