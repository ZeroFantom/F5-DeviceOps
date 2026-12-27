using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

// Invoke the shipped binding, including its protected-path loader and result handling.
var lighting=Assembly.Load("F5.Agent").GetType("Lighting",throwOnError:true)!;
var pathFor=lighting.GetMethod("SdkPath",BindingFlags.NonPublic|BindingFlags.Static)!;
foreach(var name in new[]{"LogitechLedEnginesWrapper.dll"}){
    string expected=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"x64",name));
    if(!string.Equals((string?)pathFor.Invoke(null,[name]),expected,StringComparison.OrdinalIgnoreCase))
        throw new Exception("Test requires isolated fixture SDKs");
}
if(args.Length!=0)throw new ArgumentException("Unexpected test worker arguments");
F5.Shared.RgbSdkProvisioning.SelfTest();
var profiles=F5.Shared.RgbSdkProvisioning.Report();
if(profiles.Length!=1||profiles.Any(x=>x.State!="manual"))
    throw new Exception("Protected local imports must override downloads for Logitech LED");
foreach(var profile in profiles)
    if(!(await F5.Shared.RgbSdkProvisioning.Refresh(profile.Key,()=>true,CancellationToken.None)).Contains("приоритет"))
        throw new Exception("Manual x64 DLL unexpectedly replaced");
Func<bool> allowed=()=>true;
if(lighting.GetMethod("Msi")!=null||profiles[0].Key!="ghub")throw new Exception("Unexpected MSI SDK");
foreach(var zone in new[]{"rgb-msi-board","rgb-msi-dram","rgb-msi-both"})
    if(!F5.Shared.MaintenanceJobs.Valid(zone,"#00A0FF")||F5.Shared.MaintenanceJobs.Valid(zone,"invalid"))
        throw new Exception("MSI Center colour contract");
var mouse=lighting.GetMethod("Mouse")!;
var logi=await (Task<string>)mouse.Invoke(null,["#FF8000",allowed])!;
if(!logi.Contains("2/3"))throw new Exception("Logitech partial zone acknowledgement");
var accepted=lighting.GetProperty("AcceptedMouse",BindingFlags.NonPublic|BindingFlags.Static)!;
if(accepted.GetValue(null) is not F5.Shared.PeripheralLight { Source:"ghub",Color:"#FF8000",Zones:2,AcceptedAt:not null })
    throw new Exception("Missing Logitech SDK acknowledgement");
try{
    await (Task<string>)mouse.Invoke(null,["#000000",allowed])!;
    throw new Exception("Rejected Logitech write reported as success");
}catch(InvalidOperationException e) when(e.Message.Contains("отклонил все зоны")){}
if(accepted.GetValue(null)!=null)throw new Exception("Stale colour after rejected Logitech write");
Console.WriteLine("PASS: G HUB x64 binding and MSI Center zones without native MSI SDK");
return 0;
