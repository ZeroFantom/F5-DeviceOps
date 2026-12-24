using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Diagnostics;
using System.Security.Cryptography;
using F5.Shared;

namespace F5.AgentInternal.Automation;

internal static partial class Program {
    // Only this exact, inspected NVIDIA App x64 SFX is affected. Its wrapper can
    // fail and delete files while the child is still reading the manifests.
    // All other packages retain the vendor launcher and the usual UI flow.
    static class NvidiaAppPayload {
        const string Archive=InstallerProtocol.NvidiaApp1109603;
        const string Client="B3C7054AA6532B8066429CC74C9E00B06FD5306B94C157403FB1B18CD9E07D6D";
        static string ClientPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),@"NVIDIA Corporation\NVIDIA App\CEF\NVIDIA App.exe");
        internal static bool Prepared(string kind,string digest,string file)=>Known(kind,digest)&&
            Path.GetFileName(file)=="setup.exe"&&Path.GetFileName(Path.GetDirectoryName(file))=="nvapp";
        internal static bool MatchesClient(){
            try{
                Check(ClientPath,Client);
                return FileVersionInfo.GetVersionInfo(ClientPath).ProductVersion=="11.0.9.603";
            }catch(Exception e) when(e is InvalidDataException or IOException or UnauthorizedAccessException){return false;}
        }
        internal static bool VerifiedChange(bool alreadyInstalled,Action pulse){
            if(alreadyInstalled||!MatchesClient())return false;
            VerifyLauncherFile(ClientPath,["NVIDIA Corporation"],Client,pulse);
            return true;
        }
        internal static bool TermsMatch(int pid,DateTime start,string file){
            using var p=Process.GetProcessById(pid);
            if(p.StartTime.ToUniversalTime()!=start||!string.Equals(p.MainModule?.FileName,file,StringComparison.OrdinalIgnoreCase))return false;
            var dir=Path.GetDirectoryName(file)!;
            Check(file,Setup);
            Check(Path.Combine(dir,"setup.cfg"),Config);
            Check(Path.Combine(dir,@"NvApp\FunctionalConsent_ru-RU.txt"),"C6AD20FFCD667BA15262A648CD3B0543952E078C653A7060866F46AB530E53F8");
            Check(Path.Combine(dir,@"NvApp\EULA\EULA_ru-RU.html"),"38A4B5A7E6FCE913977DF8F59D9CF02408F55200B573B3D36E1B94E4DD110EE8");
            Check(Path.Combine(dir,@"NvApp\PrivacyPolicy\PrivacyPolicy_ru-RU.htm"),"D2A41AA8A9A7474C0E6EA15649865F1DD0E9035B2CC4588ABAC7392E8D4BE64A");
            return !p.HasExited;
        }
        const string Setup="8A70957D2BFE73D39E43CFAAC68955EA139F3CF1B2079A5EFDE694CC40C05577";
        const string Config="034439917A0B19D52DEB98DD12FC5277D58D72A295F2ABA6F1512C4586491054";
        const string FrameView="1797EB985F723966FE6BFD4BA739F460DFAB45327F58A333A470DE644C33FAD1";
        internal static bool Known(string kind,string sha)=>kind==CommandId.UpdateNvidiaApp&&Archive.Equals(sha,StringComparison.OrdinalIgnoreCase);
        static void Check(string path,string digest){
            LauncherWorkflow.RequireOrdinaryFile(path);
            using var reader=File.OpenRead(path);
            if(Convert.ToHexString(SHA256.HashData(reader))!=digest)throw new InvalidDataException("Неполный комплект NVIDIA App.");
        }
        internal static string Prepare(string file,string sha,Action<string> progress,Action pulse,Action beforeStep){
            var tar=Path.Combine(Environment.SystemDirectory,"tar.exe");
            if(!Known(CommandId.UpdateNvidiaApp,sha)||!File.Exists(tar))return file;
            LauncherWorkflow.RequireOrdinaryFile(file);
            LauncherWorkflow.RequireOrdinaryFile(tar);
            using var locked=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(Convert.ToHexString(SHA256.HashData(locked))!=Archive)throw new InvalidDataException();
            var destination=Path.Combine(Path.GetDirectoryName(file)!,"nvapp");
            if(Directory.Exists(destination)||File.Exists(destination))throw new InvalidDataException("Каталог распаковки занят.");
            beforeStep();
            progress("NVIDIA App · распаковка проверенного комплекта в каталог задания");
            if(Directory.CreateDirectory(destination).Attributes.HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException();
            var start=new ProcessStartInfo(tar){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=destination};
            foreach(var arg in new[]{"-xf",file,"-C",destination})start.ArgumentList.Add(arg);
            using var unpack=Process.Start(start)??throw new IOException("Распаковка не началась.");
            try{
                var limit=Environment.TickCount64+120000;
                while(!unpack.WaitForExit(500)){
                    pulse();
                    if(Environment.TickCount64>limit)throw new TimeoutException("Распаковка NVIDIA App не завершена.");
                }
            }finally{if(!unpack.HasExited)unpack.Kill();}
            if(unpack.ExitCode!=0)throw new IOException("Не удалось распаковать NVIDIA App.");
            var files=Directory.EnumerateFiles(destination,"*",SearchOption.AllDirectories).Select(f=>new FileInfo(f)).ToArray();
            if(files.Length!=831||files.Sum(f=>f.Length)!=742498978)throw new NvidiaAppWorker.Review(NvidiaAppWorker.MissingCode);
            var setup=Path.Combine(destination,"setup.exe");
            Check(Path.Combine(destination,"setup.cfg"),Config);
            Check(Path.Combine(destination,"FrameViewSDK","FrameViewSdk.nvi"),FrameView);
            VerifyLauncherFile(setup,["NVIDIA Corporation"],Setup,pulse);
            beforeStep();
            progress("NVIDIA App · файлы и подпись проверены. Запускаем мастер установки");
            return setup;
        }
        internal static void SelfTest(){
            if(!Known(CommandId.UpdateNvidiaApp,Archive.ToLowerInvariant())||Known(CommandId.UpdateNvidiaDriver,Archive)||
               Known(CommandId.UpdateNvidiaApp,Archive+"0")||Known(CommandId.UpdateNvidiaApp,Setup))
                throw new InvalidOperationException("NVIDIA App package scope");
        }
    }
}
