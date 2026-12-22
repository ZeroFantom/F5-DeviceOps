# Windows PowerShell 5.1 x64. No installation or downloads.
[CmdletBinding()]
param([switch]$Apply,[switch]$SelfTest)
$ErrorActionPreference='Stop'
$source=@'
using System;
using System.Runtime.InteropServices;
using System.Linq;
public static class F5MsiZoneProbe {
 const string D=@"DLL_PATH";
 [DllImport(D, CallingConvention=CallingConvention.Cdecl)] static extern int MLAPI_Initialize();
 [DllImport(D, CallingConvention=CallingConvention.Cdecl)] static extern int MLAPI_Release();
 [DllImport(D, CallingConvention=CallingConvention.Cdecl)] static extern int MLAPI_GetDeviceInfo(ARRAY out string[] devices,ARRAY out string[] counts);
 [DllImport(D, CallingConvention=CallingConvention.Cdecl)] static extern int MLAPI_GetLedName(STR string device,ARRAY out string[] names);
 [DllImport(D, CallingConvention=CallingConvention.Cdecl)] static extern int MLAPI_GetLedInfo(STR string device,uint index,STR out string name,ARRAY out string[] styles);
 [DllImport(D, CallingConvention=CallingConvention.Cdecl)] static extern int MLAPI_GetLedColor(STR string device,uint index,out uint r,out uint g,out uint b);
 [DllImport(D, CallingConvention=CallingConvention.Cdecl)] static extern int MLAPI_SetLedStyle(STR string device,uint index,STR string style);
 [DllImport(D, CallingConvention=CallingConvention.Cdecl)] static extern int MLAPI_SetLedColorsSync(STR string device,ARRAY ref string[] names,int[] r,int[] g,int[] b);
 [DllImport(D, CallingConvention=CallingConvention.Cdecl)] static extern int MLAPI_SetLedColor(STR string device,uint index,uint r,uint g,uint b);
 static void Read(uint i) {
   uint r,g,b; int rc=MLAPI_GetLedColor("MSI_MB",i,out r,out g,out b);
   Console.WriteLine("Read[{0}] rc={1} #{2:X2}{3:X2}{4:X2}",i,rc,r,g,b);
 }
 public static void Run(bool apply) {
   Console.WriteLine("Initializing SDK");
   int rc=MLAPI_Initialize();Console.WriteLine("Init rc="+rc); if(rc!=0)return;
   try {
     string[] devices,counts,names;
     rc=MLAPI_GetDeviceInfo(out devices,out counts);
     Console.WriteLine("Devices rc="+rc); if(rc!=0||devices==null||counts==null)return;
     int k=Array.IndexOf(devices,"MSI_MB");
     if(k<0||k>=counts.Length){Console.WriteLine("MSI_MB missing");return;}
     Console.WriteLine("Board count="+counts[k]);
     rc=MLAPI_GetLedName("MSI_MB",out names);
     Console.WriteLine("Names rc={0} length={1}",rc,names==null?0:names.Length);
     bool valid=rc==0&&names!=null&&names.Length>0&&names.Length<=65536;
     if(valid) {
       Console.WriteLine("Sample: "+String.Join(" | ",names.Take(8)));
       foreach(string n in names){
         uint area;
         if(String.IsNullOrWhiteSpace(n)||!UInt32.TryParse(n.Split(':')[0],out area)||area>=128||n.IndexOf(':')<1||n.EndsWith(":")){valid=false;break;}
       }
     }
     uint size;
     if(!UInt32.TryParse(counts[k],out size)||size==0||size>128)size=1;
     var zones=Enumerable.Range(0,(int)size).Select(i=>(uint)i).ToList();
     if(valid)zones.AddRange(names.Select(n=>UInt32.Parse(n.Split(':')[0])));
     var found=new System.Collections.Generic.List<uint>();
     bool supported=false;
     var solid=new System.Collections.Generic.Dictionary<uint,string>();
     foreach(uint i in zones.Distinct()){
       string label;string[] styles;
       int info=MLAPI_GetLedInfo("MSI_MB",i,out label,out styles);
       Console.WriteLine("Info[{0}] rc={1} {2}",i,info,label);
       if(info!=0)continue;
       if(i==0&&styles!=null){Console.WriteLine("Styles: "+String.Join(", ",styles));supported=styles.Contains("Direct All Sync");}
       if(styles!=null) {
         string mode=styles.FirstOrDefault(x=>x=="NoAnimation"||x=="No animation");
         if(mode!=null)solid[i]=mode;
       }
       found.Add(i);Read(i);
     }
     Console.WriteLine("Valid names="+valid+" Direct All Sync="+supported);
     if(apply&&!valid&&solid.Count>0){
       Console.WriteLine("Per-zone #00A0FF using reported solid styles");
       foreach(var pair in solid){
         Console.WriteLine("Style[{0}] {1}",pair.Key,pair.Value);
         int set=MLAPI_SetLedStyle("MSI_MB",pair.Key,pair.Value);
         Console.WriteLine("Style rc="+set);
         if(set!=0)continue;
         System.Threading.Thread.Sleep(300);
         int color=MLAPI_SetLedColor("MSI_MB",pair.Key,0,160,255);
         Console.WriteLine("Color rc="+color);
         System.Threading.Thread.Sleep(500);
         Read(pair.Key);
       }
       return;
     }
     if(!apply||!supported||!valid||names.Any(n=>!found.Contains(UInt32.Parse(n.Split(':')[0])))){Console.WriteLine("No write");return;}
     rc=MLAPI_SetLedStyle("MSI_MB",0,"Direct All Sync");Console.WriteLine("Style rc="+rc);if(rc!=0)return;
     int len=names.Length;
     rc=MLAPI_SetLedColorsSync("MSI_MB",ref names,new int[len],Enumerable.Repeat(160,len).ToArray(),Enumerable.Repeat(255,len).ToArray());
     Console.WriteLine("Sync #00A0FF rc="+rc);
     System.Threading.Thread.Sleep(800);
     foreach(uint i in found)Read(i);
   } finally {Console.WriteLine("Release rc="+MLAPI_Release());}
 }
}
'@
$source=$source.Replace('STR ','[MarshalAs(UnmanagedType.BStr)] ').Replace('ARRAY ','[MarshalAs(UnmanagedType.SafeArray,SafeArraySubType=VarEnum.VT_BSTR)] ')
if ($SelfTest) { Add-Type -TypeDefinition $source; 'PASS: MSI bindings compiled'; return }
if (![Environment]::Is64BitProcess -or $env:OS -ne 'Windows_NT') {throw 'Use 64-bit Windows PowerShell'}
$hash='ad1bd5a464c120f086839631cf9cb7a56e8e7373209158e66c628a89be06d166'
$folders=@("$env:ProgramFiles\F5-DeviceOps-RgbSdk","$env:ProgramFiles\F5-DeviceOps\sdk","$env:LOCALAPPDATA\F5-DeviceOps\sdk-cache\$hash","$env:ProgramFiles\F5-DeviceOps-Agent\x64")
Get-Process -Name MSI.CentralServer,Mystic_Light_Service,MSICenter,OpenRGB,SignalRgb -ErrorAction SilentlyContinue | Select-Object ProcessName,SessionId | Format-Table
foreach ($folder in $folders) {
    $file=Join-Path $folder 'MysticLight_SDK_x64.dll'
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) {continue}
    $stream=[IO.File]::OpenRead($file)
    try {
        if ((Get-FileHash -InputStream $stream -Algorithm SHA256).Hash -ne $hash) { 'Skipped unknown SDK'; continue }
        Add-Type -TypeDefinition ($source.Replace('DLL_PATH',$file))
        [F5MsiZoneProbe]::Run($Apply.IsPresent)
        return
    } finally { $stream.Dispose() }
}
throw 'F5 MSI SDK 1.0.0.08 not found in this Windows profile'
