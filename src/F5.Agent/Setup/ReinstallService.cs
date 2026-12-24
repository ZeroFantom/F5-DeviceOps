using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using System.ServiceProcess;
using System.Text.Json;
using F5.Shared;
using Microsoft.Win32;

namespace F5.AgentInternal.Setup;

sealed partial class SetupForm {
    static string StationServiceImage=>Path.Combine(Root,"bin",StationFiles.ServiceExecutable);

    static bool ValidRegistration(RegisteredStation? cfg){
        if(cfg==null||!LocalTls.ValidPin(cfg.TlsPin))return false;
        var enrollment=new Enrollment(1,"service",Environment.MachineName,cfg.Server,cfg.Id,cfg.Token,cfg.AllowInsecureLab);
        return EnrollmentError(enrollment,Environment.MachineName)==null&&
            (cfg.TlsPin==null||new Uri(cfg.Server).Scheme=="https");
    }

    // Missing or malformed settings are distinct from an inaccessible or linked installation.
    static bool RegisteredStationSettingsValid(){
        var file=Path.Combine(Root,AgentDefaults.Files.Settings);
        if(UpdaterPathAbsent(Root))return false;
        NoLink(Root);
        if(UpdaterPathAbsent(file))return false;
        try{return ValidRegistration(JsonSerializer.Deserialize<RegisteredStation>(ReadMigrationText(file,16384),Json));}
        catch(JsonException){return false;}
        catch(InvalidDataException){return false;}
    }

    // Match the exact image and account used by Setup, with no arguments, variables or other executables.
    static bool OwnStationService(string? image,string? account,object? type)=>
        type is 16&&string.Equals(account,"LocalSystem",StringComparison.OrdinalIgnoreCase)&&
        (string.Equals(image,StationServiceImage,StringComparison.OrdinalIgnoreCase)||
         string.Equals(image,"\""+StationServiceImage+"\"",StringComparison.OrdinalIgnoreCase));

    static bool StationServiceExists(){
        using var key=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\"+ServiceName,false);
        if(key==null)return false;
        var image=key.GetValue("ImagePath",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        if(!OwnStationService(image,key.GetValue("ObjectName") as string,key.GetValue("Type")))
            throw new InstallationFailure("Регистрация F5DeviceOpsService не соответствует штатной службе станции. Замена отменена.");
        foreach(var path in new[]{Root,Path.Combine(Root,"bin"),StationServiceImage})
            if(!UpdaterPathAbsent(path))NoLink(path);
        return true;
    }

    // SERVICE_STATUS_PROCESS. The PID is authoritative only while running or paused.
    [StructLayout(LayoutKind.Sequential)]
    struct StationStatus {
        public uint Type;
        public ServiceControllerStatus State;
        public uint Controls,ExitCode,ServiceExitCode,Checkpoint,WaitHint;
        public int Pid;
        public uint Flags;
    }
    static class StationScm {
        [DllImport("advapi32.dll",SetLastError=true)]
        internal static extern bool QueryServiceStatusEx(SafeHandle service,int level,out StationStatus status,int size,out int needed);
        [DllImport("kernel32.dll",SetLastError=true)]
        internal static extern SafeProcessHandle OpenProcess(uint rights,bool inherit,int pid);
        [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode)]
        internal static extern bool QueryFullProcessImageName(SafeProcessHandle process,uint flags,StringBuilder name,ref int length);
        [DllImport("kernel32.dll",SetLastError=true)]
        internal static extern uint WaitForSingleObject(SafeProcessHandle process,uint milliseconds);
    }

