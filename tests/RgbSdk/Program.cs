using System.Reflection;

// Invoke the shipped binding, including its protected-path loader and result handling.
var lighting=Assembly.Load("F5.Agent").GetType("Lighting",throwOnError:true)!;
var pathFor=lighting.GetMethod("SdkPath",BindingFlags.NonPublic|BindingFlags.Static)!;
foreach(var name in new[]{"MysticLight_SDK_x64.dll","LogitechLedEnginesWrapper.dll"}){
    string expected=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"x64",name));
    if(!string.Equals((string?)pathFor.Invoke(null,[name]),expected,StringComparison.OrdinalIgnoreCase))
        throw new Exception("Test requires isolated fixture SDKs");
}
Func<bool> allowed=()=>true;
var msi=lighting.GetMethod("Msi")!;
var mouse=lighting.GetMethod("Mouse")!;
var msiResult=(string)msi.Invoke(null,["#FF8000",allowed])!;
if(!msiResult.Contains("для 2 зон"))throw new Exception("MSI enumeration, target exclusion, write or readback");
var logi=await (Task<string>)mouse.Invoke(null,["#FF8000",allowed])!;
if(!logi.Contains("2/3"))throw new Exception("Logitech partial zone acknowledgement");
try{
    await (Task<string>)mouse.Invoke(null,["#000000",allowed])!;
    throw new Exception("Rejected Logitech write reported as success");
}catch(InvalidOperationException e) when(e.Message.Contains("отклонил все зоны")){}
try{
    msi.Invoke(null,["#FF8000",(Func<bool>)(()=>false)]);
    throw new Exception("Revoked MSI command accepted");
}catch(TargetInvocationException ex) when(ex.InnerException is InvalidOperationException){}
Console.WriteLine("PASS: native x64 G HUB and Mystic Light ABI, BSTR arrays, zones, permission and rejection handling");
