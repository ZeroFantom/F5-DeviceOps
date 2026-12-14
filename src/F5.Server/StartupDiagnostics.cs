using System.Text;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using F5.Shared;

namespace F5.SharedStartup;

/// <summary>Отдельная ограниченная диагностика ранних отказов сервера; не зависит от БД и конфигурации.</summary>
internal static class StartupDiagnostics {
    const int MaxBytes=64*1024;
    internal static ManagedServerSettings ReadHttpsSettings(string path){
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(file.Length is 0 or >65536)throw new InvalidDataException("Недопустимый размер файла HTTPS.");
        using var reader=new StreamReader(file,Encoding.UTF8,true);
        var settings=JsonSerializer.Deserialize<ManagedServerSettings>(reader.ReadToEnd());
        return settings?.Valid()==true?settings:throw new InvalidDataException("Некорректная конфигурация HTTPS.");
    }
    internal static void Record(string stage,Exception error){
        string? directory=null;
        try{
            var profile=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if(!string.IsNullOrWhiteSpace(profile))directory=Path.Combine(profile,"F5-DeviceOps","server-diagnostics");
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException){ }
        Write(directory,Console.Error,stage,error);
    }
    // A disconnected console should not prevent writing to disk or mask the original exit code.
    static void Write(string? directory,TextWriter stderr,string stage,Exception error){
        var line=Format(stage,error);
        var saved=TryWrite(directory,line);
        try{
            stderr.WriteLine(line.TrimEnd());
            if(!saved)stderr.WriteLine("F5 startup: локальный журнал недоступен.");
        }catch(Exception e) when(e is IOException or ObjectDisposedException){ }
    }
    static string Format(string stage,Exception error){
        // Call sites use fixed stage identifiers. Never store exception messages, stack traces,
        // configuration values, command-line arguments, paths or environment variables.
        var types=new List<string>();
        for(Exception? current=error;current!=null&&types.Count<4;current=current.InnerException)
            types.Add(current.GetType().Name+":0x"+current.HResult.ToString("X8",CultureInfo.InvariantCulture));
        var outcome=stage=="automatic-https"?"level=warning":"level=error exit=1";
        return DateTimeOffset.UtcNow.ToString("O",CultureInfo.InvariantCulture)+" "+outcome+" stage="+stage+" error="+string.Join(" <- ",types)+Environment.NewLine;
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
            Directory.CreateDirectory(root);
            var settingsPath=Path.Combine(root,"server-host.json");
            File.WriteAllText(settingsPath,JsonSerializer.Serialize(new ManagedServerSettings("localhost",0,marker)));
            string config;
            try{ReadHttpsSettings(settingsPath);throw new Exception("Invalid HTTPS accepted");}
            catch(InvalidDataException e){config=Format("https-configuration",e);}
            File.WriteAllText(settingsPath,"{"+marker);
            try{ReadHttpsSettings(settingsPath);throw new Exception("Broken HTTPS JSON accepted");}
            catch(JsonException e){if(Format("https-configuration",e).Contains(marker))throw new Exception("Raw JSON leaked");}
            var valid=new ManagedServerSettings("server.example",5275,new string('A',40));
            File.WriteAllText(settingsPath,JsonSerializer.Serialize(valid));
            if(ReadHttpsSettings(settingsPath)!=valid)throw new Exception("Valid HTTPS rejected");
            using var busy=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};
            busy.Start();
            using var contender=new TcpListener((IPEndPoint)busy.LocalEndpoint);
            string port;
            try{contender.Start();throw new Exception("Busy port accepted");}
            catch(SocketException e){port=Format("listen-or-run",new IOException(marker,e));}
            var denied=Format("data-directory",new UnauthorizedAccessException(marker));
            var data=Path.Combine(root,"data");
            using(var owner=ServerDataSafety.Lock(data)){
                try{using var other=ServerDataSafety.Lock(data);throw new Exception("Duplicate server lock");}
                catch(IOException e){Write(root,TextWriter.Null,"data-directory",e);}
            }
            if(!TryWrite(root,config)||!TryWrite(root,port)||!TryWrite(root,denied))throw new InvalidOperationException("Startup diagnostics write");
            var path=Path.Combine(root,"startup.log");var content=File.ReadAllText(path);
            if(content.Contains(marker)||!content.Contains("level=error exit=1 stage=https-configuration error=InvalidDataException")||
                !content.Contains("data-directory error=IOException")||
                !content.Contains("SocketException")||!content.Contains("data-directory error=UnauthorizedAccessException"))
                throw new InvalidOperationException("Startup diagnostics redaction or stage");
            using var unavailable=new StringWriter();
            Write(path,unavailable,"listen-or-run",new IOException(marker));
            if(!unavailable.ToString().Contains("stage=listen-or-run")||unavailable.ToString().Contains(marker)||
                !unavailable.ToString().Contains("журнал недоступен"))throw new Exception("Missing stderr fallback");
            var closed=new StringWriter();closed.Dispose();
            Write(root,closed,"automatic-https",new IOException(marker));
            var warning=File.ReadAllLines(path).Last();
            if(!warning.Contains("level=warning")||warning.Contains("exit=")||warning.Contains(marker))throw new Exception("Invalid fallback warning");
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
