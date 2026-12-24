using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

/// <summary>Сохранение существующего ключа администратора при временных блокировках файловой системы.</summary>
internal static class ServerAdminKey {
    const int MaxBytes=65536;
    static readonly TimeSpan StartupWait=TimeSpan.FromSeconds(8);
    static bool SharingViolation(IOException error)=>(error.HResult&0xffff) is 32 or 33;
    static void CheckLink(string path){
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new IOException("Ссылка вместо файла ключа не поддерживается.");
    }
    static string ReadExisting(string path,TimeSpan wait){
        var watch=Stopwatch.StartNew();
        while(true){
            try{
                CheckLink(path);
                using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(stream.Length>MaxBytes)throw new InvalidDataException("Файл ключа слишком большой.");
                using var reader=new StreamReader(stream,Encoding.UTF8,true);
                var value=reader.ReadToEnd().Trim();
                if(value.Length<32)throw new InvalidDataException("Некорректный ключ администратора.");
                return value;
            }catch(IOException e) when(OperatingSystem.IsWindows()&&SharingViolation(e)&&watch.Elapsed<wait){
                Thread.Sleep(150);
            }
        }
    }
    /// <summary>Читает существующий ключ; создаёт новый только при отсутствии файла, без перезаписи.</summary>
    internal static string LoadOrCreate(string root,TimeSpan? wait=null){
        var path=Path.Combine(root,"admin.key");
        var deadline=wait??StartupWait;
        try{return ReadExisting(path,deadline);}
        catch(FileNotFoundException){/* First launch only; publish with no overwrite. */}
        var temp=Path.Combine(root,".admin-key-"+Guid.NewGuid().ToString("N")+".tmp");
        try{
            var generated=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                var bytes=Encoding.UTF8.GetBytes(generated);
                f.Write(bytes);f.Flush(true);
            }
            try{File.Move(temp,path,false);}
            catch(IOException) when(File.Exists(path)){/* Another creator won. Read its key, never replace it. */}
            return ReadExisting(path,deadline);
        }finally{
            try{File.Delete(temp);}catch(IOException){/* Preserve original failure; never delete the live key. */}
            catch(UnauthorizedAccessException){/* Preserve original failure. */}
        }
    }
    internal static async Task SelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-admin-key-fixture-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path=Path.Combine(root,"admin.key");
        try{
            var first=LoadOrCreate(root);
            if(first.Length!=64||LoadOrCreate(root)!=first)throw new InvalidOperationException("Key generation or persistence failed");
            if(Directory.GetFiles(root).Length!=1)throw new InvalidOperationException("Temporary key leaked");
            var snapshot=File.ReadAllBytes(path);
            if(OperatingSystem.IsWindows()){
                // Real Windows sharing semantics. Hold the existing key open, release while the reader is retrying.
                var held=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None);
                var release=Task.Run(async()=>{await Task.Delay(600);held.Dispose();});
                try{if(LoadOrCreate(root)!=first)throw new InvalidOperationException("Existing key changed after transient lock");}
                finally{await release;held.Dispose();}
                using(var persistent=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None)){
                    var watch=Stopwatch.StartNew();bool refused=false;
                    try{LoadOrCreate(root,TimeSpan.FromMilliseconds(300));}
                    catch(IOException e) when(SharingViolation(e)){refused=true;}
                    if(!refused||watch.ElapsedMilliseconds<250||watch.Elapsed>TimeSpan.FromSeconds(5))
                        throw new InvalidOperationException("Locked key did not fail within the test deadline");
                }
            }
            if(!File.ReadAllBytes(path).SequenceEqual(snapshot))throw new InvalidOperationException("Existing key changed");
            File.WriteAllText(path,"invalid");
            bool invalid=false;
            try{LoadOrCreate(root);}catch(InvalidDataException){invalid=true;}
            if(!invalid||File.ReadAllText(path)!="invalid")throw new InvalidOperationException("Invalid key overwritten");
            Console.WriteLine("PASS: admin key creation, persistence, invalid-key refusal and Windows sharing retry");
        }finally{Directory.Delete(root,true);}
    }
}
