using CommandId = F5.Shared.DeviceOpsDefaults.Commands;

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;
using F5.Shared;
using F5.AgentInternal;

// Only fixed, allowlisted operations. No arbitrary commands, paths or URLs from server.
static class Maintenance {
    static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps");
    internal static async Task<string> Restore(string kind,string hex,Func<bool> permitted){
        if(!MaintenanceJobs.Valid(kind,hex)||!permitted())throw new InvalidOperationException("Нет разрешения RGB.");
        return kind switch{
            CommandId.RgbMouse=>await Lighting.ApplyMouse(hex,permitted,restoring:true,allowSettingsUi:permitted),
            _=>throw new InvalidOperationException("Неизвестный контроллер")
        };
    }
    static readonly string Journal=Path.Combine(AgentDefaults.Files.UserFolder,AgentDefaults.Files.MaintenanceJobs);
    /// <summary>Выполняет разрешённую RGB-операцию после сохранения маркера и возвращает прежний результат при повторной доставке.</summary>
    public static async Task<JobResult> Run(Job j,Func<bool>? permitted=null,Func<bool>? cancelRequested=null,Func<bool>? allowMsiUi=null,CancellationToken ct=default,KeyboardProfile? keyboard=null) {
        if(KeyboardLighting.Command(j.Kind))return await KeyboardLighting.Run(j,Journal,permitted,cancelRequested,ct,keyboard);
        if((j.Kind is not (CommandId.RgbPc or CommandId.RgbMouse)&&!OpenRgbMachine.ColorJob(j.Kind)&&!MaintenanceJobs.MsiColor(j.Kind)&&!MaintenanceJobs.SignalRgb(j.Kind)) || !MaintenanceJobs.Valid(j.Kind,j.Color)||!Guid.TryParseExact(j.Id,"N",out _))return new("failed","Некорректное задание");
        return await DurableJobJournal.Run(Journal,j.Id,async () =>
        {
            if(cancelRequested?.Invoke()==true)return F5.AgentInternal.AgentJobControl.Cancelled();
            JobResult result;
            try {
                if(permitted?.Invoke()==false)throw new InvalidOperationException("Разрешение RGB отозвано; команда не выполнена.");
                string summary=j.Kind switch {
                    var target when (MaintenanceJobs.MsiColor(target)||target==CommandId.RgbPc||OpenRgbMachine.ColorJob(target))&&allowMsiUi!=null=>
                        await PcLighting.Apply(target,j.Color!,()=>permitted?.Invoke()==true&&allowMsiUi(),ct,jobId:j.Id),
                    CommandId.RgbPc=>throw new InvalidOperationException("Для MSI Center нужен свободный рабочий стол."),
                    CommandId.RgbMouse=>await Lighting.ApplyMouse(j.Color!,permitted,ct:ct,allowSettingsUi:allowMsiUi,jobId:j.Id),
                    CommandId.RgbSignalOn=>await F5.AgentInternal.RgbLocal.Signal("on",0,permitted),
                    CommandId.RgbSignalOff=>await F5.AgentInternal.RgbLocal.Signal("off",0,permitted),
                    CommandId.RgbSignalBrightness=>await F5.AgentInternal.RgbLocal.Signal("brightness",int.Parse(j.Color!,System.Globalization.CultureInfo.InvariantCulture),permitted),
                    _=>throw new InvalidOperationException("Неизвестная операция")
                };
                result=new("completed",summary);
            } catch(OperationCanceledException) when(cancelRequested?.Invoke()==true){
                return AgentJobControl.Cancelled("Команда подсветки отменена. Дальнейшие попытки остановлены.");
            } catch(Exception e){result=new("failed",e.Message.Length>4000?e.Message[..4000]:e.Message);}
            return result;
        },beforeClaim:()=>cancelRequested?.Invoke()==true?F5.AgentInternal.AgentJobControl.Cancelled():null);
    }
}

