using System.Diagnostics;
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
var attempts=Path.Combine(AppContext.BaseDirectory,"msi-attempts.log");
if(args is ["--msi-rgb-worker"]){
    // The test runner is the entry assembly when invoked via dotnet. Forbid a
    // second writer until this worker has exited, even if its SDK call hangs.
    using var marker=File.Open(attempts,FileMode.Append,FileAccess.Write,FileShare.Read);
    marker.WriteByte(1);
    marker.Flush();
    return lighting.GetMethod("MsiWorker",BindingFlags.NonPublic|BindingFlags.Static)!.CreateDelegate<Func<int>>()();
}
if(args.Length!=0)throw new ArgumentException("Unexpected test worker arguments");
F5.Shared.RgbSdkProvisioning.SelfTest();
var profiles=F5.Shared.RgbSdkProvisioning.Report();
if(profiles.Length!=2||profiles.Any(x=>x.State!="manual"))
    throw new Exception("Protected local imports must override downloads for both SDKs");
foreach(var profile in profiles)
    if(!(await F5.Shared.RgbSdkProvisioning.Refresh(profile.Key,()=>true,CancellationToken.None)).Contains("приоритет"))
        throw new Exception("Manual x64 DLL unexpectedly replaced");
Func<bool> allowed=()=>true;
var msi=lighting.GetMethod("Msi")!.CreateDelegate<Func<string,Func<bool>,bool,string>>();
var attempt=lighting.GetMethod("MsiAttempt",BindingFlags.NonPublic|BindingFlags.Static)!
    .CreateDelegate<Func<string,Func<bool>,bool,bool,string>>();
var mouse=lighting.GetMethod("Mouse")!;
// Hold the fixture module open to inspect its counters after the binding releases its handle.
var fixture=NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory,"x64","MysticLight_SDK_x64.dll"));
try{
    var writes=Marshal.GetDelegateForFunctionPointer<ZoneWrites>(NativeLibrary.GetExport(fixture,"FixtureZoneWrites"));
    foreach(bool repairOnly in new[]{false,true}){
        var msiResult=attempt("#FF8000",allowed,repairOnly,false);
        if(!msiResult.Contains("для 2 зон")||!msiResult.Contains("MSI_MB[3] JARGB_V2_1")||writes(0)!=(repairOnly?0:1)||writes(1)!=1)
            throw new Exception($"MSI zone selection, correction or readback failed (repairOnly={repairOnly})");
    }
    var batch=attempt("#1256CE",allowed,false,true);
    if(!batch.Contains("Direct All Sync")||writes(0)!=1||writes(1)!=1)
        throw new Exception("MSI direct BSTR name map or RGB channel arrays failed");
    MustFail(()=>attempt("#FF0000",allowed,false,true),"-103");
    MustFail(()=>attempt("#0000FF",allowed,false,true),"JARGB_V2_1");
}finally{NativeLibrary.Free(fixture);}

static void MustFail(Action call,string reason){
    try{call();}
    catch(InvalidOperationException ex) when(ex.Message.Contains(reason)){return;}
    throw new Exception($"Expected MSI failure containing '{reason}'");
}
void CheckWorkers(int count){
    int actual=File.ReadAllBytes(attempts).Length;
    if(actual!=count)throw new Exception($"Expected {count} MSI workers, saw {actual}");
    File.Delete(attempts);
}
bool NoWorkerStarted(){
    if(!File.Exists(attempts))return true;
    using var log=File.Open(attempts,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
    return log.Length==0;
}
File.Delete(attempts);
foreach(var color in new[]{"#FF8000","#FF00FF"}){
    if(!msi(color,allowed,false).Contains("MSI_MB[3] JARGB_V2_1"))
        throw new Exception("MSI worker lost the successful zone result");
    CheckWorkers(1);
}
MustFail(()=>msi("#1256CE",allowed,false),"-103"); // Direct would accept this color.
CheckWorkers(1);
MustFail(()=>msi("#000000",NoWorkerStarted,false),"отозвано");
CheckWorkers(1);
foreach(var color in new[]{"#000000","#00FF00"}){
    var clock=Stopwatch.StartNew();
    var result=msi(color,allowed,color=="#00FF00");
    clock.Stop();
    if(!result.Contains("Direct All Sync")||clock.ElapsedMilliseconds is <9900 or >=27000)
        throw new Exception($"MSI 10s fallback failed for {color} after {clock.Elapsed}: {result}");
    CheckWorkers(2);
    Console.WriteLine($"PASS: {color} switched to Direct All Sync and verified in {clock.Elapsed.TotalSeconds:F2}s");
}
var stalled=Stopwatch.StartNew();
MustFail(()=>msi("#010101",allowed,false),"Direct All Sync · нет ответа за 10 с");
if(stalled.ElapsedMilliseconds is <19900 or >=27000)
    throw new Exception($"Both MSI calls hung, expected two 10s deadlines, elapsed {stalled.Elapsed}");
CheckWorkers(2);
Console.WriteLine($"PASS: both native calls stopped in {stalled.Elapsed.TotalSeconds:F2}s");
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
Console.WriteLine("PASS: x64 G HUB and Mystic Light ABI, worker timeout, Direct All Sync, readback and revocation");
return 0;

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
delegate int ZoneWrites(int index);