    static StationStatus StationState(SafeHandle service){
        if(!StationScm.QueryServiceStatusEx(service,0,out var status,Marshal.SizeOf<StationStatus>(),out _))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if(status.Type!=16)throw new InstallationFailure("Служба F5 работает в неожиданном режиме. Замена отменена.");
        return status;
    }
    static bool StationProcessExited(SafeProcessHandle process)=>StationScm.WaitForSingleObject(process,0) switch {
        0=>true,258=>false,_=>throw new Win32Exception(Marshal.GetLastWin32Error())
    };
    static bool IsStationImage(string image)=>string.Equals(image,StationServiceImage,StringComparison.OrdinalIgnoreCase);
    static SafeProcessHandle? OpenStationImage(int pid,bool registered){
        if(pid<=0)throw new InstallationFailure("Windows не сообщила идентификатор процесса службы F5.");
        // No right to terminate or modify a process. Only SCM may stop our own service.
        const uint queryLimitedInformation=0x1000,synchronize=0x100000;
        var handle=StationScm.OpenProcess(queryLimitedInformation|synchronize,false,pid);
        try{
            if(handle.IsInvalid){
                var error=Marshal.GetLastWin32Error();
                if(error!=87)throw new Win32Exception(error); // ERROR_INVALID_PARAMETER: PID is gone.
            }else if(!StationProcessExited(handle)){
                var image=new StringBuilder(32768);
                int length=image.Capacity;
                if(!StationScm.QueryFullProcessImageName(handle,0,image,ref length)){
                    var error=Marshal.GetLastWin32Error();
                    if(!StationProcessExited(handle))throw new Win32Exception(error);
                }else if(IsStationImage(image.ToString()))return handle;
                else if(registered)throw new InstallationFailure("Запущенная служба F5 не соответствует установленному файлу. Замена отменена.");
            }
        }catch{handle.Dispose();throw;}
        handle.Dispose();
        return null;
    }
    static bool StationImageRunning(){
        var processes=Process.GetProcessesByName("F5.Service");
        try{
            foreach(var process in processes){
                using var handle=OpenStationImage(process.Id,registered:false);
                if(handle!=null)return true;
            }
            return false;
        }finally{foreach(var process in processes)process.Dispose();}
    }

    enum StopAction { Request,Wait,Drain }
    static StopAction NextStopAction(ServiceControllerStatus state,bool sent)=>state switch {
        ServiceControllerStatus.Stopped=>StopAction.Drain,
        ServiceControllerStatus.Running or ServiceControllerStatus.Paused when !sent=>StopAction.Request,
        _=>StopAction.Wait
    };

    static async Task RequestStationStop(){
        using var sc=new ServiceController{ServiceName=ServiceName};
        using var service=sc.ServiceHandle;
        SafeProcessHandle? original=null;
        try{
            var watch=Stopwatch.StartNew();
            for(;;){
                var status=StationState(service);
                var action=NextStopAction(status.State,original!=null);
                if(action==StopAction.Drain)break;
                if(watch.Elapsed>=TimeSpan.FromSeconds(30))
                    throw new InstallationFailure("Windows не подтвердила остановку F5DeviceOpsService за 30 секунд.");
                if(action==StopAction.Request){
                    original=OpenStationImage(status.Pid,registered:true);
                    if(original!=null){
                        var current=StationState(service);
                        if(current.Pid!=status.Pid||NextStopAction(current.State,false)!=StopAction.Request||
                           StationProcessExited(original)||!StationServiceExists()){
                            original.Dispose();original=null;
                        }else{
                            InstallationLog.Write("Остановка F5DeviceOpsService и ожидание выхода процесса");
                            try{sc.Stop(stopDependentServices:false);}
                            catch(InvalidOperationException) when(StationState(service).State is ServiceControllerStatus.StopPending or ServiceControllerStatus.Stopped){}
                            watch.Restart();
                        }
                    }
                }
                await Task.Delay(200);
            }
            // A service may report STOPPED before the executable and its DLLs are unloaded.
            watch.Restart();
            while(original!=null&&!StationProcessExited(original)){
                if(watch.Elapsed>=TimeSpan.FromSeconds(15))
                    throw new InstallationFailure("Служба остановлена, но её процесс не завершился за 15 секунд.");
                await Task.Delay(200);
            }
        }finally{original?.Dispose();}
    }

    static async Task StopStationService(){
        if(StationServiceExists())await RequestStationStop();
        // Also cover an already STOP_PENDING, stopped or unregistered service with a lingering process.
        var drain=Stopwatch.StartNew();
        while(StationImageRunning()){
            if(drain.Elapsed>=TimeSpan.FromSeconds(15))
                throw new InstallationFailure("Прежний процесс F5.Service.exe не завершился за 15 секунд. Проверьте состояние службы станции и повторите установку.");
            await Task.Delay(200);
        }
        if(StationServiceExists()){
            using var check=new ServiceController{ServiceName=ServiceName};
            if(check.Status!=ServiceControllerStatus.Stopped)
                throw new InstallationFailure("Служба F5 запустилась повторно. Замена файлов приостановлена.");
        }
    }

