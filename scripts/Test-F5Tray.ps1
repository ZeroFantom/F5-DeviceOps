# Windows PowerShell 5.1. No UI launch or input. Only reads the two G HUB fields.
$ErrorActionPreference='Stop'
$log=Join-Path $env:TEMP ('F5-Tray-'+(Get-Date -Format 'yyyyMMdd-HHmmss')+'.txt')
& {
try {
'F5 Tray | read-only | v1'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
if (!('F5ReadTray1' -as [type])) {
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Text;
using System.Runtime.InteropServices;
public static class F5ReadTray1 {
    delegate bool Callback(IntPtr h,IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(Callback callback,IntPtr arg);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    public static IntPtr[] Windows(int id){
        var result=new List<IntPtr>();
        EnumWindows(delegate(IntPtr h,IntPtr arg){int p;GetWindowThreadProcessId(h,out p);if(p==id)result.Add(h);return true;},IntPtr.Zero);
        return result.ToArray();
    }
    const CallingConvention C=CallingConvention.Cdecl;
    [DllImport("winsqlite3.dll",CallingConvention=C)] static extern int sqlite3_open_v2(byte[] path,out IntPtr db,int flags,IntPtr vfs);
    [DllImport("winsqlite3.dll",CallingConvention=C)] static extern int sqlite3_prepare_v2(IntPtr db,byte[] sql,int size,out IntPtr statement,IntPtr tail);
    [DllImport("winsqlite3.dll",CallingConvention=C)] static extern int sqlite3_step(IntPtr statement);
    [DllImport("winsqlite3.dll",CallingConvention=C)] static extern IntPtr sqlite3_column_blob(IntPtr statement,int col);
    [DllImport("winsqlite3.dll",CallingConvention=C)] static extern int sqlite3_column_bytes(IntPtr statement,int col);
    [DllImport("winsqlite3.dll",CallingConvention=C)] static extern int sqlite3_finalize(IntPtr statement);
    [DllImport("winsqlite3.dll",CallingConvention=C)] static extern int sqlite3_close(IntPtr db);
    public static string Settings(string path){
        IntPtr db=IntPtr.Zero,st=IntPtr.Zero;
        try{
            int rc=sqlite3_open_v2(Encoding.UTF8.GetBytes(path+"\0"),out db,1,IntPtr.Zero);
            if(rc!=0)throw new Exception("read-only open rc="+rc);
            byte[] sql=Encoding.UTF8.GetBytes("SELECT CAST(file AS BLOB) FROM data ORDER BY rowid DESC LIMIT 1\0");
            rc=sqlite3_prepare_v2(db,sql,-1,out st,IntPtr.Zero);
            if(rc!=0)throw new Exception("schema rc="+rc);
            rc=sqlite3_step(st);
            if(rc!=100)throw new Exception("read rc="+rc);
            int size=sqlite3_column_bytes(st,0);
            if(size<2||size>16777216)throw new Exception("Unexpected row size");
            byte[] raw=new byte[size];
            Marshal.Copy(sqlite3_column_blob(st,0),raw,0,size);
            return Encoding.UTF8.GetString(raw).TrimStart('\ufeff');
        }finally{
            if(st!=IntPtr.Zero)sqlite3_finalize(st);
            if(db!=IntPtr.Zero)sqlite3_close(db);
        }
    }
}
'@
}
$path=Join-Path $env:LOCALAPPDATA 'LGHUB\settings.db'
if (Test-Path -LiteralPath $path) {
    try {
        $raw=[F5ReadTray1]::Settings($path)
        try {$settings=ConvertFrom-Json -InputObject $raw} catch {throw 'Unrecognized JSON'}
        $led=$settings.integration_manager_settings.allowLedSdk
        if ($led -is [bool]) {"G HUB saved allowLedSdk=$led"} else {'G HUB saved allowLedSdk=unknown'}
        $persistent=$settings.persistent
        if ($null -eq $persistent) {'Persistent=unknown'}
        elseif ($persistent.id) {'Persistent=assigned'}
        elseif ($persistent -is [pscustomobject] -and @($persistent.psobject.Properties).Count -eq 0) {'Persistent=None'}
        else {'Persistent=unknown'}
    } catch {'G HUB DB: '+$_.Exception.GetBaseException().Message}
    finally {$raw=$settings=$persistent=$null}
} else {'No LGHUB settings.db in this user profile'}
$session=(Get-Process -Id $PID).SessionId
$procs=@(Get-Process -Name 'lghub*','DCv2','MSICenter','MSI Center' -ErrorAction SilentlyContinue|Where-Object SessionId -eq $session)
$any=[Windows.Automation.Condition]::TrueCondition
foreach ($p in $procs) {
    $handles=[F5ReadTray1]::Windows($p.Id)
    "$($p.ProcessName) PID=$($p.Id) windows=$($handles.Length)"
    foreach ($h in $handles) {
        try {
            $window=[Windows.Automation.AutomationElement]::FromHandle($h)
            if ($window.Current.ProcessId -ne $p.Id) {continue}
            $nodes=$window.FindAll([Windows.Automation.TreeScope]::Descendants,$any)
            $ids=@($nodes|Where-Object {$_.Current.ProcessId -eq $p.Id -and $_.Current.AutomationId -in 'RadioButton_Features','cb_MysticLight_OnOff','Button_Apply','settings','updates','settings-updates-check'}|ForEach-Object {$_.Current.AutomationId})
            "HWND=$h visible=$([F5ReadTray1]::IsWindowVisible($h)) minimized=$([F5ReadTray1]::IsIconic($h)) class=$($window.Current.ClassName) raw=$($nodes.Count) markers=$($ids -join ',')"
        } catch {"HWND=$h UIA unavailable"}
    }
}
'No launch, input, window changes or DB writes requested.'
} catch {"STOP: $($_.Exception.GetType().Name) line $($_.InvocationInfo.ScriptLineNumber)"}
} | Tee-Object -FilePath $log
"Report: $log"
