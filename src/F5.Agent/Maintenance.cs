
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;
using F5.Shared;

// Only fixed, allowlisted operations. No arbitrary commands, paths or URLs from server.
static class Maintenance {
    static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps");
    static readonly string Journal=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"F5-DeviceOps","agent","maintenance-jobs");
    public static async Task<JobResult> Run(Job j) {
        if((j.Kind is not ("rgb-pc" or "rgb-mouse")&&!MaintenanceJobs.SignalRgb(j.Kind)) || !MaintenanceJobs.Valid(j.Kind,j.Color)||!Guid.TryParseExact(j.Id,"N",out _))return new("failed","Некорректное задание");
        try {
            Directory.CreateDirectory(Journal);var file=Path.Combine(Journal,j.Id+".json");
            // Fail closed after interrupted execution; never repeat a driver installation automatically.
            if(File.Exists(file))return JsonSerializer.Deserialize<JobResult>(File.ReadAllText(file))??new("failed","Прерванное задание; проверьте ПК вручную.");
            File.WriteAllText(file,JsonSerializer.Serialize(new JobResult("failed","Предыдущее выполнение прервано; проверьте ПК вручную.")));
            JobResult result;
            try {
                string summary=j.Kind switch {
                    "rgb-pc"=>await F5.AgentInternal.RgbLocal.Native("msi",()=>Task.FromResult(Lighting.Msi(j.Color!))), "rgb-mouse"=>await F5.AgentInternal.RgbLocal.Native("ghub",()=>Lighting.Mouse(j.Color!)),
                    "rgb-signal-on"=>await F5.AgentInternal.RgbLocal.Signal("on",0),
                    "rgb-signal-off"=>await F5.AgentInternal.RgbLocal.Signal("off",0),
                    "rgb-signal-brightness"=>await F5.AgentInternal.RgbLocal.Signal("brightness",int.Parse(j.Color!,System.Globalization.CultureInfo.InvariantCulture)),
                    _=>throw new InvalidOperationException("Неизвестная операция")
                };
                result=new("completed",summary);
            } catch(Exception e){result=new("failed",e.Message.Length>4000?e.Message[..4000]:e.Message);}
            File.WriteAllText(file+".tmp",JsonSerializer.Serialize(result));File.Move(file+".tmp",file,true);return result;
        }catch(Exception e){return new("failed",e.Message);}
    }
}

static class Lighting {
    static readonly string Sdk=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps","sdk");
    static IntPtr logi;
    static (byte R,byte G,byte B) ParseColor(string hex){if(hex.Length!=7||hex[0]!='#')throw new FormatException("Ожидается #RRGGBB");return (Convert.ToByte(hex.Substring(1,2),16),Convert.ToByte(hex.Substring(3,2),16),Convert.ToByte(hex.Substring(5,2),16));}
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int MsiInit();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int MsiDevices([MarshalAs(UnmanagedType.SafeArray,SafeArraySubType=VarEnum.VT_BSTR)]out string[] types,[MarshalAs(UnmanagedType.SafeArray,SafeArraySubType=VarEnum.VT_I4)]out int[] counts);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int MsiSet([MarshalAs(UnmanagedType.BStr)]string type,uint index,uint r,uint g,uint b);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return:MarshalAs(UnmanagedType.I1)] delegate bool LogiInit();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return:MarshalAs(UnmanagedType.I1)] delegate bool LogiSet(int type,int zone,int r,int g,int b);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void LogiShutdown();
    static T Export<T>(IntPtr h,string name) where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(h,name));
    static IntPtr Load(string file){var p=Path.Combine(Sdk,file);if(!File.Exists(p))throw new FileNotFoundException("Установите официальный x64 SDK: "+p);return NativeLibrary.Load(p);}
    static void Check(int code,string stage){if(code!=0)throw new InvalidOperationException($"Mystic Light: {stage}, код {code}");}
    public static string Msi(string hex){
        var c=ParseColor(hex);var h=Load("MysticLight_SDK_x64.dll");bool initialized=false;
        try{Check(Export<MsiInit>(h,"MLAPI_Initialize")(),"инициализация");initialized=true;Check(Export<MsiDevices>(h,"MLAPI_GetDeviceInfo")(out var types,out var counts),"список устройств");
            if(types==null||counts==null||types.Length!=counts.Length)throw new InvalidOperationException("Некорректный ответ SDK");
            // Only motherboard-connected and internal components, never Logitech mouse/keyboard.
            var allow=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"MB","Motherboard","DRAM","VGA","GPU","FAN","LEDSTRIP"};
            var config=Path.Combine(Sdk,"msi-targets.txt");if(File.Exists(config))allow=new HashSet<string>(File.ReadAllLines(config).Select(x=>x.Trim()).Where(x=>x.Length>0&&!x.StartsWith('#')),StringComparer.OrdinalIgnoreCase);
            var set=Export<MsiSet>(h,"MLAPI_SetLedColor");int ok=0;var errors=new List<string>();for(int i=0;i<types.Length;i++){if(!allow.Contains(types[i]))continue;for(uint k=0;k<Math.Clamp(counts[i],0,128);k++){var rc=set(types[i],k,c.R,c.G,c.B);if(rc==0)ok++;else errors.Add($"{types[i]}:{k}={rc}");}}
            if(ok==0||errors.Count>0)throw new InvalidOperationException($"Mystic Light: принято {ok}; типы: {string.Join(", ",types)}; ошибки: {string.Join(", ",errors.Take(20))}. Уточните совместимость и msi-targets.txt.");return $"Mystic Light SDK принял цвет {hex} для {ok} зон ПК. Проверьте визуально; текущий эффект может менять цвет.";
        }finally{try{if(initialized)Export<MsiInit>(h,"MLAPI_Release")();}finally{NativeLibrary.Free(h);}}
    }
    public static async Task<string> Mouse(string hex){
        var c=ParseColor(hex);if(logi==IntPtr.Zero){var h=Load("LogitechLedEnginesWrapper.dll");try{if(!Export<LogiInit>(h,"LogiLedInit")())throw new InvalidOperationException("G HUB LED SDK: инициализация не удалась. Разрешите управление подсветкой приложениями в G HUB.");logi=h;await Task.Delay(1500);}catch{NativeLibrary.Free(h);logi=IntPtr.Zero;throw;}}
        var set=Export<LogiSet>(logi,"LogiLedSetLightingForTargetZone");int P(byte v)=>(int)Math.Round(v*100.0/255);int ok=0;for(int z=0;z<3;z++)if(set(3,z,P(c.R),P(c.G),P(c.B)))ok++;
        if(ok==0){ReleaseMouse();throw new InvalidOperationException("G HUB LED SDK отклонил все зоны мыши. Проверьте G HUB, устройство и разрешения SDK.");}return $"G HUB SDK принял {hex} для {ok} вызовов зон мыши; визуальная проверка обязательна. SDK-сессия сохраняется до выхода из агента.";
    }
    public static void ReleaseMouse(){if(logi==IntPtr.Zero)return;try{Export<LogiShutdown>(logi,"LogiLedShutdown")();}finally{NativeLibrary.Free(logi);logi=IntPtr.Zero;}}
}
