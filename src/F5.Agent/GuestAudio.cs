using System.Globalization;
using System.Runtime.InteropServices;

namespace F5.AgentInternal;

// Windows Core Audio. No microphone capture, no endpoint switching, no mute changes.
// Only the current console rendering endpoint can be written.
internal static class GuestAudio {
    internal record State(string Id,int Percent,bool Muted);
    internal interface IEndpoint:IDisposable {
        State Read();
        void Set(int percent);
    }
    internal static int? Target(GuestAction a,int before)=>a.Name switch{
        GuestPlanner.VolumeSet when int.TryParse(a.Value,NumberStyles.None,CultureInfo.InvariantCulture,out var n)&&n is >=0 and <=100=>n,
        GuestPlanner.VolumeUp when a.Value==null=>before>=80?before:Math.Min(80,before+10),
        GuestPlanner.VolumeDown when a.Value==null=>Math.Max(0,before-10),
        _=>null};
    static string Description(State s)=>s.Percent+"%"+(s.Muted?" · отключён звук":" · звук не отключён");
    static bool Allowed(Func<bool> allowed,CancellationToken ct){ct.ThrowIfCancellationRequested();return allowed();}
    internal static GuestActionResult Run(GuestAction action,Func<bool> allowed,CancellationToken ct){
        bool Guard()=>allowed()&&GuestUiAutomation.GuestDesktop()&&!GuestResources.GameRunning();
        return Execute(action,Guard,(capture)=>new Endpoint(capture),ct);
    }
    internal static GuestActionResult Execute(GuestAction action,Func<bool> allowed,Func<bool,IEndpoint> open,CancellationToken ct){
        try{
            if(!GuestPlanner.IsAudio(action.Name)||!Allowed(allowed,ct))return new(false,GuestMcp.Denied);
            if(action.Name==GuestPlanner.AudioCheck){
                if(action.Value!=null)return new(false,GuestMcp.Denied);
                string Check(bool capture){if(!Allowed(allowed,ct))return "проверка остановлена";try{using var endpoint=open(capture);return Description(endpoint.Read());}catch(COMException e) when((uint)e.HResult==0x80070490){return "устройство по умолчанию не найдено";}catch{return "состояние не подтверждено";}}
                var playback=Check(false);var recording=Check(true);
                if(!Allowed(allowed,ct))return new(false,"Диагностика остановлена.");
                return new(true,"Устройство вывода: "+playback+". Микрофон (устройство связи по умолчанию): "+recording+". Это проверка настроек, не проверка фактического сигнала. Аудио не записывалось.");
            }
            using var render=open(false);var before=render.Read();var target=Target(action,before.Percent);
            if(target==null||!Allowed(allowed,ct))return new(false,GuestMcp.Denied);
            using var current=open(false);var confirmed=current.Read();
            if(confirmed!=before)return new(false,"Устройство или громкость изменились. Подтвердите новый запрос.");
            if(!Allowed(allowed,ct))return new(false,GuestMcp.Denied);
            if(target.Value!=before.Percent)current.Set(target.Value);
            // Verify observed state, not the HRESULT alone. Do not retry on a switched endpoint.
            using var verification=open(false);var after=verification.Read();
            if(after.Id!=before.Id||Math.Abs(after.Percent-target.Value)>1||after.Muted!=before.Muted)return new(false,"Изменение не подтверждено. Проверьте громкость Windows вручную; повторного изменения не было.");
            return new(true,"Громкость Windows: "+before.Percent+"% → "+after.Percent+"%."+(after.Muted?" Звук остаётся отключённым.":"")+(action.Name==GuestPlanner.VolumeUp&&before.Percent>=80?" Увеличение выше 80% только по явной просьбе с процентом.":""));
        }catch(OperationCanceledException){throw;}catch{return new(false,"Не удалось подтвердить состояние аудиоустройства. Обратитесь к администратору.");}
    }

