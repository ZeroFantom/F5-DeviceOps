using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Threading;
using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class LocalWindow {
    readonly Avalonia.Controls.TextBlock useNotice=Label("В играх F5 считает активность кнопок мыши и служебных клавиш и проверяет доступность микрофона. Показатели суммируются за 24 часа.",12,Muted);
    readonly DispatcherTimer useTimer=new(){Interval=TimeSpan.FromSeconds(5)};
    readonly Queue<DeviceUseMinute> usePending=new();
    readonly int[] useDown=new int[DeviceUse.Controls.Length];
    long useMinute=-1;
    int useSamples,useMic=-1,useEpoch;
    bool useBusy;
    DateTimeOffset useLease;
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    static bool InGame(){
        try{
            if(GetWindowThreadProcessId(GetForegroundWindow(),out var pid)==0||pid>int.MaxValue)return false;
            using var process=Process.GetProcessById((int)pid);
            // javaw is shared by many desktop programs and is not sufficient evidence of a game.
            return GuestResources.KnownForegroundGame(process.ProcessName);
        }catch(Exception e) when(e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception){return false;}
    }
    void SetDeviceUse(bool enabled){
        useNotice.IsVisible=enabled&&!exiting;
        if(enabled&&!exiting){useLease=DateTimeOffset.UtcNow.AddSeconds(35);if(!useTimer.IsEnabled)useTimer.Start();return;}
        if(!useTimer.IsEnabled)return;
        useEpoch++;useTimer.Stop();useMinute=-1;useSamples=0;useMic=-1;Array.Clear(useDown);usePending.Clear();
    }
    async Task SampleDeviceUse(){
        if(useBusy)return;
        if(!connected||DateTimeOffset.UtcNow>=useLease||exiting){SetDeviceUse(false);return;}
        useBusy=true;var epoch=useEpoch;
        try{
            long minute=DateTimeOffset.UtcNow.ToUnixTimeSeconds()/60;
            if(minute!=useMinute){
                if(useSamples>0&&minute>useMinute&&minute<=useMinute+3)usePending.Enqueue(new(useMinute,useSamples,(int[])useDown.Clone(),useMic));
                while(usePending.Count>3)usePending.Dequeue();
                useMinute=minute;useSamples=0;useMic=-1;Array.Clear(useDown);
            }
            if(desktopAvailable&&!Unlocked&&!checkingPin&&useSamples<12&&InGame()){
                int[] keys=[0x01,0x02,0x04,0x05,0x06,0x20,0x10,0x11,0x1B,0x09];
                for(int i=0;i<keys.Length;i++)if(GetAsyncKeyState(keys[i])<0)useDown[i]++;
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
