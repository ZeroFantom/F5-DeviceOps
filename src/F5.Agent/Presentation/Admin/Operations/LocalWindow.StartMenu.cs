using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;

namespace F5.AgentInternal;

// A focused test of Win alone can briefly hand focus to Start. Never subscribe to
// background input or treat a Windows shortcut, another window or a timeout as Start.
internal sealed class StartMenuPause {
    const long WindowMs=600,PauseMs=6000;
    long? armed,paused;
    string? down;
    internal bool Paused=>paused.HasValue;
    internal void Reset(){down=null;armed=paused=null;}
    internal void Key(string id,bool pressed,KeyModifiers modifiers,long now){
        if(Paused)return;
        if(id is not ("LWin" or "RWin")||(modifiers&~KeyModifiers.Meta)!=0){Reset();return;}
        if(pressed){
            if(down!=null&&down!=id){Reset();return;}
            down=id;
        }else if(down!=id)return;
        else down=null;
        armed=now;
    }
    internal bool Begin(long now){
        if(armed is not {} start||now-start is <0 or >WindowMs)return false;
        Reset();paused=now;return true;
    }
    internal bool Valid(long now)=>paused is {} start&&now-start is >=0 and <PauseMs;
    internal static bool IsStartPath(string? path,string windows){
        if(string.IsNullOrEmpty(path)||string.IsNullOrEmpty(windows))return false;
        var apps=Path.Combine(windows,"SystemApps");
        return path.Equals(Path.Combine(apps,"Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy","StartMenuExperienceHost.exe"),StringComparison.OrdinalIgnoreCase);
    }
    internal static void SelfTest(){
        var x=new StartMenuPause();
        x.Key("LWin",true,KeyModifiers.Meta,10);x.Key("LWin",false,KeyModifiers.None,15);
        if(!x.Begin(20)||!x.Valid(22)||x.Valid(6020))throw new Exception("Start timeout");
        x.Reset();x.Key("RWin",true,KeyModifiers.Meta,100);x.Key("D",true,KeyModifiers.Meta,101);
        x.Key("RWin",false,KeyModifiers.None,109);
        if(x.Begin(110))throw new Exception("Windows shortcut is not a key test");
        x.Key("LWin",true,KeyModifiers.Meta,10);
        if(x.Begin(800)||IsStartPath(Path.Combine("vendor","StartMenuExperienceHost.exe"),"windows")||
            !IsStartPath(Path.Combine("windows","SystemApps","Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy","StartMenuExperienceHost.exe"),"windows"))
            throw new Exception("Only the Windows Start host qualifies");
    }
}

internal sealed partial class LocalWindow {
    static bool StartIsForeground(){
        if(!OperatingSystem.IsWindows())return false;
        try{
            if(GetWindowThreadProcessId(GetForegroundWindow(),out var pid)==0||pid>int.MaxValue)return false;
            using var shell=Process.GetProcessById((int)pid);
            using var self=Process.GetCurrentProcess();
            return shell.SessionId==self.SessionId&&StartMenuPause.IsStartPath(shell.MainModule?.FileName,
                Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        }catch(Exception e) when(e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or UnauthorizedAccessException){return false;}
    }
    void HandleFocusLoss(){
        if(IsActive)return;
        if(!InteractionOpen&&guest.AllowAdminHandoff())return;
        if(!InteractionOpen&&peripheralTest is {} panel&&!panel.StartMenu.Paused&&panel.StartMenu.Begin(Environment.TickCount64)){
            panel.Stop();
            if(IsVisible&&WindowState!=WindowState.Minimized&&RemoteReady&&StartIsForeground()){
                _=WaitForStart(panel);
                return;
            }
            panel.StartMenu.Reset();
        }
        if(adminSession!=null||checkingPin)LockAdmin();
    }
    async Task WaitForStart(PeripheralHealthPanel panel){
        var epoch=lockEpoch;
        var local=adminSession!=null;
        // Conceal and disable the admin UI for the whole pause. The normal session
        // expiry, Windows lock, disconnect, minimization and PIN checks still apply.
        if(local){adminBody.IsEnabled=false;adminBody.Opacity=0;}
        try{
            while(ReferenceEquals(peripheralTest,panel)&&epoch==lockEpoch){
                if(!RemoteReady||!IsVisible||WindowState==WindowState.Minimized||local&&!Unlocked||
                   !panel.StartMenu.Valid(Environment.TickCount64))break;
                if(IsActive)return;
                if(!StartIsForeground())break;
                await Task.Delay(60);
            }
            if(epoch==lockEpoch&&ReferenceEquals(peripheralTest,panel)){
                if(local)LockAdmin();else panel.Cancel();
            }
        }finally{
            panel.StartMenu.Reset();
            if(local){
                adminBody.Opacity=1;
                if(epoch==lockEpoch&&Unlocked&&IsActive)adminBody.IsEnabled=true;
            }
        }
    }
}