    [ComImport,Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDeviceEnumerator {
        [PreserveSig] int EnumAudioEndpoints(int flow,uint mask,out IntPtr collection);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow,int role,[MarshalAs(UnmanagedType.Interface)] out IDevice device);
    }
    [ComImport,Guid("D666063F-1587-4E43-81F1-B948E807363F"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevice {
        [PreserveSig] int Activate(ref Guid iid,uint clsctx,IntPtr activation,[MarshalAs(UnmanagedType.IUnknown)] out object result);
        [PreserveSig] int OpenPropertyStore(uint access,out IntPtr store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }
    [ComImport,Guid("5CDF2C82-841E-4546-9722-0CF74078229A"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IVolume {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr callback);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr callback);
        [PreserveSig] int GetChannelCount(out uint channels);
        [PreserveSig] int SetMasterVolumeLevel(float level,ref Guid context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level,ref Guid context);
        [PreserveSig] int GetMasterVolumeLevel(out float level);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel,float level,ref Guid context);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel,float level,ref Guid context);
        [PreserveSig] int GetChannelVolumeLevel(uint channel,out float level);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel,out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute,ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
    static void Check(int hr){if(hr<0)Marshal.ThrowExceptionForHR(hr);}
    static void Release(object? value){if(value!=null&&Marshal.IsComObject(value))Marshal.ReleaseComObject(value);}
    sealed class Endpoint:IEndpoint{
        IDeviceEnumerator? enumerator;IDevice? device;IVolume? volume;string? id;readonly bool capture;
        internal Endpoint(bool capture){
            this.capture=capture;
            try{
                var type=Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"),true)!;
                enumerator=(IDeviceEnumerator)(Activator.CreateInstance(type)??throw new InvalidOperationException("No audio enumerator"));
                // eConsole for output, eCommunications for microphone. Never open a capture stream.
                Check(enumerator.GetDefaultAudioEndpoint(capture?1:0,capture?2:0,out var endpoint));device=endpoint;
                Check(endpoint.GetId(out var endpointId));id=endpointId;
                var iid=typeof(IVolume).GUID;Check(endpoint.Activate(ref iid,23,IntPtr.Zero,out var raw));volume=(IVolume)raw;
            }catch{Dispose();throw;}
        }
        public State Read(){
            var v=volume??throw new ObjectDisposedException(nameof(Endpoint));
            Check(v.GetMasterVolumeLevelScalar(out var scalar));Check(v.GetMute(out var mute));
            if(!float.IsFinite(scalar)||scalar<0||scalar>1||string.IsNullOrEmpty(id))throw new InvalidDataException("Invalid audio endpoint");
            return new(id,(int)Math.Round(scalar*100,MidpointRounding.AwayFromZero),mute);
        }
        public void Set(int percent){
            if(capture||percent is <0 or >100)throw new InvalidOperationException("Only bounded rendering volume is writable");
            var context=Guid.Empty;Check((volume??throw new ObjectDisposedException(nameof(Endpoint))).SetMasterVolumeLevelScalar(percent/100f,ref context));
        }
        public void Dispose(){Release(volume);volume=null;Release(device);device=null;Release(enumerator);enumerator=null;}
    }
    sealed class Fake(Func<State> get,Action<int> set):IEndpoint{
        public State Read()=>get();public void Set(int percent)=>set(percent);public void Dispose(){}
    }
    internal static void SelfTest(){
        void Assert(bool ok){if(!ok)throw new InvalidOperationException("Guest audio contract failed");}
        var up=new GuestAction(GuestPlanner.VolumeUp,null,""),down=new GuestAction(GuestPlanner.VolumeDown,null,""),set=new GuestAction(GuestPlanner.VolumeSet,"35",""),read=new GuestAction(GuestPlanner.AudioCheck,null,"");
        Assert(Target(up,75)==80&&Target(up,95)==95&&Target(down,5)==0&&Target(set,60)==35);
        Assert(Target(set with{Value="101"},60)==null&&Target(set with{Value="-1"},60)==null);
        var state=new State("render",60,true);int writes=0,opens=0;
        IEndpoint Open(bool capture){opens++;return new Fake(()=>capture?new State("mic",40,false):state,n=>{if(capture)throw new Exception("capture write");writes++;state=state with{Percent=n};});}
        Assert(Execute(set,()=>true,Open,CancellationToken.None).Ok&&writes==1&&state.Percent==35&&state.Muted);
        Assert(Execute(read,()=>true,Open,CancellationToken.None).Ok&&writes==1);
        Assert(!Execute(up,()=>false,Open,CancellationToken.None).Ok&&writes==1);
        int checks=0;Assert(!Execute(up,()=>++checks<3,Open,CancellationToken.None).Ok&&writes==1);
        int seq=0;IEndpoint Changed(bool capture)=>new Fake(()=>state with{Id=(++seq==1?"old":"new")},_=>throw new Exception("changed device write"));
        Assert(!Execute(up,()=>true,Changed,CancellationToken.None).Ok);
        IEndpoint Unconfirmed(bool capture)=>new Fake(()=>state,_=>writes++);
        Assert(!Execute(up,()=>true,Unconfirmed,CancellationToken.None).Ok&&writes==2);
        Console.WriteLine("PASS: guest audio bounded output volume, no capture writes, no retry, consent, endpoint changes and readback");
    }
}
