using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using Avalonia.Controls;
using F5.Shared;
using System.Diagnostics;

namespace F5.AgentInternal;

internal sealed partial class LocalWindow {
    string? lastNvidiaOpen;
    bool CanPrepareNvidia(string id)=>RemoteReady&&!lifetime.IsCancellationRequested&&!guest.HasGuestSession&&
        !automationOpen&&!remoteJobPending&&!testing&&work==null&&appTask is not {IsCompleted:false}&&
        replay is not {IsCompleted:false}&&NvidiaClientLaunch.Matches(serviceJob,id)&&CanOpenClient()&&
        VendorWindow.CanOpen(InteractionOpen,id,automationProgressId,
            automationProgress?.Parent is StackPanel panel&&interactionLayer.Current(panel));

    async Task PrepareNvidia(string id){
        var ct=lifetime.Token;
        try{
            await Task.Run(()=>NvidiaClientLaunch.Open(()=>ReadPermission(()=>CanPrepareNvidia(id),ct),ct),ct);
        }catch(Exception e) when(e is not OutOfMemoryException){
            if(!exiting)WriteLog("NVIDIA App · запуск клиента не подтверждён · "+e.GetType().Name);
        }
    }
}

internal static class NvidiaClientLaunch {
    const string OpenProgress="NVIDIA App · открываем клиент для проверки Game Ready";
    internal static bool Matches(Job? job,string id)=>Guid.TryParseExact(id,"N",out _)&&
        job is {Kind:CommandId.UpdateNvidiaDriver,State:"delivered",Origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin,ConfirmNvidiaBundle:true,
            CancelRequested:false,Progress:OpenProgress}&&job.Id==id;

    static ProcessStartInfo StartInfo(string root){
        var path=Path.Combine(root,"NVIDIA Corporation","NVIDIA App","CEF","NVIDIA App.exe");
        return new(path){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(path)!};
    }
    internal static void SelfTest(){
        var id=Guid.NewGuid().ToString("N");
        var job=new Job(id,CommandId.UpdateNvidiaDriver,DateTimeOffset.UtcNow,State:"delivered",
            Origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin,Progress:OpenProgress,ConfirmNvidiaBundle:true);
        if(!Matches(job,id)||Matches(job,Guid.NewGuid().ToString("N"))||Matches(null,id)||
           new[]{job with{Origin="guest"},job with{State="queued"},job with{Kind=CommandId.UpdateNvidiaApp},
               job with{ConfirmNvidiaBundle=false},job with{CancelRequested=true},job with{Progress=OpenProgress+"!"}}
               .Any(j=>Matches(j,id)))
            throw new InvalidOperationException("NVIDIA client job scope");
        var info=StartInfo("test");
        var folder=Path.Combine("test","NVIDIA Corporation","NVIDIA App","CEF");
        if(info.UseShellExecute||info.ArgumentList.Count!=0||info.Arguments!=""||info.Verb!=""||
           info.FileName!=Path.Combine(folder,"NVIDIA App.exe")||info.WorkingDirectory!=folder)
            throw new InvalidOperationException("NVIDIA client process launch contract");
        Console.WriteLine("PASS: NVIDIA desktop request scope and fixed argument-free executable");
    }

    // Only the normal interactive tray may start the signed application. Never
    // ask the elevated installer to create a process under another identity.
    internal static void Open(Func<bool> allowed,CancellationToken ct){
        bool Ready()=>!ct.IsCancellationRequested&&allowed()&&GuestUiAutomation.GuestDesktop();
        if(!Ready())return;
        var root=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if(!Path.IsPathFullyQualified(root))return;
        var start=StartInfo(root);
        var exe=start.FileName;
        LauncherWorkflow.RequireOrdinaryFile(exe);
        using var locked=File.OpenRead(exe);
        if(!GuestAppPilot.Signed(exe,"nvidia-app"))throw new InvalidDataException();
        // A visible client needs no second activation. A tray-only application
        // may handle one ordinary launch through its own single-instance logic.
        using var self=Process.GetCurrentProcess();
        var candidates=Process.GetProcessesByName("NVIDIA App");
        try{
            foreach(var candidate in candidates)
                if(!candidate.HasExited&&candidate.SessionId==self.SessionId&&candidate.MainWindowHandle!=IntPtr.Zero)
                    return;
        }finally{foreach(var candidate in candidates)candidate.Dispose();}
        if(!Ready())return;
        using var child=Process.Start(start)??throw new IOException();
    }
}
