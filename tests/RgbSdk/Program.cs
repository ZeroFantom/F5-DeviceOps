using System.Reflection;
using System.Runtime.InteropServices;

// Invoke the shipped binding, including its protected-path loader and result handling.
var lighting=Assembly.Load("F5.Agent").GetType("Lighting",throwOnError:true)!;
var pathFor=lighting.GetMethod("SdkPath",BindingFlags.NonPublic|BindingFlags.Static)!;
foreach(var name in new[]{"MysticLight_SDK_x64.dll","LogitechLedEnginesWrapper.dll"}){
    string expected=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"x64",name));
    if(!string.Equals((string?)pathFor.Invoke(null,[name]),expected,StringComparison.OrdinalIgnoreCase))
        throw new Exception("Test requires isolated fixture SDKs");
}
F5.Shared.RgbSdkProvisioning.SelfTest();
var profiles=F5.Shared.RgbSdkProvisioning.Report();
if(profiles.Length!=2||profiles.Any(x=>x.State!="manual"))
    throw new Exception("Protected local imports must override downloads for both SDKs");
foreach(var profile in profiles)
    if(!(await F5.Shared.RgbSdkProvisioning.Refresh(profile.Key,()=>true,CancellationToken.None)).Contains("приоритет"))
        throw new Exception("Manual x64 DLL unexpectedly replaced");
Func<bool> allowed=()=>true;
var msi=lighting.GetMethod("Msi")!.CreateDelegate<Func<string,Func<bool>,bool,string>>();
var mouse=lighting.GetMethod("Mouse")!;
// Hold the fixture module open to inspect its counters after the binding releases its handle.
var fixture=NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory,"x64","MysticLight_SDK_x64.dll"));
try{
    var writes=Marshal.GetDelegateForFunctionPointer<ZoneWrites>(NativeLibrary.GetExport(fixture,"FixtureZoneWrites"));
    foreach(bool repairOnly in new[]{false,true}){
        var msiResult=msi("#FF8000",allowed,repairOnly);
        if(!msiResult.Contains("для 2 зон")||!msiResult.Contains("MSI_MB[3] JARGB_V2_1")||writes(0)!=(repairOnly?0:1)||writes(1)!=1)
            throw new Exception($"MSI zone selection, correction or readback failed (repairOnly={repairOnly})");
    }
    try{
        msi("#000000",allowed,false);
        throw new Exception("Rejected MSI write reported as success");
    }catch(InvalidOperationException ex) when(ex.Message.Contains("-103")&&ex.Message.Contains("JARGB_V2_1")){}
}finally{NativeLibrary.Free(fixture);}
var logi=await (Task<string>)mouse.Invoke(null,["#FF8000",allowed])!;
if(!logi.Contains("2/3"))throw new Exception("Logitech partial zone acknowledgement");
try{
    await (Task<string>)mouse.Invoke(null,["#000000",allowed])!;
    throw new Exception("Rejected Logitech write reported as success");
}catch(InvalidOperationException e) when(e.Message.Contains("отклонил все зоны")){}
try{
    msi("#FF8000",()=>false,false);
    throw new Exception("Revoked MSI command accepted");
}catch(InvalidOperationException ex) when(ex.Message.Contains("отозвано")){}
Console.WriteLine("PASS: native x64 G HUB and Mystic Light ABI, BSTR arrays, zones, permission and rejection handling");

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
delegate int ZoneWrites(int index);
