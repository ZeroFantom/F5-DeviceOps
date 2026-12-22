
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
            "rgb-pc"=>await F5.AgentInternal.RgbLocal.Native("msi",()=>Task.Run(()=>Lighting.Msi(hex,permitted,true))),
            "rgb-mouse"=>await F5.AgentInternal.RgbLocal.Native("ghub",()=>Lighting.Mouse(hex,permitted)),
            _=>throw new InvalidOperationException("Неизвестный контроллер")
        };
    }
    static async Task<string> ApplyBoard(string color,Func<bool>? permitted,Func<bool>? allowUi){
        try{return await Task.Run(()=>Lighting.Msi(color,permitted));}
        catch(Lighting.MissingLedMap e) when(allowUi!=null){
            bool Allowed()=>permitted?.Invoke()==true&&allowUi();
            return await F5.AgentInternal.LightingSetup.BoardColor(color,Allowed,e.Message);
        }
    }
    static readonly string Journal=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"F5-DeviceOps","agent","maintenance-jobs");
    /// <summary>Выполняет разрешённую RGB-операцию после сохранения маркера и возвращает прежний результат при повторной доставке.</summary>
    public static async Task<JobResult> Run(Job j,Func<bool>? permitted=null,Func<bool>? cancelRequested=null,Func<bool>? allowMsiUi=null) {
        if((j.Kind is not ("rgb-pc" or "rgb-mouse")&&!MaintenanceJobs.MsiColor(j.Kind)&&!MaintenanceJobs.SignalRgb(j.Kind)) || !MaintenanceJobs.Valid(j.Kind,j.Color)||!Guid.TryParseExact(j.Id,"N",out _))return new("failed","Некорректное задание");
        return await DurableJobJournal.Run(Journal,j.Id,async () =>
        {
            if(cancelRequested?.Invoke()==true)return F5.AgentInternal.AgentJobControl.Cancelled();
            JobResult result;
            try {
                if(permitted?.Invoke()==false)throw new InvalidOperationException("Разрешение RGB отозвано; команда не выполнена.");
                string summary=j.Kind switch {
                    var target when MaintenanceJobs.MsiColor(target)&&j.Origin=="admin-api"&&allowMsiUi!=null=>
                        await F5.AgentInternal.LightingSetup.BoardColor(j.Color!,()=>permitted?.Invoke()==true&&allowMsiUi(),"MSI Center.",target),
                    "rgb-pc"=>await F5.AgentInternal.RgbLocal.Native("msi",()=>ApplyBoard(j.Color!,permitted,allowMsiUi),"MysticLight_SDK_x64.dll",permitted),
                    "rgb-mouse"=>await F5.AgentInternal.RgbLocal.Native("ghub",()=>Lighting.Mouse(j.Color!,permitted),"LogitechLedEnginesWrapper.dll",permitted),
                    "rgb-signal-on"=>await F5.AgentInternal.RgbLocal.Signal("on",0,permitted),
                    "rgb-signal-off"=>await F5.AgentInternal.RgbLocal.Signal("off",0,permitted),
                    "rgb-signal-brightness"=>await F5.AgentInternal.RgbLocal.Signal("brightness",int.Parse(j.Color!,System.Globalization.CultureInfo.InvariantCulture),permitted),
                    _=>throw new InvalidOperationException("Неизвестная операция")
                };
                result=new("completed",summary);
            } catch(Exception e){result=new("failed",e.Message.Length>4000?e.Message[..4000]:e.Message);}
            return result;
        },beforeClaim:()=>cancelRequested?.Invoke()==true?F5.AgentInternal.AgentJobControl.Cancelled():null);
    }
}

static partial class Lighting {
    static readonly string Sdk=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps","sdk");
    static IntPtr logi;
    static readonly SemaphoreSlim MouseGate=new(1,1);
    const int AllLightingCapabilities=7,MouseDeviceType=3;
    static (byte R,byte G,byte B) ParseColor(string hex){if(hex.Length!=7||hex[0]!='#')throw new FormatException("Ожидается #RRGGBB");return (Convert.ToByte(hex.Substring(1,2),16),Convert.ToByte(hex.Substring(3,2),16),Convert.ToByte(hex.Substring(5,2),16));}
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return:MarshalAs(UnmanagedType.I1)] delegate bool LogiInit();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return:MarshalAs(UnmanagedType.I1)] delegate bool LogiTarget(int mask);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return:MarshalAs(UnmanagedType.I1)] delegate bool LogiSet(int type,int zone,int r,int g,int b);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void LogiShutdown();
    static T Export<T>(IntPtr h,string name) where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(h,name));
    internal static string? SdkPath(string file)=>RgbSdkProvisioning.ManualPath(file);
    public static string Status()=>RgbSdkProvisioning.Summary();
    static IntPtr Load(string file){
        var p=SdkPath(file);
        try{return p!=null?NativeLibrary.Load(p,typeof(Lighting).Assembly,DllImportSearchPath.UseDllDirectoryForDependencies|DllImportSearchPath.System32):RgbSdkProvisioning.Load(file);}
        catch(BadImageFormatException){throw new IOException("SDK должен быть x64: "+file);}
        catch(DllNotFoundException){throw new IOException("Не удалось загрузить SDK или его зависимость: "+file+"."+
            (file=="LogitechLedEnginesWrapper.dll"?RgbSdkProvisioning.RuntimeHint("ghub"):""));}
    }
    static void RequirePermission(Func<bool>? permitted){if(permitted?.Invoke()==false)throw new InvalidOperationException("Разрешение RGB отозвано; дальнейшие изменения остановлены.");}
    static int Percentage(byte value)=>(int)Math.Round(value*100.0/255);
    internal static void SdkContractSelfTest(){
        MsiContractSelfTest();
        if(MouseDeviceType!=3||AllLightingCapabilities!=7||Percentage(0)!=0||Percentage(128)!=50||Percentage(255)!=100)
            throw new InvalidOperationException("Logitech RGB channel contract");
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
