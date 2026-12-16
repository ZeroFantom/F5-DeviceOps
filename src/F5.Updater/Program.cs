using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text.Json;
using System.Text.RegularExpressions;
using F5.Shared;

internal static class Program {
    static async Task<int> Main(string[] args) {
        if(args.SequenceEqual(new[]{"--self-test"})) { InstallationLog.SelfTest(); FirstRun.SelfTest(); await StationFileRelease.SelfTestAsync(); Package.SelfTest(); Updater.RecoverySelfTest(); await Updater.DownloadSelfTest(); Updater.SelfVersionTest(); ReleaseTrust.SelfTest(); BootstrapPairing.SelfTest(); await ManagedInstallChannel.SelfTestAsync(); Console.WriteLine("Updater self-test OK"); return 0; }
        if(args.SequenceEqual(new[]{"--session-evidence"}))return Updater.SessionEvidenceExitCode();
        if(args.Length!=0 && args is not ["--bootstrap-bundle",_])return 2;
        var bootstrap=args.Length==2||!File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Service","settings.json"));
        if(bootstrap)InstallationLog.Begin();
        using var id=WindowsIdentity.GetCurrent();
        if(!new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator))return InstallationLog.Fail(3,"Требуется запуск с правами администратора.");
        if(bootstrap){
            try{return await FirstRun.Run(args.Length==2?args[1]:null);}
            catch(Exception e){return InstallationLog.Error(e);}
        }
        try { await new Updater().Run(); return 0; }
        catch(Exception e) { ComponentEventSpool.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Service"),"updater","updater-failed");Console.Error.WriteLine("Updater failed: "+e.GetType().Name+". Check update state and rollback before retrying."); return 1; }
    }
}
