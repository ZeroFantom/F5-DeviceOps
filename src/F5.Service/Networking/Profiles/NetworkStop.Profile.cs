using System.ComponentModel;
using System.ServiceProcess;

namespace F5.Network;

internal static partial class NetworkStop {
    enum Status { Unknown, Absent, Stopped, Running, Other }
    readonly record struct ProfileState(bool? Managed,int? OtherProcesses,Status Service,Status Driver);

    static T? Observe<T>(Func<T> read) where T:struct {
        try{return read();}
        catch(Exception e) when(e is Win32Exception or InvalidOperationException or UnauthorizedAccessException
            or System.Security.SecurityException or IOException or NotSupportedException){return null;}
    }

    static Status State(ServiceController service)=>service.Status switch{
        ServiceControllerStatus.Stopped=>Status.Stopped,
        ServiceControllerStatus.Running=>Status.Running,
        _=>Status.Other
    };

    static Status ServiceState(){
        if(!NetworkSetup.HasZapretService)return Status.Absent;
        using var service=new ServiceController("zapret");
        return State(service);
    }

    // WinDivert may be shared. Read device state only, without attempting to unload a driver.
    static Status DriverState(){
        var drivers=ServiceController.GetDevices();
        try{
            const string name="WinDivert";
            var states=drivers.Where(d=>d.ServiceName.StartsWith(name,StringComparison.OrdinalIgnoreCase)&&
                d.ServiceName[name.Length..].All(c=>char.IsAsciiDigit(c)||c=='.')).Select(State).ToArray();
            if(states.Length==0)return Status.Absent;
            if(states.Contains(Status.Running))return Status.Running;
            return states.All(s=>s==Status.Stopped)?Status.Stopped:Status.Other;
        }finally{foreach(var driver in drivers)driver.Dispose();}
    }

    static ProfileState ReadProfile()=>new(
        Observe(()=>MediaNetwork.ActiveName!=null),Observe(MediaNetwork.OtherProcessCount),
        Observe(ServiceState)??Status.Unknown,Observe(DriverState)??Status.Unknown);

    internal static string ProfileReport(){
        var state=ReadProfile();
        return "Профиль F5 · "+(state.Managed switch{true=>"работает",false=>"не обнаружен",_=>"не проверен"})+
            ". Другие процессы Zapret · "+(state.OtherProcesses?.ToString()??"не проверены")+
            ". Служба Zapret · "+Describe(state.Service)+". Драйвер WinDivert · "+Describe(state.Driver)+
            ". Доступность сайтов и голосового чата не проверялась.";
    }

    static string Describe(Status status)=>status switch{
        Status.Absent=>"нет в списке Windows",
        Status.Stopped=>"остановлено",
        Status.Running=>"работает",
        Status.Other=>"остановка не подтверждена",
        _=>"статус неизвестен"
    };

    /// <summary>Сверяет результат остановки. Сторонние процессы и общий драйвер доступны только для наблюдения.</summary>
    static string StopProfile(Func<MediaNetwork.ManagedStop> stopManaged,Func<bool>? stopService,Func<ProfileState> read){
        MediaNetwork.ManagedStop? managed=null;
        string? failure=null;
        try{
            managed=stopManaged();
            stopService?.Invoke();
        }catch(Exception e){
            var target=managed==null?"профиля F5":"службы Zapret";
            failure=e switch{
                Refusal=>e.Message,
                System.TimeoutException or System.ServiceProcess.TimeoutException=>"Истекло время ожидания остановки "+target+".",
                UnauthorizedAccessException or System.Security.SecurityException or Win32Exception {NativeErrorCode:5}=>
                    "Нет доступа для проверки или остановки "+target+".",
                _=>"Ошибка при остановке "+target+"."
            };
        }
        var state=read();
        var summary=state.Managed switch{
            true=>"Процесс профиля F5 работает.",
            false when managed is {WasRunning:true}=>"Профиль F5 остановлен.",
            false=>"Активного профиля F5 нет.",
            _=>"Состояние процесса F5 неизвестно."
        };
        summary+=" Другие процессы Zapret · "+(state.OtherProcesses?.ToString()??"не проверены")+
            ". Служба Zapret · "+Describe(state.Service)+". Драйвер WinDivert · "+Describe(state.Driver)+".";
        if(state.OtherProcesses>0)summary+=" F5 не останавливал сторонние процессы.";
        if(state.Driver==Status.Running)summary+=" Драйвер может использоваться другими приложениями.";
        summary+=" Доступ к сайтам и работа браузера не проверялись.";
        if(managed is {Cleaned:false})summary+=" Не удалось полностью удалить временные файлы профиля.";
        if(failure!=null||state.Managed!=false||
            (stopService!=null&&(state.Service is not (Status.Absent or Status.Stopped)||state.OtherProcesses!=0)))
            throw new Refusal("Не удалось подтвердить остановку. "+(failure==null?"":failure+" ")+summary);
        return summary;
    }

    static void CheckProfileStop(){
        var clear=new ProfileState(false,0,Status.Absent,Status.Running);
        var calls=new List<string>();
        MediaNetwork.ManagedStop Stop(){calls.Add("profile");return new(true,false);}
        bool Service(){calls.Add("service");return true;}
        ProfileState Read(){calls.Add("read");return clear;}
        var report=StopProfile(Stop,Service,Read);
        if(!calls.SequenceEqual(["profile","service","read"])||!report.Contains("Профиль F5 остановлен")||
           !report.Contains("временные файлы")||!report.Contains("WinDivert · работает"))
            throw new Exception("Driver or cleanup confused with profile stop");
        var other=clear with {OtherProcesses=1,Service=Status.Running};
        if(!StopProfile(()=>new(false,true),null,()=>other).Contains("Активного профиля F5 нет"))
            throw new Exception("Unrelated profile was counted as managed");
        foreach(var bad in new[]{clear with {Managed=true},clear with {Managed=null},clear with {Service=Status.Running},
            clear with {Service=Status.Unknown},clear with {OtherProcesses=1},clear with {OtherProcesses=null}}){
            try{StopProfile(Stop,Service,()=>bad);throw new Exception("Unconfirmed profile stop accepted");}
            catch(Refusal e) when(e.Message.Contains("Не удалось подтвердить остановку")){}
        }
        calls.Clear();
        try{StopProfile(()=>throw new System.TimeoutException(),Service,Read);throw new Exception("Timed out stop accepted");}
        catch(Refusal e) when(e.Message.Contains("Истекло время")&&calls.SequenceEqual(["read"])){}
        try{StopProfile(Stop,()=>throw new UnauthorizedAccessException("private"),Read);throw new Exception("Service denial hidden");}
        catch(Refusal e) when(e.Message.Contains("Нет доступа")&&!e.Message.Contains("private")&&e.Message.Contains("Профиль F5 остановлен")){}
    }
}
