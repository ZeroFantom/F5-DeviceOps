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

    internal record DeviceInfo(string Id,string Name,bool Default);
    static string SafeName(string? name,int index){
        var clean=new string((name??"").Where(c=>!char.IsControl(c)&&!char.IsSurrogate(c)&&char.GetUnicodeCategory(c)!=UnicodeCategory.Format).Take(100).ToArray()).Trim();
        return clean.Length==0?"Устройство "+index:clean;
    }
    static string FormatDevices(DeviceInfo[] devices){
        return devices.Length==0?"нет активных устройств":string.Join("; ",devices.Take(16).Select((d,i)=>SafeName(d.Name,i+1)+(d.Default?" (по умолчанию)":"")));
    }
    static string DeviceName(IDevice device,int index){
        IPropertyStore? store=null;PropVariant value=default;
        try{
            Check(device.OpenPropertyStore(0,out var raw));store=raw;
            var key=new PropertyKey{Format=new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"),Id=14};
            Check(store.GetValue(ref key,out value));
            return SafeName(value.Type==31?Marshal.PtrToStringUni(value.Pointer):null,index);
        }catch{return SafeName(null,index);}finally{PropVariantClear(ref value);Release(store);}
    }
    internal static string HeadsetStatus(){
        var outputs=PeripheralLinks.HeadsetOutputs();
        if(outputs.Count==0)return "Windows не подтверждает подключение наушников. Проверьте выбранный выход.";
        try{
            var active=Devices(false,()=>true,CancellationToken.None,outputs);
            if(active.Any(d=>d.Default&&outputs.Contains(d.Id)))return "Наушники подключены и выбраны в Windows. Звучание каналов проверяется отдельно.";
            if(active.Any(d=>d.Default))return "Наушники подключены. Тестовый тон пойдёт на другой выход Windows.";
        }catch{}
        return "Наушники обнаружены. Проверьте выход Windows перед тестом.";
    }
    static DeviceInfo[] Devices(bool capture,Func<bool> allowed,CancellationToken ct,HashSet<string>? outputs=null){
        IDeviceEnumerator? en=null;IDeviceCollection? list=null;IDevice? def=null;
        try{
            en=(IDeviceEnumerator)(Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"),true)!)??throw new InvalidOperationException());
            string? defaultId=null;
            int hr=en.GetDefaultAudioEndpoint(capture?1:0,capture?2:0,out var endpoint);
            if(hr>=0){def=endpoint;Check(def.GetId(out var id));defaultId=id;}
            else if((uint)hr!=0x80070490)Check(hr);
            Check(en.EnumAudioEndpoints(capture?1:0,1,out var items));list=items;Check(list.GetCount(out uint count));
            var result=new List<DeviceInfo>();
            if(!capture)outputs??=PeripheralLinks.HeadsetOutputs();
            for(uint i=0;i<Math.Min(count,16u);i++){
                if(!Allowed(allowed,ct))throw new OperationCanceledException();
                IDevice? item=null;
                try{
                    Check(list.Item(i,out var current));item=current;Check(item.GetId(out var id));
                    var name=DeviceName(item,(int)i+1);
                    if(outputs?.Contains(id)==true)name=PeripheralLinks.HeadsetLabel+name;
                    result.Add(new(id,name,id==defaultId));
                }finally{Release(item);}
            }
            return result.ToArray();
        }finally{Release(def);Release(list);Release(en);}
    }
    internal static GuestActionResult Inventory(GuestAction action,Func<bool> allowed,CancellationToken ct){
        bool Guard()=>allowed()&&GuestUiAutomation.GuestDesktop()&&!GuestResources.GameRunning();
        try{
            if(action.Name!=GuestPlanner.AudioDevices||action.Value!=null||!Allowed(Guard,ct))return new(false,GuestMcp.Denied);
            var render=Devices(false,Guard,ct);var capture=Devices(true,Guard,ct);
            if(!Allowed(Guard,ct))return new(false,GuestMcp.Denied);
            return new(true,"Вывод: "+FormatDevices(render)+". Запись: "+FormatDevices(capture)+". Показано до 16 активных устройств каждого типа. Устройство не изменено; для выбора попросите открыть вкладку вывода или записи.");
        }catch(OperationCanceledException){throw;}catch{return new(false,"Не удалось получить список аудиоустройств.");}
    }
    internal record MeterReading(bool Muted,int Volume,float? Peak);
    // The meter and the guest command readback must agree at half-percent steps.
    static int Percent(float scalar)=>(int)Math.Round(scalar*100,MidpointRounding.AwayFromZero);
    [ComImport,Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMeter { [PreserveSig]int GetPeakValue(out float peak); }
    // Read endpoint controls and meter only: no capture stream or PCM samples.
    internal static MeterReading? Meter(bool capture,bool readPeak=true){
        IDeviceEnumerator? en=null;IDevice? device=null;IVolume? volume=null;IMeter? meter=null;
        try{
            en=(IDeviceEnumerator)(Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"),true)!)??throw new InvalidOperationException());
            Check(en.GetDefaultAudioEndpoint(capture?1:0,capture?2:0,out var endpoint));device=endpoint;
            var iid=typeof(IVolume).GUID;Check(device.Activate(ref iid,23,IntPtr.Zero,out var raw));volume=(IVolume)raw;
            Check(volume.GetMute(out var mute));Check(volume.GetMasterVolumeLevelScalar(out var scalar));
            if(!float.IsFinite(scalar)||scalar<0||scalar>1)return null;
            float? peak=null;
            if(readPeak)try{iid=typeof(IMeter).GUID;Check(device.Activate(ref iid,23,IntPtr.Zero,out var m));meter=(IMeter)m;Check(meter.GetPeakValue(out var p));if(float.IsFinite(p)&&p>=0&&p<=1)peak=p;}catch{}
            return new(mute,Percent(scalar),peak);
        }catch{return null;}finally{Release(meter);Release(volume);Release(device);Release(en);}
    }
    [StructLayout(LayoutKind.Sequential)]struct PropertyKey{public Guid Format;public uint Id;}
    // PROPVARIANT has a 16-byte union on x64; reserve full native size on both supported architectures.
    [StructLayout(LayoutKind.Explicit,Size=24)]struct PropVariant{[FieldOffset(0)]public ushort Type;[FieldOffset(8)]public IntPtr Pointer;}
    [DllImport("ole32.dll")]static extern int PropVariantClear(ref PropVariant value);
    [ComImport,Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore{
        [PreserveSig]int GetCount(out uint count);
        [PreserveSig]int GetAt(uint index,out PropertyKey key);
        [PreserveSig]int GetValue(ref PropertyKey key,out PropVariant value);
    }
    [ComImport,Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDeviceCollection{
        [PreserveSig]int GetCount(out uint count);
        [PreserveSig]int Item(uint index,[MarshalAs(UnmanagedType.Interface)]out IDevice device);
    }
    [ComImport,Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDeviceEnumerator {
        [PreserveSig] int EnumAudioEndpoints(int flow,uint mask,[MarshalAs(UnmanagedType.Interface)]out IDeviceCollection collection);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow,int role,[MarshalAs(UnmanagedType.Interface)] out IDevice device);
    }
    [ComImport,Guid("D666063F-1587-4E43-81F1-B948E807363F"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevice {
        [PreserveSig] int Activate(ref Guid iid,uint clsctx,IntPtr activation,[MarshalAs(UnmanagedType.IUnknown)] out object result);
        [PreserveSig] int OpenPropertyStore(uint access,[MarshalAs(UnmanagedType.Interface)]out IPropertyStore store);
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
            return new(id,Percent(scalar),mute);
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
        Assert(Percent(0)==0&&Percent(.464f)==46&&Percent(.465f)==47&&Percent(.725f)==73&&Percent(1)==100);
        // mmdeviceapi.h, IID_IMMDeviceCollection. CI machines need no audio hardware.
        Assert(typeof(IDeviceCollection).GUID==new Guid("0bd7a1be-7a1a-44db-8397-cc5392387b5e"));
        GuestAction up=new(GuestPlanner.VolumeUp,null,""),down=new(GuestPlanner.VolumeDown,null,""),set=new(GuestPlanner.VolumeSet,"35",""),read=new(GuestPlanner.AudioCheck,null,"");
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
        Assert(FormatDevices([new("hidden-id","Headphones",true),new("another","Mic\n",false)])=="Headphones (по умолчанию); Mic");
        Assert(!FormatDevices([new("hidden-id","",false)]).Contains("hidden-id")&&FormatDevices([])=="нет активных устройств");
        Console.WriteLine("PASS: guest audio bounded output volume, no capture writes, no retry, consent, endpoint changes, readback and safe device display");
    }
}
