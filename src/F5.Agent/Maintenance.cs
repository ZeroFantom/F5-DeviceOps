
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;
using F5.Shared;

// Only fixed, allowlisted operations. No arbitrary commands, paths or URLs from server.
static class Maintenance {
    static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps");
    internal static async Task<string> Restore(string kind,string hex,Func<bool> permitted){
        if(!MaintenanceJobs.Valid(kind,hex)||!permitted())throw new InvalidOperationException("Нет разрешения RGB.");
        return kind switch{
            "rgb-pc"=>await F5.AgentInternal.RgbLocal.Native("msi",()=>Task.FromResult(Lighting.Msi(hex,permitted,true))),
            "rgb-mouse"=>await F5.AgentInternal.RgbLocal.Native("ghub",()=>Lighting.Mouse(hex,permitted)),
            _=>throw new InvalidOperationException("Неизвестный контроллер")
        };
    }
    static readonly string Journal=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"F5-DeviceOps","agent","maintenance-jobs");
    /// <summary>Выполняет разрешённую RGB-операцию после сохранения маркера и возвращает прежний результат при повторной доставке.</summary>
    public static async Task<JobResult> Run(Job j,Func<bool>? permitted=null) {
        if((j.Kind is not ("rgb-pc" or "rgb-mouse")&&!MaintenanceJobs.SignalRgb(j.Kind)) || !MaintenanceJobs.Valid(j.Kind,j.Color)||!Guid.TryParseExact(j.Id,"N",out _))return new("failed","Некорректное задание");
        return await DurableJobJournal.Run(Journal,j.Id,async () =>
        {
            JobResult result;
            try {
                if(permitted?.Invoke()==false)throw new InvalidOperationException("Разрешение RGB отозвано; команда не выполнена.");
                string summary=j.Kind switch {
                    "rgb-pc"=>await F5.AgentInternal.RgbLocal.Native("msi",async()=>{await F5.AgentInternal.RgbSdkProvisioning.Ensure("MysticLight_SDK_x64.dll",permitted);return Lighting.Msi(j.Color!,permitted);}), "rgb-mouse"=>await F5.AgentInternal.RgbLocal.Native("ghub",async()=>{await F5.AgentInternal.RgbSdkProvisioning.Ensure("LogitechLedEnginesWrapper.dll",permitted);return await Lighting.Mouse(j.Color!,permitted);}),
                    "rgb-signal-on"=>await F5.AgentInternal.RgbLocal.Signal("on",0,permitted),
                    "rgb-signal-off"=>await F5.AgentInternal.RgbLocal.Signal("off",0,permitted),
                    "rgb-signal-brightness"=>await F5.AgentInternal.RgbLocal.Signal("brightness",int.Parse(j.Color!,System.Globalization.CultureInfo.InvariantCulture),permitted),
                    _=>throw new InvalidOperationException("Неизвестная операция")
                };
                result=new("completed",summary);
            } catch(Exception e){result=new("failed",e.Message.Length>4000?e.Message[..4000]:e.Message);}
            return result;
        });
    }
}

