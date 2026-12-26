using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Threading;
using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class LocalWindow {
    readonly Avalonia.Controls.TextBlock useNotice=Label("В поддерживаемых играх F5 проверяет только 5 кнопок мыши и 5 служебных клавиш; сохраняет минутные суммы за 24 часа. Без текста и истории ввода.",12,Muted);
    readonly DispatcherTimer useTimer=new(){Interval=TimeSpan.FromSeconds(5)};
    readonly DispatcherTimer transitionTimer=new(){Interval=TimeSpan.FromMilliseconds(25)};
    readonly DeviceTransitionSampler transitions=new();
    static readonly int[] DeviceKeys=[0x01,0x02,0x04,0x05,0x06,0x20,0x10,0x11,0x1B,0x09];
    IntPtr gameWindow;uint gamePid;long gameChecked;bool gameAllowed;
    readonly Queue<DeviceUseMinute> usePending=new();
    readonly int[] useDown=new int[DeviceUse.Controls.Length];
    long useMinute=-1;
    int useSamples,useMic=-1,useEpoch;
    bool useBusy;
    DateTimeOffset useLease;
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    void ResetTransitionScope(){gameWindow=IntPtr.Zero;gamePid=0;gameChecked=0;gameAllowed=false;transitions.Break();}
    bool GameScope(out IntPtr window,out uint pid){
        window=IntPtr.Zero;pid=0;
        if(!connected||DateTimeOffset.UtcNow>=useLease||exiting||!desktopAvailable||Unlocked||checkingPin){ResetTransitionScope();return false;}
        try{
            window=GetForegroundWindow();if(window==IntPtr.Zero||GetWindowThreadProcessId(window,out pid)==0||pid==0||pid>int.MaxValue){ResetTransitionScope();return false;}
            var now=Environment.TickCount64;
            if(window!=gameWindow||pid!=gamePid){ResetTransitionScope();gameWindow=window;gamePid=pid;}
            if(gameChecked==0||now-gameChecked>=500){
                gameChecked=now;
                using var process=Process.GetProcessById((int)pid);
                using var self=Process.GetCurrentProcess();
                gameAllowed=process.SessionId==self.SessionId&&GuestResources.KnownForegroundGame(process.ProcessName);
                if(!gameAllowed)transitions.Break();
            }
            // Never interpret access failure or a different desktop as released keys.
            if(!gameAllowed||!Automation.Program.DesktopReady()){ResetTransitionScope();return false;}
            return true;
        }catch(Exception e) when(e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException){ResetTransitionScope();return false;}
    }
    bool SameGameScope(IntPtr window,uint pid)=>desktopAvailable&&!Unlocked&&!checkingPin&&!exiting&&connected&&DateTimeOffset.UtcNow<useLease&&
        GetForegroundWindow()==window&&GetWindowThreadProcessId(window,out var after)!=0&&after==pid&&Automation.Program.DesktopReady();
    void SampleTransitions(){
        if(!transitionTimer.IsEnabled)return;
        if(!connected||DateTimeOffset.UtcNow>=useLease||exiting){SetDeviceUse(false);return;}
        try{
            if(!GameScope(out var hwnd,out var pid)){transitions.Break();return;}
            ushort mask=0;for(int i=0;i<DeviceKeys.Length;i++)if(GetAsyncKeyState(DeviceKeys[i])<0)mask|=(ushort)(1<<i);
            if(!SameGameScope(hwnd,pid)){ResetTransitionScope();return;}
            transitions.Observe(DateTimeOffset.UtcNow.ToUnixTimeSeconds()/60,Environment.TickCount64,mask);
        }catch(Exception e) when(e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException){
            // A failing native observation must never escape the dispatcher or
            // synthesize releases. The next eligible sample is only a baseline.
            ResetTransitionScope();
        }
    }
    void SetDeviceUse(bool enabled,bool transitionEnabled=false){
        useNotice.IsVisible=enabled&&!exiting;
        useNotice.Text=transitionEnabled?"В поддерживаемых играх F5 наблюдает переходы 5 кнопок мыши и группы 5 служебных клавиш. Только минутные суммы по ПК за 24 часа; без текста, событий ввода и истории гостя.":"В поддерживаемых играх F5 проверяет только 5 кнопок мыши и 5 служебных клавиш и доступность микрофона; минутные суммы за 24 часа.";
        if(enabled&&!exiting){
            useLease=DateTimeOffset.UtcNow.AddSeconds(35);
            if(!useTimer.IsEnabled)useTimer.Start();
            if(transitionEnabled){if(!transitionTimer.IsEnabled)transitionTimer.Start();}
            else if(transitionTimer.IsEnabled){transitionTimer.Stop();ResetTransitionScope();transitions.Reset();useEpoch++;usePending.Clear();}
            return;
        }
        if(!useTimer.IsEnabled&&!transitionTimer.IsEnabled)return;
        useEpoch++;useTimer.Stop();transitionTimer.Stop();ResetTransitionScope();transitions.Reset();
        useMinute=-1;useSamples=0;useMic=-1;Array.Clear(useDown);usePending.Clear();
    }
    async Task SampleDeviceUse(){
        if(useBusy)return;
        if(!connected||DateTimeOffset.UtcNow>=useLease||exiting){SetDeviceUse(false);return;}
        useBusy=true;var epoch=useEpoch;
        try{
            long minute=DateTimeOffset.UtcNow.ToUnixTimeSeconds()/60;
            if(minute!=useMinute){
                if(useSamples>0&&minute>useMinute&&minute<=useMinute+3)usePending.Enqueue(new(useMinute,useSamples,(int[])useDown.Clone(),useMic,transitionTimer.IsEnabled?transitions.Take(useMinute,minute):null));
                while(usePending.Count>3)usePending.Dequeue();
                useMinute=minute;useSamples=0;useMic=-1;Array.Clear(useDown);
            }
            if(useSamples<12&&GameScope(out var hwnd,out var pid)){
                ushort mask=0;for(int i=0;i<DeviceKeys.Length;i++)if(GetAsyncKeyState(DeviceKeys[i])<0)mask|=(ushort)(1<<i);
                if(!SameGameScope(hwnd,pid)){ResetTransitionScope();return;}
                for(int i=0;i<DeviceKeys.Length;i++)if((mask&(1<<i))!=0)useDown[i]++;
                useSamples++;
                if(useSamples==1){
                    var mic=await Task.Run(()=>GuestAudio.Meter(true,readPeak:false)!=null?1:GuestAudio.Meter(false,readPeak:false)!=null?0:-1);
                    if(epoch!=useEpoch)return;
                    useMic=mic;
                }
            }
            if(usePending.TryPeek(out var sample)){
                using var response=await Send(HttpMethod.Post,"device-use/record",sample);
                if(epoch!=useEpoch)return;
                if(response.IsSuccessStatusCode||(int)response.StatusCode is 400 or 403)usePending.Dequeue();
            }
        }catch(Exception e) when(e is not OutOfMemoryException){/* Keep the completed minute for a bounded retry. */}
        finally{useBusy=false;}
    }
}