static partial class Lighting {
    static readonly string Sdk=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps","sdk");
    static IntPtr logi;
    static volatile PeripheralLight? acceptedMouse;
    // The SDK acknowledges individual writes. It exposes no readback of the mouse LEDs.
    internal static PeripheralLight? AcceptedMouse => acceptedMouse;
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
    static void RequirePermission(Func<bool>? permitted){if(permitted?.Invoke()==false)throw new OperationCanceledException("Разрешение RGB отозвано. Дальнейшие изменения остановлены.");}
    static int Percentage(byte value)=>(int)Math.Round(value*100.0/255);
    internal static void SdkContractSelfTest(){
        GHubMouse.SelfTest().GetAwaiter().GetResult();
        KeyboardLighting.SelfTest();
        if(MsiCategory("MSI_MB")!="MB"||MsiCategory("MSI_DRAM")!="DRAM")throw new Exception("MSI zone aliases");
        if(MouseDeviceType!=3||AllLightingCapabilities!=7||Percentage(0)!=0||Percentage(128)!=50||Percentage(255)!=100)
            throw new InvalidOperationException("Logitech RGB channel contract");
    }
    internal static async Task<string> ApplyMouse(string hex,Func<bool>? permitted,bool restoring=false,CancellationToken ct=default,Func<bool>? allowSettingsUi=null,bool guest=false,string? jobId=null){
        await MouseGate.WaitAsync(ct);
        try{
            return await RgbLocal.Native("ghub",()=>GHubMouse.Apply(hex,permitted,restoring,ct,allowSettingsUi,jobId),
                restoring?null:"LogitechLedEnginesWrapper.dll",permitted,ct,guest:guest);
        }finally{MouseGate.Release();}
    }
    // A single SDK session attempt. The caller holds MouseGate across startup and retries.
    public static async Task<string> Mouse(string hex,Func<bool>? permitted=null){
        var c=ParseColor(hex);
        try{
            RequirePermission(permitted);
            if(logi==IntPtr.Zero){
                var h=Load("LogitechLedEnginesWrapper.dll");
                try{
                    if(!Export<LogiInit>(h,"LogiLedInit")())throw new GHubMouse.NotReady("G HUB LED SDK не установил соединение. Проверьте разрешение игровой подсветки в G HUB.");
                    logi=h;await Task.Delay(1500);
                }catch{NativeLibrary.Free(h);logi=IntPtr.Zero;throw;}
            }
            RequirePermission(permitted);
            var target=Export<LogiTarget>(logi,"LogiLedSetTargetDevice");
            for(int poll=0;!target(AllLightingCapabilities);poll++){
                if(poll>=8)throw new GHubMouse.NotReady("G HUB LED SDK не подтвердил готовность управления подсветкой.");
                await Task.Delay(500);
                RequirePermission(permitted);
            }
            var set=Export<LogiSet>(logi,"LogiLedSetLightingForTargetZone");
            int ok=0;for(int z=0;z<3;z++){RequirePermission(permitted);if(set(MouseDeviceType,z,Percentage(c.R),Percentage(c.G),Percentage(c.B)))ok++;}
            if(ok==0)throw new GHubMouse.NotReady("G HUB LED SDK отклонил все зоны мыши. Проверьте G HUB, устройство и разрешения SDK.");
            acceptedMouse=new("ghub",hex.ToUpperInvariant(),DateTimeOffset.UtcNow,ok);
            return $"G HUB SDK принял {hex} для {ok}/3 зон мыши. API не подтверждает фактическое изменение цвета.";
        }catch{ResetMouseSession();throw;}
    }
    internal static void ResetMouseSession(){
        acceptedMouse=null;
        if(logi==IntPtr.Zero)return;
        try{Export<LogiShutdown>(logi,"LogiLedShutdown")();}
        finally{NativeLibrary.Free(logi);logi=IntPtr.Zero;}
    }
    public static void ReleaseMouse(){if(!MouseGate.Wait(0))return;try{ResetMouseSession();}finally{MouseGate.Release();}}
}
