using F5.AgentInternal;
using F5.Shared;
using System.Security.Principal;
using System.Text.Json;

static class ManagedEnrollment {
    static string Source=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-AgentEnrollment","enrollment.json");
    internal static void Import(string folder)=>ImportFrom(folder,Source);
    static void ImportFrom(string folder,string path){
        if(!File.Exists(path))return;
        if(new FileInfo(path).Length>8192)throw new InvalidDataException("Регистрация слишком большая");
        using var doc=JsonDocument.Parse(File.ReadAllText(path));var e=doc.RootElement;
        using var identity=WindowsIdentity.GetCurrent();
        if(e.GetProperty("schema").GetInt32()!=1||e.GetProperty("role").GetString()!="agent"||!string.Equals(e.GetProperty("machine").GetString(),Environment.MachineName,StringComparison.OrdinalIgnoreCase)||e.GetProperty("userSid").GetString()!=identity.User?.Value||e.GetProperty("expiresUtc").GetDateTimeOffset()<=DateTimeOffset.UtcNow)throw new InvalidDataException("Регистрация не соответствует пользователю, ПК или сроку действия");
        var server=e.GetProperty("server").GetString();var id=e.GetProperty("id").GetString();var token=e.GetProperty("token").GetString();
        if(!Uri.TryCreate(server,UriKind.Absolute,out var uri)||uri.Scheme!="https"||uri.IsLoopback||uri.AbsolutePath!="/"||uri.UserInfo.Length!=0||uri.Query.Length!=0||uri.Fragment.Length!=0||!Guid.TryParseExact(id,"N",out _)||token is not {Length:64}||!token.All(Uri.IsHexDigit))throw new InvalidDataException("Некорректная регистрация");
        var pin=e.TryGetProperty("tlsPin",out var trust)?trust.GetString():null;if(!LocalTls.ValidPin(pin))throw new InvalidDataException("Invalid server TLS pin");
        var settings=Path.Combine(folder,AgentDefaults.Files.Settings);var expected=new Settings(uri.GetLeftPart(UriPartial.Authority),id!,token,pin);
        Save(settings,expected,e.TryGetProperty("previousId",out var prior)?prior.GetString():null,
            e.TryGetProperty("replaceManaged",out var replace)&&replace.ValueKind==JsonValueKind.True);
        // Settings are already committed. A transient delete failure must not block heartbeat.
        try{File.Delete(path);}catch(IOException){}catch(UnauthorizedAccessException){}
    }

    static void Save(string settings,Settings expected,string? previousId,bool replaceManaged=false){
        var replace=File.Exists(settings);
        if(replace){
            if((File.GetAttributes(settings)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Недопустимая ссылка на файл регистрации.");
            var current=JsonSerializer.Deserialize<Settings>(File.ReadAllText(settings));
            if(current==expected)return;
            // A failed reinstall can leave the user several grants behind Service.
            // Only an explicit managed replacement for this SID, authority and TLS pin may reconcile it.
            bool sameStation=replaceManaged&&current!=null&&Guid.TryParseExact(current.Id,"N",out _)&&
                current.Id!=expected.Id&&expected.TlsPin!=null&&LocalTls.ValidPin(expected.TlsPin)&&
                string.Equals(current.TlsPin,expected.TlsPin,StringComparison.OrdinalIgnoreCase)&&
                string.Equals(current.Server,expected.Server,StringComparison.OrdinalIgnoreCase);
            if(!sameStation&&(!Guid.TryParseExact(previousId,"N",out _)||current?.Id!=previousId||previousId==expected.Id))
                throw new InvalidDataException("У пользователя уже есть другое подключение. Требуется ручная проверка.");
        }
        var temp=settings+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            File.WriteAllText(temp,JsonSerializer.Serialize(expected));
            if(replace)File.Replace(temp,settings,settings+".previous-"+Guid.NewGuid().ToString("N"));
            else File.Move(temp,settings);
        }finally{File.Delete(temp);}
    }

    internal static void SelfTest(){
        var dir=Directory.CreateTempSubdirectory("f5-user-import-");
        try{
            var path=Path.Combine(dir.FullName,AgentDefaults.Files.Settings);
            var first=new Settings("https://old.example",Guid.NewGuid().ToString("N"),new string('A',64));
            var next=new Settings("https://new.example",Guid.NewGuid().ToString("N"),new string('B',64));
            Save(path,first,null);Save(path,first,null);
            foreach(var wrong in new[]{null,"",next.Id}){
                try{Save(path,next,wrong);throw new Exception("Unrelated connection replaced");}catch(InvalidDataException){}
            }
            Save(path,next,first.Id);
            if(JsonSerializer.Deserialize<Settings>(File.ReadAllText(path))!=next||
                JsonSerializer.Deserialize<Settings>(File.ReadAllText(dir.GetFiles(AgentDefaults.Files.PreviousSettings).Single().FullName))!=first)
                throw new Exception("User registration recovery failed");
            var pinned=next with{TlsPin=new string('A',64)};
            File.WriteAllText(path,JsonSerializer.Serialize(pinned));
            var retry=pinned with{Id=Guid.NewGuid().ToString("N"),Token=new string('C',64)};
            foreach(var other in new[]{retry with{Server=first.Server},retry with{TlsPin=new string('D',64)},retry with{TlsPin=null}}){
                try{Save(path,other,first.Id,true);throw new Exception("Foreign managed registration accepted");}catch(InvalidDataException){}
            }
            try{Save(path,retry,first.Id);throw new Exception("Implicit replacement accepted");}catch(InvalidDataException){}
            using var identity=WindowsIdentity.GetCurrent();
            var grant=Path.Combine(dir.FullName,"enrollment.json");
            var entry=new{schema=1,role="agent",replaceManaged=true,previousId=first.Id,machine=Environment.MachineName,
                userSid=identity.User!.Value,expiresUtc=DateTimeOffset.UtcNow.AddMinutes(2),
                server=retry.Server+"/",id=retry.Id,token=retry.Token,tlsPin=retry.TlsPin};
            File.WriteAllText(grant,JsonSerializer.Serialize(entry with{userSid="invalid"}));
            try{ImportFrom(dir.FullName,grant);throw new Exception("Foreign SID accepted");}catch(InvalidDataException){}
            for(int attempt=0;attempt<2;attempt++){
                File.WriteAllText(grant,JsonSerializer.Serialize(entry));
                ImportFrom(dir.FullName,grant);
                if(File.Exists(grant))throw new Exception("Registration not consumed");
            }
            if(JsonSerializer.Deserialize<Settings>(File.ReadAllText(path))!=retry||dir.GetFiles(AgentDefaults.Files.PreviousSettings).Length!=2)
                throw new Exception("Managed retry or idempotency failed");
            Console.WriteLine("PASS: authorized client replacement, profile backup and unrelated account guard");
        }finally{dir.Delete(true);}
    }
}
