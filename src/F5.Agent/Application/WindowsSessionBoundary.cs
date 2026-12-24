using Microsoft.Win32;

namespace F5.AgentInternal;

/// <summary>События интерактивного сеанса Windows, не события платной клубной сессии.
/// Не отслеживает пользователя, процессы или биллинг и не меняет состояние Windows.</summary>
internal sealed class WindowsSessionBoundary:IDisposable {
    readonly Action<bool> changed;
    bool subscribed;
    internal WindowsSessionBoundary(Action<bool> changed){this.changed=changed;}
    // true = interactive desktop may be available; false = invalidate local leases.
    internal static bool? Availability(SessionSwitchReason reason)=>reason switch{
        SessionSwitchReason.SessionLock or SessionSwitchReason.SessionLogoff or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect=>false,
        SessionSwitchReason.SessionUnlock or SessionSwitchReason.SessionLogon or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect=>true,
        _=>null
    };
    internal bool Start(){
        if(subscribed)return true;
        if(!OperatingSystem.IsWindows())return false;
        try{SystemEvents.SessionSwitch+=OnSwitch;subscribed=true;return true;}
        catch(InvalidOperationException){return false;}
        catch(System.ComponentModel.Win32Exception){return false;}
    }
    void OnSwitch(object? sender,SessionSwitchEventArgs e){if(Availability(e.Reason) is bool available)changed(available);}
    public void Dispose(){if(subscribed){SystemEvents.SessionSwitch-=OnSwitch;subscribed=false;}}
    internal static void SelfTest(){
        foreach(var reason in new[]{SessionSwitchReason.SessionLock,SessionSwitchReason.SessionLogoff,SessionSwitchReason.ConsoleDisconnect,SessionSwitchReason.RemoteDisconnect})
            if(Availability(reason)!=false)throw new InvalidOperationException("Windows session invalidation");
        foreach(var reason in new[]{SessionSwitchReason.SessionUnlock,SessionSwitchReason.SessionLogon,SessionSwitchReason.ConsoleConnect,SessionSwitchReason.RemoteConnect})
            if(Availability(reason)!=true)throw new InvalidOperationException("Windows desktop availability");
        if(Availability(SessionSwitchReason.SessionRemoteControl)!=null||Availability((SessionSwitchReason)0)!=null)throw new InvalidOperationException("Unexpected Windows event");
        Console.WriteLine("PASS: Windows session boundary classification (not a club session signal)");
    }
}