static class Lighting {
    static readonly string Sdk=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps","sdk");
    static IntPtr logi;
    static readonly SemaphoreSlim MouseGate=new(1,1);
    const int AllLightingCapabilities=7,MouseDeviceType=3;
    static (byte R,byte G,byte B) ParseColor(string hex){if(hex.Length!=7||hex[0]!='#')throw new FormatException("Ожидается #RRGGBB");return (Convert.ToByte(hex.Substring(1,2),16),Convert.ToByte(hex.Substring(3,2),16),Convert.ToByte(hex.Substring(5,2),16));}
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int MsiInit();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int MsiDevices([MarshalAs(UnmanagedType.SafeArray,SafeArraySubType=VarEnum.VT_BSTR)]out string[] types,[MarshalAs(UnmanagedType.SafeArray,SafeArraySubType=VarEnum.VT_BSTR)]out string[] counts);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int MsiSet([MarshalAs(UnmanagedType.BStr)]string type,uint index,uint r,uint g,uint b);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int MsiGet([MarshalAs(UnmanagedType.BStr)]string type,uint index,out uint r,out uint g,out uint b);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return:MarshalAs(UnmanagedType.I1)] delegate bool LogiInit();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return:MarshalAs(UnmanagedType.I1)] delegate bool LogiTarget(int mask);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return:MarshalAs(UnmanagedType.I1)] delegate bool LogiSet(int type,int zone,int r,int g,int b);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void LogiShutdown();
    static T Export<T>(IntPtr h,string name) where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(h,name));
    static string? SdkPath(string file){
        // Only protected Program Files locations; never PATH, CWD, Downloads or network shares.
        var candidates=new[]{Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-RgbSdk",file),Path.Combine(Sdk,file),Path.Combine(AppContext.BaseDirectory,"x64",file),
            Path.Combine(AppContext.BaseDirectory,"x64",file=="MysticLight_SDK_x64.dll"?"MysticLight_SDK.dll":file)};
        var programFiles=Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles))+Path.DirectorySeparatorChar;
        foreach(var candidate in candidates){
            var p=Path.GetFullPath(candidate);if(!p.StartsWith(programFiles,StringComparison.OrdinalIgnoreCase)||!File.Exists(p))continue;
            bool safe=true;for(var current=p;current.Length>=programFiles.Length;current=Path.GetDirectoryName(current)??""){
                try{if((File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0){safe=false;break;}}catch{safe=false;break;}
            }
            if(safe)return p;
        }
        return null;
    }
    internal static bool Installed(string name)=>SdkPath(name)!=null;
    static bool Available(string name)=>Installed(name)||F5.AgentInternal.RgbSdkProvisioning.Available(name);
    public static string Status()=> "Logitech LED SDK: "+(Available("LogitechLedEnginesWrapper.dll")?"DLL найдена":"будет загружена при использовании")+" · Mystic Light SDK: "+(Available("MysticLight_SDK_x64.dll")?"DLL найдена":"будет загружена при использовании");
    static IntPtr Load(string file){
        var p=SdkPath(file);
        try{return p!=null?NativeLibrary.Load(p,typeof(Lighting).Assembly,DllImportSearchPath.UseDllDirectoryForDependencies|DllImportSearchPath.System32):F5.AgentInternal.RgbSdkProvisioning.Load(file);}
        catch(BadImageFormatException){throw new IOException("SDK должен быть x64: "+file);}
        catch(DllNotFoundException){throw new IOException("Не удалось загрузить SDK или его зависимость: "+file);}
    }
    static void RequirePermission(Func<bool>? permitted){if(permitted?.Invoke()==false)throw new InvalidOperationException("Разрешение RGB отозвано; дальнейшие изменения остановлены.");}
    static void Check(int code,string stage){if(code!=0)throw new InvalidOperationException($"Mystic Light: {stage}, код {code}");}
    // Mystic Light SDK 1.0.0.08 returns BOTH arrays as SAFEARRAY(BSTR).
    static int ZoneCount(string text){
        if(!int.TryParse(text,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var n)||n is <0 or >128)
            throw new InvalidDataException("Mystic Light: некорректное число зон.");
        return n;
    }
    static int Percentage(byte value)=>(int)Math.Round(value*100.0/255);
    internal static void SdkContractSelfTest(){
        var countParameter=typeof(MsiDevices).GetMethod("Invoke")!.GetParameters()[1];
        if(countParameter.ParameterType!=typeof(string[]).MakeByRefType()||ZoneCount("12")!=12||ZoneCount("0")!=0)
            throw new InvalidOperationException("Mystic Light LED count contract");
        foreach(var invalid in new[]{"","-1","129","1,5"}){
            try{ZoneCount(invalid);}catch(InvalidDataException){continue;}
            throw new InvalidOperationException("Invalid LED count accepted");
        }
        if(MouseDeviceType!=3||AllLightingCapabilities!=7||Percentage(0)!=0||Percentage(128)!=50||Percentage(255)!=100)
            throw new InvalidOperationException("Logitech RGB channel contract");
    }
    public static string Msi(string hex,Func<bool>? permitted=null,bool repairOnly=false){
        RequirePermission(permitted);var c=ParseColor(hex);var h=Load("MysticLight_SDK_x64.dll");bool initialized=false;
        try{Check(Export<MsiInit>(h,"MLAPI_Initialize")(),"инициализация");initialized=true;Check(Export<MsiDevices>(h,"MLAPI_GetDeviceInfo")(out var types,out var counts),"список устройств");
            if(types==null||counts==null||types.Length!=counts.Length)throw new InvalidOperationException("Некорректный ответ SDK");
            // Only motherboard-connected and internal components, never Logitech mouse/keyboard.
            var allow=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"MB","Motherboard","DRAM","VGA","GPU","FAN","LEDSTRIP"};
            var config=Path.Combine(Sdk,"msi-targets.txt");if(File.Exists(config))allow=new HashSet<string>(File.ReadAllLines(config).Select(x=>x.Trim()).Where(x=>x.Length>0&&!x.StartsWith('#')),StringComparer.OrdinalIgnoreCase);
            var zoneCounts=counts.Select(ZoneCount).ToArray();
            var set=Export<MsiSet>(h,"MLAPI_SetLedColor");var get=Export<MsiGet>(h,"MLAPI_GetLedColor");int ok=0;var errors=new List<string>();for(int i=0;i<types.Length;i++){if(!allow.Contains(types[i]))continue;for(uint k=0;k<zoneCounts[i];k++){RequirePermission(permitted);
                if(repairOnly&&get(types[i],k,out var red,out var green,out var blue)==0&&red==c.R&&green==c.G&&blue==c.B){ok++;continue;}
                RequirePermission(permitted);var rc=set(types[i],k,c.R,c.G,c.B);if(rc!=0){errors.Add($"{types[i]}:{k}: запись={rc}");continue;}bool verified=false;for(int retry=0;retry<3;retry++){RequirePermission(permitted);if(get(types[i],k,out var r,out var g,out var b)==0&&r==c.R&&g==c.G&&b==c.B){verified=true;break;}Thread.Sleep(100);}if(verified)ok++;else errors.Add($"{types[i]}:{k}: цвет не подтверждён чтением");}}
            if(ok==0||errors.Count>0)throw new InvalidOperationException($"Mystic Light: принято {ok}; типы: {string.Join(", ",types)}; ошибки: {string.Join(", ",errors.Take(20))}. Уточните совместимость и msi-targets.txt.");return $"Mystic Light SDK подтвердил чтением цвет {hex} для {ok} зон ПК. Проверьте визуально; текущий эффект может менять цвет.";
        }finally{try{if(initialized&&NativeLibrary.TryGetExport(h,"MLAPI_Release",out var release))Marshal.GetDelegateForFunctionPointer<MsiInit>(release)();}finally{NativeLibrary.Free(h);}}
    }
    public static async Task<string> Mouse(string hex,Func<bool>? permitted=null){
        var c=ParseColor(hex);
        await MouseGate.WaitAsync();
        try{
            RequirePermission(permitted);
            if(logi==IntPtr.Zero){
                var h=Load("LogitechLedEnginesWrapper.dll");
                try{
                    if(!Export<LogiInit>(h,"LogiLedInit")())throw new InvalidOperationException("G HUB LED SDK: инициализация не удалась. Разрешите управление подсветкой приложениями в G HUB.");
                    logi=h;await Task.Delay(1500);
                }catch{NativeLibrary.Free(h);logi=IntPtr.Zero;throw;}
            }
            RequirePermission(permitted);
            if(!Export<LogiTarget>(logi,"LogiLedSetTargetDevice")(AllLightingCapabilities))throw new InvalidOperationException("G HUB LED SDK: выбор возможностей подсветки отклонён.");
            var set=Export<LogiSet>(logi,"LogiLedSetLightingForTargetZone");
            int ok=0;for(int z=0;z<3;z++){RequirePermission(permitted);if(set(MouseDeviceType,z,Percentage(c.R),Percentage(c.G),Percentage(c.B)))ok++;}
            if(ok==0)throw new InvalidOperationException("G HUB LED SDK отклонил все зоны мыши. Проверьте G HUB, устройство и разрешения SDK.");
            return $"G HUB SDK принял {hex}: {ok}/3 вызовов зон мыши. Неподдерживаемые зоны могут быть отклонены; физическое изменение цвета не подтверждается этим API.";
        }catch{ReleaseMouseCore();throw;}finally{MouseGate.Release();}
    }
    static void ReleaseMouseCore(){if(logi==IntPtr.Zero)return;try{Export<LogiShutdown>(logi,"LogiLedShutdown")();}finally{NativeLibrary.Free(logi);logi=IntPtr.Zero;}}
    public static void ReleaseMouse(){if(!MouseGate.Wait(0))return;try{ReleaseMouseCore();}finally{MouseGate.Release();}}
}
