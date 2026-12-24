using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

// Personal admins and the designated owner share credentials policy. Owner-only actions check the setup receipt.
internal sealed class AdminAccounts {
    internal sealed record Account(string Id,string Login,string Name,string Salt,string Hash,long? TelegramId,bool Disabled=false,Workspace? Workspace=null);
    internal sealed record Workspace(string Layout,string SimpleLayout,bool Simple,bool Cards,string[] Order);
    internal sealed record Credentials(string Login,string Password,string? Name=null);
    internal sealed record PasswordChange(string CurrentPassword,string NewPassword);
    internal sealed record PasswordReset(string NewPassword,bool Confirm);
    readonly object gate=new();
    readonly string file;
    Account[] rows;
    readonly Dictionary<string,int> attempts=new(StringComparer.Ordinal);
    DateTimeOffset window=DateTimeOffset.UtcNow;
    int totalAttempts;
    const int Iterations=600_000;
    static readonly byte[] DummySalt=new byte[32];
    internal AdminAccounts(string dataDir,Database? legacy=null){
        file=Path.Combine(dataDir,"admin-accounts.json");
        rows=File.Exists(file)?JsonSerializer.Deserialize<Account[]>(File.ReadAllText(file))??throw new InvalidDataException("Нет данных аккаунтов."): [];
        if(!File.Exists(file)&&legacy!=null){
            using var c=legacy.Open();using var exists=Database.Command(c,null,"SELECT 1 FROM sqlite_master WHERE type='table' AND name='staff_accounts'");
            if(exists.ExecuteScalar()!=null){
                using var cmd=Database.Command(c,null,"SELECT id,login,name,salt,hash,enabled FROM staff_accounts ORDER BY login");
                using var reader=cmd.ExecuteReader();var imported=new List<Account>();
                while(reader.Read()){
                    var id=reader.GetString(0);var login=reader.GetString(1);var name=reader.GetString(2);var salt=reader.GetString(3);var hash=reader.GetString(4);
                    if(!Guid.TryParseExact(id,"N",out _)||Normalize(login)!=login||!ValidName(name)||Convert.FromHexString(salt).Length!=32||Convert.FromHexString(hash).Length!=32||imported.Count>=100)throw new InvalidDataException("Некорректный прежний аккаунт; требуется ручная миграция.");
                    imported.Add(new(id,login,name,salt,hash,null,reader.GetInt32(5)==0));
                }
                Save(imported.ToArray()); // Empty migration is also final; never re-import a stale legacy table.
            }
        }
        ValidateRows(rows);
    }
    static string? Normalize(string? login)=>login!=null&&Regex.IsMatch(login,@"\A[A-Za-z0-9_.-]{3,48}\z")?login.ToLowerInvariant():null;
    static bool ValidName(string? name)=>name is {Length:>=1 and <=80}&&GuestTickets.CleanName(name)==name;
    static void ValidateRows(Account[] values){
        if(values.Length>100||values.Any(x=>x==null||!Guid.TryParseExact(x.Id,"N",out _)||string.IsNullOrEmpty(x.Login)||Normalize(x.Login)!=x.Login||!ValidName(x.Name)||x.Salt is not {Length:64}||!x.Salt.All(Uri.IsHexDigit)||x.Hash is not {Length:64}||!x.Hash.All(Uri.IsHexDigit)||x.TelegramId is <=0 or >4503599627370495)||values.Select(x=>x.Id).Distinct().Count()!=values.Length||values.Select(x=>x.Login).Distinct().Count()!=values.Length||values.Where(x=>x.TelegramId!=null).GroupBy(x=>x.TelegramId).Any(g=>g.Count()>1))throw new InvalidDataException("Некорректное хранилище аккаунтов. Требуется восстановление из резервной копии.");
    }
    const int MinPasswordLength=6, MaxPasswordLength=128;
    internal static string PasswordRange=>$"{MinPasswordLength}–{MaxPasswordLength} символов";
    internal static bool ValidPassword(string? password)=>password is {Length:>=MinPasswordLength and <=MaxPasswordLength};
    static byte[] Hash(string password,byte[] salt)=>Rfc2898DeriveBytes.Pbkdf2(password,salt,Iterations,HashAlgorithmName.SHA256,32);
    internal bool AllowAttempt(HttpContext ctx){
        var source=ctx.Connection.RemoteIpAddress?.ToString()??"unknown";
        lock(gate){
            var now=DateTimeOffset.UtcNow;
            if(now-window>=TimeSpan.FromMinutes(1)){attempts.Clear();totalAttempts=0;window=now;}
            if(totalAttempts>=60||attempts.GetValueOrDefault(source)>=10)return false;
            attempts[source]=attempts.GetValueOrDefault(source)+1;totalAttempts++;return true;
        }
    }
    void Save(Account[] next){
        ValidateRows(next);
        var temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(stream,next);stream.Flush(true);}
            File.Move(temp,file,true);rows=next;
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
    internal bool SetWorkspace(string id,Workspace value){
        static bool ValidLayout(string? layout)=>layout is "overview" or "hall" or "duty";
        if(!ValidLayout(value.Layout)||!ValidLayout(value.SimpleLayout)||value.Order is not {Length:<=2000}
            ||value.Order.Any(key=>!Guid.TryParseExact(key,"N",out _))
            ||value.Order.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=value.Order.Length)return false;
        lock(gate){
            var account=rows.FirstOrDefault(x=>x.Id==id&&!x.Disabled);
            if(account==null)return false;
            if(account.Workspace is {} existing&&existing.Order.SequenceEqual(value.Order)
                &&existing==value with{Order=existing.Order})return true;
            Save(rows.Select(x=>x.Id==id?x with{Workspace=value}:x).ToArray());
            return true;
        }
    }
    internal Account? FindTelegram(long id){lock(gate)return rows.FirstOrDefault(x=>x.TelegramId==id&&!x.Disabled);}
    internal Account? Authenticate(Credentials? input){
        var login=Normalize(input?.Login);
        if(login==null||input==null||!ValidPassword(input.Password))return null;
        Account? account;lock(gate)account=rows.FirstOrDefault(x=>x.Login==login);
        var actual=Hash(input.Password,account==null?DummySalt:Convert.FromHexString(account.Salt));
        return account!=null&&!account.Disabled&&CryptographicOperations.FixedTimeEquals(actual,Convert.FromHexString(account.Hash))?account:null;
    }
    internal Account? Create(Credentials? input,long? telegramId=null){
        var login=Normalize(input?.Login);var name=input?.Name?.Trim();
        if(login==null||input==null||!ValidPassword(input.Password)||!ValidName(name)||telegramId is <=0 or >4503599627370495)return null;
        var salt=RandomNumberGenerator.GetBytes(32);
        var account=new Account(Guid.NewGuid().ToString("N"),login,name!,Convert.ToHexString(salt),Convert.ToHexString(Hash(input.Password,salt)),telegramId);
        lock(gate){
            if(rows.Length>=100||rows.Any(x=>x.Login==login||telegramId!=null&&x.TelegramId==telegramId))return null;
            Save([..rows,account]);return account;
        }
    }
    /// <summary>Готовит хеш пароля для временного приглашения, не добавляя аккаунт в хранилище.</summary>
    internal Account? PrepareInvitation(Credentials? input){
        var login=Normalize(input?.Login);var name=input?.Name?.Trim();
        if(login==null||input==null||!ValidPassword(input.Password)||!ValidName(name))return null;
        lock(gate){if(rows.Length>=100||rows.Any(x=>x.Login==login))return null;}
        var salt=RandomNumberGenerator.GetBytes(32);
        return new(Guid.NewGuid().ToString("N"),login,name!,Convert.ToHexString(salt),Convert.ToHexString(Hash(input.Password,salt)),null,true);
    }
    internal bool TelegramInUse(long id){lock(gate)return rows.Any(x=>x.TelegramId==id);}
    /// <summary>Активирует новый аккаунт только после проверенного Telegram и сохранения допуска бота.
    /// Callback вызывается под блокировкой аккаунтов; вызывающий уже владеет блокировкой записи бота.</summary>
    internal Account? ActivateInvitation(Account draft,long telegramId,Action persistBotAccess){
        if(!draft.Disabled||draft.TelegramId!=null||telegramId is <=0 or >4503599627370495)return null;
        lock(gate){
            if(rows.Length>=100||rows.Any(x=>x.Id==draft.Id||x.Login==draft.Login||x.TelegramId==telegramId))return null;
            var account=draft with{TelegramId=telegramId,Disabled=false};
            var next=rows.Append(account).ToArray();ValidateRows(next);
            // If account storage fails after bot access was saved, the unused entry has no
            // active account and cannot authorize commands or alerts.
            persistBotAccess();Save(next);return account;
        }
    }
    /// <summary>Создаёт первый аккаунт только в пустом хранилище; для мастера первого запуска.</summary>
    internal Account? CreateFirst(Credentials? input){
        lock(gate){
            if(rows.Length!=0)return null;
            return Create(input);
        }
    }
    internal Account? Link(Credentials? input,long telegramId){
        if(telegramId is <=0 or >4503599627370495)return null;
        var account=Authenticate(input);if(account==null)return null;
        lock(gate){
            var current=rows.FirstOrDefault(x=>x.Id==account.Id);
            if(current==null||current.Disabled||current.Hash!=account.Hash||current.TelegramId!=null&&current.TelegramId!=telegramId||rows.Any(x=>x.TelegramId==telegramId&&x.Id!=current.Id))return null;
            if(current.TelegramId==telegramId)return current;
            var linked=current with{TelegramId=telegramId};
            Save(rows.Select(x=>x.Id==linked.Id?linked:x).ToArray());return linked;
        }
    }
    internal Account? FindActive(string id){lock(gate)return rows.FirstOrDefault(x=>x.Id==id&&!x.Disabled);}
    internal bool IsCurrent(Account account){lock(gate)return rows.Any(x=>x.Id==account.Id&&!x.Disabled&&x.Hash==account.Hash);}
    internal bool ChangePassword(string id,PasswordChange? req){
        var current=FindActive(id);
        if(current==null||req==null||!ValidPassword(req.NewPassword)||!ValidPassword(req.CurrentPassword))return false;
        if(!CryptographicOperations.FixedTimeEquals(Hash(req.CurrentPassword,Convert.FromHexString(current.Salt)),Convert.FromHexString(current.Hash)))return false;
        return WritePassword(id,req.NewPassword,current.Hash);
    }
    internal bool ResetPassword(string id,PasswordReset? req)=>req!=null&&req.Confirm&&ValidPassword(req.NewPassword)&&WritePassword(id,req.NewPassword,null);
    bool WritePassword(string id,string password,string? expectedHash){
        var salt=RandomNumberGenerator.GetBytes(32);var hash=Convert.ToHexString(Hash(password,salt));
        lock(gate){
            var current=rows.FirstOrDefault(x=>x.Id==id);
            if(current==null||expectedHash!=null&&(current.Disabled||current.Hash!=expectedHash))return false;
            Save(rows.Select(x=>x.Id==id?x with{Salt=Convert.ToHexString(salt),Hash=hash}:x).ToArray());return true;
        }
    }
    // An authenticated local administrator may explicitly bind an invited Telegram ID.
    internal bool BindInvitedTelegram(string id,long telegramId){
        if(telegramId is <=0 or >4503599627370495)return false;
        lock(gate){
            var current=rows.FirstOrDefault(x=>x.Id==id&&!x.Disabled);
            if(current==null||current.TelegramId!=null&&current.TelegramId!=telegramId||rows.Any(x=>x.Id!=id&&x.TelegramId==telegramId))return false;
            if(current.TelegramId==telegramId)return true;
            Save(rows.Select(x=>x.Id==id?x with{TelegramId=telegramId}:x).ToArray());return true;
        }
    }
    internal bool UnlinkTelegram(string id,long oldId){
        lock(gate){
            var current=rows.FirstOrDefault(x=>x.Id==id);
            if(current==null||current.TelegramId!=oldId)return false;
            Save(rows.Select(x=>x.Id==id?x with{TelegramId=null}:x).ToArray());return true;
        }
    }
    internal bool IsActive(string id){lock(gate)return rows.Any(x=>x.Id==id&&!x.Disabled);}
    internal bool SetEnabled(string id,bool enabled){
        lock(gate){
            var account=rows.FirstOrDefault(x=>x.Id==id);if(account==null)return false;
            if(account.Disabled==!enabled)return true;
            Save(rows.Select(x=>x.Id==id?x with{Disabled=!enabled}:x).ToArray());return true;
        }
    }
    internal static void SelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-admin-migration-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try{
            var legacy=new Database(root);var salt=RandomNumberGenerator.GetBytes(32);const string password="Migration-test-12345";var hash=Convert.ToHexString(Hash(password,salt));var active=Guid.NewGuid().ToString("N");var disabled=Guid.NewGuid().ToString("N");
            using(var c=legacy.Open()){
                Database.Execute(c,null,"CREATE TABLE staff_accounts(id TEXT PRIMARY KEY,login TEXT UNIQUE,name TEXT,role TEXT,enabled INTEGER,revision INTEGER,salt TEXT,hash TEXT)");
                foreach(var row in new[]{(active,"old-operator",1),(disabled,"old-viewer",0)})Database.Execute(c,null,"INSERT INTO staff_accounts VALUES($id,$login,$name,\'operator\',$enabled,1,$salt,$hash)",("$id",row.Item1),("$login",row.Item2),("$name",row.Item2),("$enabled",row.Item3),("$salt",Convert.ToHexString(salt)),("$hash",hash));
            }
            void Assert(bool ok){if(!ok)throw new InvalidOperationException("Admin account migration contract failed");}
            Assert(!ValidPassword(null)&&!ValidPassword("short")&&ValidPassword("шесть!")&&
                ValidPassword(new string('p',128))&&!ValidPassword(new string('p',129)));
            var accounts=new AdminAccounts(root,legacy);Assert(accounts.Authenticate(new("old-operator",password))?.Id==active);Assert(accounts.Authenticate(new("old-viewer",password))==null);Assert(accounts.List().Length==2);
            Assert(accounts.Link(new("old-operator",password),123456)?.Id==active);Assert(accounts.SetEnabled(active,false));
            var restored=new AdminAccounts(root,legacy);Assert(restored.Authenticate(new("old-operator",password))==null);Assert(restored.SetEnabled(active,true));Assert(restored.FindTelegram(123456)?.Id==active);
            Assert(!restored.BindInvitedTelegram(active,456789)&&restored.BindInvitedTelegram(active,123456)&&!restored.BindInvitedTelegram(disabled,123456));
            Assert(restored.Create(new("bad-name",password,"Test\nName"))==null);Assert(restored.Create(new("bad-id",password,"Test"),-1)==null);
            var invalid=Path.Combine(root,"invalid");Directory.CreateDirectory(invalid);File.WriteAllText(Path.Combine(invalid,"admin-accounts.json"),JsonSerializer.Serialize(new[]{restored.FindActive(active),restored.FindActive(active)}));
            bool rejected=false;try{_ = new AdminAccounts(invalid);}catch(InvalidDataException){rejected=true;}Assert(rejected);
            Console.WriteLine("PASS: legacy staff account migration, stable IDs, password hashes, disabled state, Telegram binding, invalid store rejection");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(root,true);}
    }
    internal object[] List(){lock(gate)return rows.Select(x=>(object)new{x.Id,x.Login,x.Name,x.TelegramId,enabled=!x.Disabled,role="admin"}).ToArray();}
}
