using System.Diagnostics;
using System.Security.Cryptography;
using F5.Shared;

namespace F5.AgentInternal.Automation;

internal static partial class Program {
    // Only this exact, inspected NVIDIA App x64 SFX is affected. Its wrapper can
    // fail and delete files while the child is still reading the manifests.
    // All other packages retain the vendor launcher and the usual UI flow.
    static class NvidiaAppPayload {
        const string Archive="AE929F36C07A3D3EBF73CDF6DE275326300A255F32AC07CE23259D8981443E31";
        const string Setup="8A70957D2BFE73D39E43CFAAC68955EA139F3CF1B2079A5EFDE694CC40C05577";
        const string Config="034439917A0B19D52DEB98DD12FC5277D58D72A295F2ABA6F1512C4586491054";
        const string FrameView="1797EB985F723966FE6BFD4BA739F460DFAB45327F58A333A470DE644C33FAD1";
        internal static bool Known(string kind,string sha)=>kind=="update-nvidia-app"&&Archive.Equals(sha,StringComparison.OrdinalIgnoreCase);
        static void Check(string path,string digest){
            LauncherWorkflow.RequireOrdinaryFile(path);
            using var reader=File.OpenRead(path);
            if(Convert.ToHexString(SHA256.HashData(reader))!=digest)throw new InvalidDataException("Неполный комплект NVIDIA App.");
        }
        internal static string Prepare(string file,string sha,Action<string> progress,Action pulse,Action beforeStep){
            var tar=Path.Combine(Environment.SystemDirectory,"tar.exe");
            if(!Known("update-nvidia-app",sha)||!File.Exists(tar))return file;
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
            if(!Known("update-nvidia-app",Archive.ToLowerInvariant())||Known("update-nvidia-driver",Archive)||
               Known("update-nvidia-app",Archive+"0")||Known("update-nvidia-app",Setup))
                throw new InvalidOperationException("NVIDIA App package scope");
        }
    }
}
