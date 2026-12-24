using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using F5.Shared;

/// <summary>Offline provisioning of the public guest scenario and graph trust anchor in an existing server profile.</summary>
internal static class ServerScenarioTrust {
    const string KeyName="guest-scenario-public.xml";
    static void RejectLink(string path){
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Ссылки не поддерживаются.");
    }
    static string ReadKey(string path){
        RejectLink(path);
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length is <1 or >4096)throw new InvalidDataException("Недопустимый размер ключа.");
        var bytes=new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if(stream.ReadByte()!=-1)throw new IOException("Файл изменился.");
        return ReleaseTrust.PublicKey(new UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF'));
    }
    static void CheckProfile(string root){
        if(!Directory.Exists(root)||!File.Exists(Path.Combine(root,F5.Shared.DeviceOpsDefaults.Storage.DatabaseName)))throw new IOException("Не найден существующий профиль F5 Server.");
        for(DirectoryInfo? dir=new DirectoryInfo(root);dir!=null;dir=dir.Parent)RejectLink(dir.FullName);
        RejectLink(Path.Combine(root,F5.Shared.DeviceOpsDefaults.Storage.DatabaseName));
    }
    static string? Current(string root){
        var path=Path.Combine(root,KeyName);
        return File.Exists(path)?ReadKey(path):null;
    }
    static bool Confirmed(string? input,string fingerprint)=>string.Equals(input?.Trim(),fingerprint,StringComparison.OrdinalIgnoreCase);
    // Caller holds the server data lock. Never create an unrelated profile or accept a key from HTTP.
    static void Save(string root,string candidate,string? expected){
        candidate=ReleaseTrust.PublicKey(candidate);
        if(!string.Equals(Current(root),expected,StringComparison.Ordinal))throw new IOException("Действующий ключ изменился.");
        var target=Path.Combine(root,KeyName);
        var temporary=Path.Combine(root,".scenario-key-"+Guid.NewGuid().ToString("N")+".tmp");
        try{
            using(var file=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                file.Write(Encoding.UTF8.GetBytes(candidate));file.Flush(true);
            }
            if(!string.Equals(Current(root),expected,StringComparison.Ordinal))throw new IOException("Действующий ключ изменился.");
            if(expected==null)File.Move(temporary,target,false);
            else{RejectLink(target);File.Move(temporary,target,true);}
            if(Current(root)!=candidate)throw new IOException("Проверка записанного ключа не пройдена.");
        }finally{if(File.Exists(temporary))File.Delete(temporary);}
    }
    /// <summary>Interactive local operation, under the same Windows account and data directory as F5 Server.</summary>
    internal static int Run(){
        if(Console.IsInputRedirected||Console.IsOutputRedirected)return 2;
        try{
            var root=ServerDataSafety.DataDirectory();
            CheckProfile(root);
            var processes=Process.GetProcessesByName("F5.Server");
            try{if(processes.Any(x=>x.Id!=Environment.ProcessId))throw new IOException("Сначала завершите F5 Server.");}
            finally{foreach(var process in processes)process.Dispose();}
            Console.WriteLine("Профиль: "+root);
            Console.WriteLine("Укажите путь к независимо полученному публичному RSA XML лаборатории (не ключ выпуска):");
            var input=Console.ReadLine()?.Trim().Trim('"');
            if(string.IsNullOrWhiteSpace(input))return 2;
            var candidate=ReadKey(input);
            using var locked=ServerDataSafety.Lock(root);
            var old=Current(root);
            var fingerprint=ReleaseTrust.Fingerprint(candidate);
            Console.WriteLine("Текущий SHA-256: "+(old==null?"отсутствует":ReleaseTrust.Fingerprint(old)));
            Console.WriteLine("Замена ключа отключит выдачу сценариев, подписанных прежним ключом. Сравните с независимым источником и введите подтверждённый SHA-256 полностью:");
            if(!Confirmed(Console.ReadLine(),fingerprint)){Console.WriteLine("Отменено. Ключ не изменён.");return 2;}
            Save(root,candidate,old);
            Console.WriteLine("Открытый ключ установлен. Запустите F5 Server и проверьте отпечаток в библиотеке сценариев.");
            return 0;
        }catch(Exception e){Console.Error.WriteLine("Установка ключа не подтверждена: "+e.GetType().Name+". Проверьте профиль, формат, права и состояние сервера.");return 1;}
        finally{Console.WriteLine("Нажмите Enter, чтобы закрыть окно.");Console.ReadLine();}
    }
    internal static void SelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-server-trust-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try{
            using var a=RSA.Create(3072);using var b=RSA.Create(3072);
            var first=a.ToXmlString(false);var next=b.ToXmlString(false);
            if(Confirmed("wrong",ReleaseTrust.Fingerprint(first))||!Confirmed(ReleaseTrust.Fingerprint(first),ReleaseTrust.Fingerprint(first)))throw new Exception("Confirmation contract failed.");
            bool rejected=false;try{CheckProfile(root);}catch(IOException){rejected=true;}if(!rejected)throw new Exception("Unknown profile accepted.");
            File.WriteAllText(Path.Combine(root,F5.Shared.DeviceOpsDefaults.Storage.DatabaseName),"test fixture");
            using(var locked=ServerDataSafety.Lock(root)){
                Save(root,first,null);if(Current(root)!=first)throw new Exception("Initial key missing.");
                rejected=false;try{Save(root,next,null);}catch(IOException){rejected=true;}if(!rejected||Current(root)!=first)throw new Exception("Unexpected overwrite.");
                rejected=false;try{Save(root,b.ToXmlString(true),first);}catch(InvalidDataException){rejected=true;}if(!rejected||Current(root)!=first)throw new Exception("Private key accepted.");
                Save(root,next,first);if(Current(root)!=next)throw new Exception("Rotation failed.");
            }
            Console.WriteLine("PASS: offline server scenario trust, confirmation, public-only input and guarded replacement");
        }finally{Directory.Delete(root,true);}
    }
}
