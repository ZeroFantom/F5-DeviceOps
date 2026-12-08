using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

// All accounts have exactly the same privileges. Telegram IDs are verified by TelegramClub.
internal sealed class AdminAccounts {
    internal sealed record Account(string Id,string Login,string Name,string Salt,string Hash,long? TelegramId,bool Disabled=false);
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
                    if(!Guid.TryParseExact(id,"N",out _)||Normalize(login)!=login||name.Length is <1 or >80||Convert.FromHexString(salt).Length!=32||Convert.FromHexString(hash).Length!=32||imported.Count>=100)throw new InvalidDataException("Некорректный прежний аккаунт; требуется ручная миграция.");
                    imported.Add(new(id,login,name,salt,hash,null,reader.GetInt32(5)==0));
                }
                if(imported.Count>0)Save(imported.ToArray());
            }
        }
    }
    static string? Normalize(string? login)=>login!=null&&Regex.IsMatch(login,@"\A[A-Za-z0-9_.-]{3,48}\z")?login.ToLowerInvariant():null;
    static bool ValidPassword(string? password)=>password!=null&&password.Length is >=12 and <=128;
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
        var temp=file+".tmp";
        using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(stream,next);stream.Flush(true);}
        File.Move(temp,file,true);rows=next;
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
        if(login==null||input==null||!ValidPassword(input.Password)||name==null||name.Length is <1 or >80)return null;
        var salt=RandomNumberGenerator.GetBytes(32);
        var account=new Account(Guid.NewGuid().ToString("N"),login,name,Convert.ToHexString(salt),Convert.ToHexString(Hash(input.Password,salt)),telegramId);
        lock(gate){
            if(rows.Length>=100||rows.Any(x=>x.Login==login||telegramId!=null&&x.TelegramId==telegramId))return null;
            Save([..rows,account]);return account;
        }
    }
    internal Account? Link(Credentials? input,long telegramId){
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
    internal object[] List(){lock(gate)return rows.Select(x=>(object)new{x.Id,x.Login,x.Name,x.TelegramId,enabled=!x.Disabled,role="admin"}).ToArray();}
}
