using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using F5.Shared;

internal static class WindowsServicing {
    internal record Command(string Exe,string[] Args,bool Repair);
    internal static Command Plan(string kind)=>kind switch{
        CommandId.FixWindowsChkdskRead=>new("chkdsk.exe",[],false),
        CommandId.FixWindowsSfcVerify=>new("sfc.exe",["/verifyonly"],false),
        CommandId.FixWindowsDismCheck=>new("dism.exe",["/Online","/Cleanup-Image","/CheckHealth","/English","/NoRestart"],false),
        CommandId.FixWindowsDismScan=>new("dism.exe",["/Online","/Cleanup-Image","/ScanHealth","/English","/NoRestart"],false),
        CommandId.FixWindowsDismRestore=>new("dism.exe",["/Online","/Cleanup-Image","/RestoreHealth","/English","/NoRestart"],true),
        CommandId.FixWindowsSfcRepair=>new("sfc.exe",["/scannow"],true),
        _=>throw new InvalidDataException("Unknown servicing operation")
    };
    [StructLayout(LayoutKind.Sequential)] struct Session {public int Id;public IntPtr Name;public int State;}
    [DllImport("wtsapi32.dll",EntryPoint="WTSEnumerateSessionsW",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] static extern bool Enumerate(IntPtr server,int reserved,int version,out IntPtr list,out int count);
    [DllImport("wtsapi32.dll",EntryPoint="WTSQuerySessionInformationW",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] static extern bool Query(IntPtr server,int id,int field,out IntPtr value,out int bytes);
    [DllImport("wtsapi32.dll",EntryPoint="WTSFreeMemory")] static extern void Free(IntPtr value);
    internal static bool NoUsers(){
        if(!Enumerate(IntPtr.Zero,0,1,out var list,out var count))return false;
        try{
            if(count<0||count>1000)return false;
            for(int i=0;i<count;i++){
                var s=Marshal.PtrToStructure<Session>(IntPtr.Add(list,i*Marshal.SizeOf<Session>()));
                if(s.Id==0||s.State is 6 or 8 or 9)continue;
                if(!Query(IntPtr.Zero,s.Id,5,out var name,out var bytes))return false;
                try{if(bytes<0||bytes>65536||!string.IsNullOrEmpty(Marshal.PtrToStringUni(name)))return false;}finally{Free(name);}
            }
            return true;
        }finally{Free(list);}
    }
    static bool OtherServicing(){
        foreach(var name in new[]{"chkdsk","sfc","dism","DismHost","TiWorker","setuphost","MoUsoCoreWorker"}){
            var processes=Process.GetProcessesByName(name);try{if(processes.Length!=0)return true;}finally{foreach(var p in processes)p.Dispose();}
        }
        return false;
    }
    static bool PendingRestart(){
        using var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        using var cbs=root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
        using var wu=root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
        return cbs!=null||wu!=null;
    }
    internal static async Task<JobResult> Run(Job j,Action<string> progress,CancellationToken cancel){
        var cmd=Plan(j.Kind);
        if(cmd.Exe=="chkdsk.exe"){var drive=Path.GetPathRoot(Environment.SystemDirectory);if(drive==null||drive.Length!=3||!char.IsAsciiLetter(drive[0])||drive[1]!=':'||new DriveInfo(drive).DriveType!=DriveType.Fixed)throw new IOException("Системный локальный том не определён.");cmd=cmd with{Args=[drive[..2]]};}
        if(DateTimeOffset.UtcNow-j.Created>TimeSpan.FromMinutes(2))throw new IOException("Окно запуска обслуживания истекло.");
        if(!NoUsers())throw new IOException("Обслуживание не начато: есть пользовательский сеанс либо его отсутствие не подтверждено.");
        if(OtherServicing())throw new IOException("Обслуживание не начато: Windows уже выполняет системную операцию.");
        if(cmd.Repair&&PendingRestart())throw new IOException("Восстановление не начато: Windows ожидает перезагрузки.");
        var path=Path.Combine(Operations.Root,"journal",j.Id+".servicing.txt");
        using var log=new StreamWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read),new UTF8Encoding(false)){AutoFlush=true};
        await log.WriteLineAsync(DateTimeOffset.UtcNow.ToString("O")+" "+cmd.Exe+" "+string.Join(" ",cmd.Args));
        var p=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,cmd.Exe)){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
        if(cmd.Exe=="sfc.exe")p.StandardOutputEncoding=Encoding.Unicode;
        foreach(var a in cmd.Args)p.ArgumentList.Add(a);
        if(!NoUsers()||OtherServicing()||cmd.Repair&&PendingRestart())throw new IOException("Условия обслуживания изменились до запуска.");
        cancel.ThrowIfCancellationRequested();
        using var proc=Process.Start(p)??throw new IOException("Системная утилита не запущена.");
        proc.StandardInput.Close();
        var output=new StringBuilder();var errors=new StringBuilder();
        static async Task Drain(StreamReader reader,StringBuilder dest){
            var buf=new char[4096];int n;while((n=await reader.ReadAsync(buf))>0){var keep=Math.Min(n,128*1024-dest.Length);if(keep>0)dest.Append(buf,0,keep);}
        }
        var a1=Drain(proc.StandardOutput,output);var a2=Drain(proc.StandardError,errors);var exit=proc.WaitForExitAsync();var start=DateTimeOffset.UtcNow;
        while(!exit.IsCompleted){
            var elapsed=DateTimeOffset.UtcNow-start;progress(cmd.Exe+" · "+(int)elapsed.TotalMinutes+" мин. "+(elapsed>=TimeSpan.FromHours(2)?"Длительное обслуживание; не прерывать.":"Ожидание завершения Windows."));
            await Task.WhenAny(exit,Task.Delay(TimeSpan.FromSeconds(15)));
        }
        await exit;await Task.WhenAll(a1,a2);await log.WriteLineAsync(output.ToString());await log.WriteLineAsync(errors.ToString());
        int code=proc.ExitCode;await log.WriteLineAsync("ExitCode="+code);
        if(cmd.Exe=="chkdsk.exe"){var detail=$"CHKDSK только чтение: код {code}. Локальный журнал {j.Id}.servicing.txt. Исправление, отключение тома и перезагрузка не запрашивались.";if(code!=0)return new("failed",detail+" Обнаружены проблемы либо проверка не подтверждена.",[new("chkdsk","unknown")]);return new("completed",detail+" Ошибок по коду завершения не обнаружено; проверьте журнал.",[new("chkdsk","ok")]);}
        if(code!=0&&!(cmd.Exe=="dism.exe"&&code==3010))throw new IOException($"{cmd.Exe}: код {code}; результат не подтверждён. Журнал {j.Id}.servicing.txt");
        var status=cmd.Exe=="dism.exe"&&output.ToString().Contains("No component store corruption detected.",StringComparison.OrdinalIgnoreCase)?" Повреждения хранилища не обнаружены по выводу DISM.": " Состояние целостности необходимо сверить по журналу.";
        if(code==3010)status=" Windows сообщает о необходимости перезагрузки; автоматически не выполняется.";
        var finding=cmd.Exe=="dism.exe"?"component-store":"system-files";
        var evidence=IntegrityState(cmd.Exe,code,output.ToString());
        return new("completed",$"{cmd.Exe}: завершение процесса, код {code}.{status} Локальный журнал {j.Id}.servicing.txt; CBS.log / DISM.log. Автоматический повтор и перезагрузка не выполняются.",[new(finding,evidence)]);
    }
    internal static string IntegrityState(string exe,int code,string output){
        // SFC is localized; no positive claim from exit code alone. DISM uses /English.
        if(exe!="dism.exe"||code!=0)return "unknown";
        if(output.Contains("The component store is repairable.",StringComparison.OrdinalIgnoreCase)||output.Contains("The component store cannot be repaired.",StringComparison.OrdinalIgnoreCase))return "attention";
        return output.Contains("No component store corruption detected.",StringComparison.OrdinalIgnoreCase)?"ok":"unknown";
    }
    internal static void SelfTest(){
        if(IntegrityState("sfc.exe",0,"")!="unknown"||IntegrityState("dism.exe",0,"The operation completed successfully.")!="unknown"||IntegrityState("dism.exe",0,"The component store is repairable.")!="attention"||IntegrityState("dism.exe",3010,"No component store corruption detected.")!="unknown")throw new Exception("Unconfirmed integrity reported as healthy");
        foreach(var kind in new[]{CommandId.FixWindowsSfcVerify,CommandId.FixWindowsDismCheck,CommandId.FixWindowsDismScan,CommandId.FixWindowsDismRestore,CommandId.FixWindowsSfcRepair}){
            var c=Plan(kind);if(!MaintenanceJobs.Servicing(kind)||!MaintenanceJobs.Valid(kind,null)||!MaintenanceJobs.Privileged(kind)||c.Repair!=(kind.EndsWith("restore")||kind.EndsWith("repair"))||c.Exe=="dism.exe"&&!c.Args.Contains("/NoRestart"))throw new Exception("Invalid servicing plan");
        }
        if(Plan(CommandId.FixWindowsChkdskRead) is not {Exe:"chkdsk.exe",Repair:false,Args.Length:0})throw new Exception("CHKDSK plan must be read only");
        bool reject=false;try{Plan("cmd.exe");}catch(InvalidDataException){reject=true;}if(!reject)throw new Exception("Arbitrary command accepted");
        Console.WriteLine("PASS: fixed Windows servicing commands, repair distinction and no automatic restart");
    }
}
