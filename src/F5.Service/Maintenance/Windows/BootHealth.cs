using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using F5.Shared;

// Fixed local read-only commands. No BCD writes, mounts, recovery changes, restart or partition edits.
internal static class BootHealth {
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)] static extern bool GetFirmwareType(out uint firmware);
    [DllImport("kernel32.dll")] static extern uint GetOEMCP();
    sealed record PartitionReport(int SystemPartitions,int EspPartitions,int SystemEspPartitions,string? FileSystem);
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    static async Task<(int Code,string Output)?> Read(string exe,string[] args,int seconds){
        var p=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,exe)){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
        // ReAgentC emits the Windows OEM code page even with a redirected pipe
        // and no console in the service. Keep the JSON probe's encoding unchanged.
        if(exe=="reagentc.exe")p.StandardOutputEncoding=CodePagesEncodingProvider.Instance.GetEncoding((int)GetOEMCP())??Encoding.UTF8;
        foreach(var a in args)p.ArgumentList.Add(a);
        try{
            using var proc=Process.Start(p)??throw new IOException();
            using var ct=new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
            try{
                proc.StandardInput.Close();
                var output=proc.StandardOutput.ReadToEndAsync(ct.Token);var errors=proc.StandardError.ReadToEndAsync(ct.Token);
                await proc.WaitForExitAsync(ct.Token);var raw=await output;_ = await errors;
                return raw.Length<=16384?(proc.ExitCode,raw):null;
            }catch{try{if(!proc.HasExited)proc.Kill(true);}catch{}return null;}
        }catch{return null;}
    }
    static string BcdState((int Code,string Output)? r)=>r is {Code:0} x&&!string.IsNullOrWhiteSpace(x.Output)?"ok":"unknown";
    internal static string RecoveryState(int code,string output){
        if(code!=0)return "unknown";
        // Recognize only exact known status labels. Unknown locale is not a failure or a pass.
        var m=Regex.Matches(output,@"(?im)^[ \t]*(?:Windows RE status|Состояние Windows RE|Состояние среды восстановления Windows)[ \t]*:[ \t]*(Enabled|Disabled|Включено|Отключено)[ \t]*\r?$",RegexOptions.CultureInvariant);
        if(m.Count!=1)return "unknown";
        return m[0].Groups[1].Value.ToLowerInvariant() switch{"enabled" or "включено"=>"ok","disabled" or "отключено"=>"attention",_=>"unknown"};
    }
    static string EspState(uint firmware,PartitionReport? r){
        if(firmware!=2||r==null||r.SystemPartitions<0||r.EspPartitions<0||r.SystemEspPartitions<0||r.SystemEspPartitions>r.SystemPartitions||r.SystemEspPartitions>r.EspPartitions)return "unknown";
        if(r.SystemPartitions!=1||r.SystemEspPartitions!=1)return "attention";
        if(string.IsNullOrEmpty(r.FileSystem))return "unknown";
        return r.FileSystem.Equals("FAT32",StringComparison.OrdinalIgnoreCase)?"ok":"attention";
    }
    internal static async Task<JobResult> Run(Action<string> progress){
        uint firmware=GetFirmwareType(out var f)?f:0;
        progress("Чтение BCD без изменений");
        var manager=await Read("bcdedit.exe",["/enum","{bootmgr}"],12);
        var current=await Read("bcdedit.exe",["/enum","{current}"],12);
        progress("Чтение сведений системного раздела");
        var partitions=await Read(@"WindowsPowerShell\v1.0\powershell.exe",["-NoLogo","-NoProfile","-NonInteractive","-EncodedCommand",Convert.ToBase64String(Encoding.Unicode.GetBytes(Probe))],60);
        PartitionReport? report=null;
        if(partitions is {Code:0} p)try{report=JsonSerializer.Deserialize<PartitionReport>(p.Output,Json);}catch(JsonException){}
        progress("Чтение конфигурации Windows RE");
        var re=await Read("reagentc.exe",["/info"],20);
        var bcd=BcdState(manager)=="ok"&&BcdState(current)=="ok"?"ok":"unknown";
        var esp=EspState(firmware,report);var recovery=re is {} r?RecoveryState(r.Code,r.Output):"unknown";
        static string Status(string s)=>s switch{"ok"=>"подтверждено по доступным данным","attention"=>"требует внимания",_=>"не подтверждено"};
        var summary="Режим загрузки: "+(firmware==2?"UEFI":firmware==1?"Legacy BIOS":"не определён")+"\nBCD {bootmgr}: "+Status(BcdState(manager))+"\nBCD {current}: "+Status(BcdState(current))+"\nEFI: "+(firmware==1?"не применяется в Legacy BIOS":Status(esp))+
            (report!=null?$" · системных разделов {report.SystemPartitions}, EFI-разделов {report.EspPartitions}, системных EFI {report.SystemEspPartitions}":"")+
            "\nWindows RE: "+(recovery=="ok"?"включена по отчёту":recovery=="attention"?"отключена по отчёту":"состояние не подтверждено")+"\nПроверены только чтение BCD, метаданные разделов и статус WinRE. Возможность следующей загрузки и наличие исправного образа восстановления не доказаны. Настройки не изменялись.";
        return new("completed",summary,[new("boot-bcd",bcd),new("boot-efi",esp),new("boot-winre",recovery)]);
    }
    internal static void SelfTest(){
        const string ru="    Состояние среды восстановления Windows:         Disabled\r\n";
        if(RecoveryState(0,ru)!="attention"||RecoveryState(0,ru.Replace("Disabled","Enabled"))!="ok"||
            RecoveryState(0,ru+"Windows RE status: Enabled")!="unknown"||RecoveryState(0,"Windows RE status:\nEnabled")!="unknown")
            throw new Exception("Localized Windows RE report");
        if(RecoveryState(0,"Windows RE status: Enabled")!="ok"||RecoveryState(0,"Состояние Windows RE: Отключено")!="attention"||RecoveryState(0,"Operation successful")!="unknown"||RecoveryState(1,"Windows RE status: Enabled")!="unknown"||RecoveryState(0,"Windows RE status: Enabled\nWindows RE status: Disabled")!="unknown")throw new Exception("Recovery status classification failed");
        if(EspState(2,new(1,1,1,"FAT32"))!="ok"||EspState(2,new(1,0,0,null))!="attention"||EspState(1,new(1,0,0,null))!="unknown"||EspState(2,new(1,1,1,null))!="unknown")throw new Exception("EFI classification failed");
        Console.WriteLine("PASS: boot health classification, locale fallback and Legacy BIOS");
    }
    internal const string Probe="""
$ErrorActionPreference='Stop'
$WarningPreference='SilentlyContinue'
$ProgressPreference='SilentlyContinue'
$p=@(Get-Partition)
$sys=@($p|Where-Object {$_.IsSystem -eq $true})
$esp=@($p|Where-Object {([string]$_.GptType).Trim('{}') -ieq 'c12a7328-f81f-11d2-ba4b-00a0c93ec93b'})
$active=@($esp|Where-Object {$_.IsSystem -eq $true})
$fs=$null
if($active.Count -eq 1){try{$v=@($active[0]|Get-Volume);if($v.Count -eq 1){$fs=[string]$v[0].FileSystem}}catch{}}
[Console]::WriteLine((@{systemPartitions=$sys.Count;espPartitions=$esp.Count;systemEspPartitions=$active.Count;fileSystem=$fs}|ConvertTo-Json -Compress))
""";
}
