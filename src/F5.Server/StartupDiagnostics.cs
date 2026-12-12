using System.Text;
using System.Globalization;

namespace F5.SharedStartup;

/// <summary>Отдельная ограниченная диагностика ранних отказов сервера; не зависит от БД и конфигурации.</summary>
internal static class StartupDiagnostics {
    const int MaxBytes=64*1024;
    internal static void Record(string stage,Exception error){
        var profile=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var directory=string.IsNullOrWhiteSpace(profile)?null:Path.Combine(profile,"F5-DeviceOps","server-diagnostics");
        var line=Format(stage,error);
        Console.Error.WriteLine(line.TrimEnd());
        if(!TryWrite(directory,line))Console.Error.WriteLine("F5 startup: локальный журнал недоступен.");
    }
    static string Format(string stage,Exception error){
        // Call sites use fixed stage identifiers. Never store exception messages, stack traces,
        // configuration values, command-line arguments, paths or environment variables.
        var types=new List<string>();
        for(Exception? current=error;current!=null&&types.Count<4;current=current.InnerException)
            types.Add(current.GetType().Name+":0x"+current.HResult.ToString("X8",CultureInfo.InvariantCulture));
        return DateTimeOffset.UtcNow.ToString("O",CultureInfo.InvariantCulture)+" stage="+stage+" error="+string.Join(" <- ",types)+Environment.NewLine;
    }
    static bool TryWrite(string? directory,string line){
        if(string.IsNullOrWhiteSpace(directory))return false;
        try{
            Directory.CreateDirectory(directory);
            if((File.GetAttributes(directory)&FileAttributes.ReparsePoint)!=0)return false;
            var path=Path.Combine(directory,"startup.log");
            if(File.Exists(path)&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)return false;
            var bytes=Encoding.UTF8.GetBytes(line);
            if(bytes.Length>MaxBytes)return false;
            using var stream=new FileStream(path,FileMode.OpenOrCreate,FileAccess.Write,FileShare.Read);
            if(stream.Length>MaxBytes-bytes.Length)stream.SetLength(0);
            stream.Seek(0,SeekOrigin.End);stream.Write(bytes);stream.Flush();
            return true;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException){return false;}
    }
    internal static void SelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-startup-test-"+Guid.NewGuid().ToString("N"));
        try{
            var marker="SECRET-DO-NOT-LOG";
            var config=Format("https-configuration",new InvalidDataException(marker));
            var port=Format("listen-or-run",new IOException(marker,new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.AddressAlreadyInUse)));
            var denied=Format("data-directory",new UnauthorizedAccessException(marker));
            if(!TryWrite(root,config)||!TryWrite(root,port)||!TryWrite(root,denied))throw new InvalidOperationException("Startup diagnostics write");
            var path=Path.Combine(root,"startup.log");var content=File.ReadAllText(path);
            if(content.Contains(marker)||!content.Contains("https-configuration error=InvalidDataException")||
                !content.Contains("SocketException")||!content.Contains("data-directory error=UnauthorizedAccessException"))
                throw new InvalidOperationException("Startup diagnostics redaction or stage");
            File.WriteAllBytes(path,new byte[MaxBytes]);
            if(!TryWrite(root,config)||new FileInfo(path).Length>MaxBytes||File.ReadAllText(path)!=config)
                throw new InvalidOperationException("Startup diagnostics size limit");
            if(TryWrite(path,config)||TryWrite(null,config))throw new InvalidOperationException("Startup diagnostics unavailable path");
            using(var locked=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                if(TryWrite(root,config))throw new InvalidOperationException("Startup diagnostics locked file");
            Console.WriteLine("PASS: early startup diagnostics, redaction, bounded log and unavailable path");
        }finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }
}