    static async Task DeleteStationService(){
        await StopStationService();
        if(!StationServiceExists())return;
        await Run("sc.exe","delete",ServiceName);
        // Deletion is deferred while another program holds an SCM handle.
        for(int i=0;i<100;i++){
            if(!StationServiceExists())return;
            await Task.Delay(150);
        }
        throw new InstallationFailure("Windows ещё удаляет F5DeviceOpsService. Закройте оснастку служб и повторите восстановление.");
    }

    static async Task CreateStationService(){
        if(StationServiceExists())throw new InstallationFailure("Служба станции уже зарегистрирована.");
        NoLink(Root);NoLink(Path.Combine(Root,"bin"));NoLink(StationServiceImage);
        await Run("sc.exe","create",ServiceName,"binPath=","\""+StationServiceImage+"\"","start=","auto","DisplayName=","F5 DeviceOps Maintenance");
        if(!StationServiceExists())throw new InstallationFailure("Регистрация службы станции не подтверждена.");
        await ConfigureServiceRecovery();
    }

    static void StationServiceSelfTest(){
        var image=StationServiceImage;
        if(!OwnStationService(image,"LocalSystem",16)||!OwnStationService("\""+image.ToLowerInvariant()+"\"","LocalSystem",16)||
           OwnStationService(image,"LocalService",16)||OwnStationService(image,"LocalSystem",32))
            throw new Exception("Invalid station service identity");
        foreach(var unexpected in new[]{null,"",StationFiles.ServiceExecutable,image+" --run",image+".old","\""+image+"\" --run",
            Path.Combine(Root,"bin","F5.Server.exe"),Path.Combine(Root,StationFiles.ServiceExecutable)})
            if(OwnStationService(unexpected,"LocalSystem",16))throw new Exception("Unexpected service accepted");
        if(!IsStationImage(image.ToLowerInvariant())||IsStationImage(image+".old")||
           IsStationImage(Path.Combine(Root,"backup",StationFiles.ServiceExecutable))||IsStationImage(Path.Combine(Root,"bin","F5.Server.exe")))
            throw new Exception("Station process path mismatch");
        if(OperatingSystem.IsWindows()){
            // Exercise the real handle and image lookup without touching any service.
            using var self=OpenStationImage(Environment.ProcessId,registered:false);
            if(self!=null)throw new Exception("Installer mistaken for a station service");
            try{using var wrong=OpenStationImage(Environment.ProcessId,registered:true);throw new Exception("Wrong SCM process accepted");}
            catch(InstallationFailure){}
            Console.WriteLine("PASS: station service process handle and unrelated image rejection");
        }
        foreach(var initial in new[]{ServiceControllerStatus.StartPending,ServiceControllerStatus.PausePending,ServiceControllerStatus.ContinuePending})
            if(NextStopAction(initial,false)!=StopAction.Wait)throw new Exception("Stop sent to pending service");
        foreach(var active in new[]{ServiceControllerStatus.Running,ServiceControllerStatus.Paused})
            if(NextStopAction(active,false)!=StopAction.Request||NextStopAction(active,true)!=StopAction.Wait)
                throw new Exception("Stop request must be sent exactly once");
        foreach(bool sent in new[]{false,true})
            if(NextStopAction(ServiceControllerStatus.StopPending,sent)!=StopAction.Wait||
               NextStopAction(ServiceControllerStatus.Stopped,sent)!=StopAction.Drain)
                throw new Exception("Process drain must follow the stopped state");
        var cfg=new RegisteredStation("https://server.example",Guid.NewGuid().ToString("N"),new string('A',64),null);
        if(!ValidRegistration(cfg)||!ValidRegistration(cfg with{Server="http://localhost/",AllowInsecureLab=true}))
            throw new Exception("Valid station registration rejected");
        foreach(var invalid in new[]{null,cfg with{Server="http://server.example"},cfg with{Server="https://server.example/api"},
            cfg with{Token="bad"},cfg with{Id="bad"},cfg with{TlsPin="bad"}})
            if(ValidRegistration(invalid))throw new Exception("Damaged station registration accepted");
    }
}
