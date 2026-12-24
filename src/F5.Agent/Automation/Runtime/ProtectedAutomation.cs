using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using Avalonia.Controls;
using Avalonia.Threading;
using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace F5.AgentInternal;

// A protected child receives only an absolute deadline, never credentials,
// selectors or commands. Losing the parent connection permanently revokes access.
internal sealed class ProtectedAutomation : IDisposable {
    static ProtectedAutomation? current;
    internal static bool Bound=>current!=null;
    internal static bool Allowed=>current?.Valid??true;
    static bool Mode(string mode)=>mode is "--studio" or "--worker" or "--guest-scenario-recorder" or "--setup";
    const string Prefix="F5DeviceOps.Interactive.";
    [DllImport("kernel32.dll")]static extern bool GetNamedPipeClientProcessId(SafePipeHandle handle,out uint id);
    [DllImport("kernel32.dll")]static extern bool GetNamedPipeServerProcessId(SafePipeHandle handle,out uint id);

    internal static async Task RunChild(string exe,string mode,DateTimeOffset until,CancellationToken cancel,
        CancellationToken shutdown,Action<Process> started){
        if(!Mode(mode)||until<=DateTimeOffset.UtcNow)throw new OperationCanceledException();
        var name=Guid.NewGuid().ToString("N");
        var acl=new PipeSecurity();
        acl.SetAccessRuleProtection(true,false);
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier("S-1-5-2"),PipeAccessRights.FullControl,AccessControlType.Deny));
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier("S-1-5-32-544"),PipeAccessRights.FullControl,AccessControlType.Allow));
        using var identity=WindowsIdentity.GetCurrent();
        acl.AddAccessRule(new PipeAccessRule(identity.User!,PipeAccessRights.FullControl,AccessControlType.Allow));
        using var server=NamedPipeServerStreamAcl.Create(Prefix+name,PipeDirection.Out,1,PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,0,256,acl);
        var start=new ProcessStartInfo(exe){UseShellExecute=true,Verb="runas",WorkingDirectory=Path.GetDirectoryName(exe)!};
        start.ArgumentList.Add("--agent-mode");start.ArgumentList.Add(mode);start.ArgumentList.Add(name);
        using var registration=cancel.Register(server.Dispose);
        cancel.ThrowIfCancellationRequested();
        using var child=await Task.Run(()=>Process.Start(start)??throw new IOException());
        started(child);
        using(var handshake=CancellationTokenSource.CreateLinkedTokenSource(cancel)){
            handshake.CancelAfter(TimeSpan.FromSeconds(10));
            await server.WaitForConnectionAsync(handshake.Token);
            if(!GetNamedPipeClientProcessId(server.SafePipeHandle,out var pid)||pid!=child.Id)
                throw new UnauthorizedAccessException();
            await server.WriteAsync(BitConverter.GetBytes(until.ToUnixTimeMilliseconds()),handshake.Token);
        }
        // Never terminate an installer that has already claimed its operation.
        await child.WaitForExitAsync(shutdown);
        if(child.ExitCode!=0&&!cancel.IsCancellationRequested)throw new IOException();
    }

    readonly DateTimeOffset expires;
    readonly long deadline;
    readonly WindowsSessionBoundary boundary;
    int revoked;
    bool Valid{
        get{
            if(DateTimeOffset.UtcNow>=expires||Environment.TickCount64>=deadline)Revoke();
            return Volatile.Read(ref revoked)==0;
        }
    }
    void Revoke()=>Interlocked.Exchange(ref revoked,1);
    ProtectedAutomation(DateTimeOffset expires){
        this.expires=expires;
        var remaining=(long)(expires-DateTimeOffset.UtcNow).TotalMilliseconds;
        deadline=Environment.TickCount64+Math.Clamp(remaining,0L,300_000L);
        boundary=new WindowsSessionBoundary(available=>{if(!available)Revoke();});
    }
    async Task Watch(Stream stream){
        try{await stream.ReadAsync(new byte[1]).ConfigureAwait(false);}
        catch(Exception e) when(e is IOException or ObjectDisposedException or OperationCanceledException){}
        finally{Revoke();}
    }
    internal static int Run(string mode,string name,Func<string[],int> start){
        if(!Mode(mode)||!Guid.TryParseExact(name,"N",out _)||current!=null||!OperatingSystem.IsWindows())return 3;
        using var pipe=new NamedPipeClientStream(".",Prefix+name,PipeDirection.In,PipeOptions.Asynchronous,TokenImpersonationLevel.Anonymous);
        try{
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            pipe.ConnectAsync(timeout.Token).GetAwaiter().GetResult();
            if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out var pid)||pid>int.MaxValue)return 3;
            using var parent=Process.GetProcessById((int)pid);
            using var self=Process.GetCurrentProcess();
            var installed=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Agent",StationFiles.AgentExecutable);
            if(parent.SessionId!=self.SessionId||parent.HasExited||!string.Equals(parent.MainModule?.FileName,installed,StringComparison.OrdinalIgnoreCase))return 3;
            var bytes=new byte[sizeof(long)];
            pipe.ReadExactlyAsync(bytes,timeout.Token).GetAwaiter().GetResult();
            using var session=new ProtectedAutomation(DateTimeOffset.FromUnixTimeMilliseconds(BitConverter.ToInt64(bytes)));
            if(!session.Valid||!session.boundary.Start()||!Automation.Program.DesktopReady())return 3;
            current=session;
            _=session.Watch(pipe);
            try{return session.Valid?start([mode]):3;}
            finally{current=null;}
        }catch(Exception e) when(e is not OutOfMemoryException){return 3;}
    }

    internal static Window Observe(Window window){
        if(current is not {} session)return window;
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(150)};
        void Check(){
            if(session.Valid)return;
            // Setup and Worker can veto closing while an operation is in flight.
            // Revoke the entire control tree now and retry at their safe boundary.
            window.IsEnabled=false;
            if(window is F5Dialog dialog)dialog.Interactions.DismissAll();
            window.Close();
        }
        window.Opened+=(_,_)=>{timer.Start();Check();};
        window.Activated+=(_,_)=>{if(!session.Valid)Dispatcher.UIThread.Post(Check);};
        timer.Tick+=(_,_)=>Check();
        window.Closed+=(_,_)=>timer.Stop();
        return window;
    }
    public void Dispose(){Revoke();boundary.Dispose();}

    internal static void SelfTest(){
        using var stale=new ProtectedAutomation(DateTimeOffset.UtcNow.AddSeconds(-1));
        using var locked=new ProtectedAutomation(DateTimeOffset.UtcNow.AddMinutes(2));
        using var closed=new ProtectedAutomation(DateTimeOffset.UtcNow.AddMinutes(2));
        if(stale.Valid||!locked.Valid||!closed.Valid||Mode("--managed-install")||Mode("--worker-job")||Mode("--agent-mode"))
            throw new InvalidOperationException("Protected UI lifetime");
        locked.Revoke();
        closed.Watch(Stream.Null).GetAwaiter().GetResult();
        if(locked.Valid||closed.Valid)throw new InvalidOperationException("Protected UI restored after revocation");
        Console.WriteLine("PASS: protected UI expiry, irreversible revocation and parent disconnect");
    }
}
