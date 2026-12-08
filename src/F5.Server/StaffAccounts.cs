using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

// Named, limited staff accounts. Existing owner key remains independent.
internal sealed class StaffAccounts {
    readonly Database database;
    const int Iterations=600000;
    static readonly byte[] DummySalt=RandomNumberGenerator.GetBytes(32);
    static readonly Regex LoginPattern=new(@"^[a-z0-9][a-z0-9_.-]{2,39}$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    internal record Account(string Id,string Login,string Name,string Role,bool Enabled,int Revision);
    internal record CreateRequest(string Login,string Name,string Role,string Password,bool Confirmed);
    internal record UpdateRequest(string Name,string Role,bool Enabled,string? Password,int ExpectedRevision,bool Confirmed);
    internal record LoginRequest(string Login,string Password);
    internal StaffAccounts(Database db){
        database=db;using var c=db.Open();
        Database.Execute(c,null,"CREATE TABLE IF NOT EXISTS staff_accounts(id TEXT PRIMARY KEY NOT NULL,login TEXT UNIQUE NOT NULL,name TEXT NOT NULL,role TEXT NOT NULL,enabled INTEGER NOT NULL,revision INTEGER NOT NULL,salt TEXT NOT NULL,hash TEXT NOT NULL);");
    }
    static string Normalize(string? login)=>(login??"").Trim().ToLowerInvariant();
    static bool Role(string? role)=>role is "operator" or "viewer";
    static bool Password(string? value)=>value is {Length:>=12 and <=128}&&!value.Any(char.IsControl);
    static bool Name(string? name)=>name is {Length:>=1 and <=80}&&GuestTickets.CleanName(name)==name;
    static byte[] Hash(string password,byte[] salt)=>Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password),salt,Iterations,HashAlgorithmName.SHA256,32);
    static (string Salt,string Hash) Secret(string password){var salt=RandomNumberGenerator.GetBytes(32);return (Convert.ToHexString(salt),Convert.ToHexString(Hash(password,salt)));}
    static Account Read(Microsoft.Data.Sqlite.SqliteDataReader r)=>new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetInt32(4)!=0,r.GetInt32(5));
    const string Columns="id,login,name,role,enabled,revision";
    internal Account[] List(){
        using var c=database.Open();using var cmd=Database.Command(c,null,"SELECT "+Columns+" FROM staff_accounts ORDER BY login");using var reader=cmd.ExecuteReader();
        var rows=new List<Account>();while(reader.Read())rows.Add(Read(reader));return rows.ToArray();
    }
    internal Account? Authenticate(LoginRequest req){
        var login=Normalize(req.Login);var pass=req.Password;
        if(login.Length>40||!Password(pass))return null;
        Account? row=null;byte[] salt=DummySalt,expected=new byte[32];
        using(var c=database.Open())using(var cmd=Database.Command(c,null,"SELECT "+Columns+",salt,hash FROM staff_accounts WHERE login=$login",("$login",login)))using(var reader=cmd.ExecuteReader()){
            if(reader.Read()){row=Read(reader);salt=Convert.FromHexString(reader.GetString(6));expected=Convert.FromHexString(reader.GetString(7));}
        }
        var actual=Hash(pass,salt);return CryptographicOperations.FixedTimeEquals(actual,expected)&&row is {Enabled:true}&&Role(row.Role)?row:null;
    }
    internal IResult Create(CreateRequest req){
        var login=Normalize(req.Login);
        if(!req.Confirmed||login.Length>40||!LoginPattern.IsMatch(login)||!Name(req.Name)||!Role(req.Role)||!Password(req.Password))return Results.BadRequest(new{error="Логин 3–40 латинских символов, имя, роль и пароль 12–128 символов обязательны."});
        using var c=database.Open();using var t=c.BeginTransaction();
        using(var count=Database.Command(c,t,"SELECT COUNT(*) FROM staff_accounts"))if(Convert.ToInt32(count.ExecuteScalar())>=100)return Results.Conflict(new{error="Достигнут лимит 100 аккаунтов."});
        var row=new Account(Guid.NewGuid().ToString("N"),login,req.Name,req.Role,true,1);var secret=Secret(req.Password);
        if(Database.Execute(c,t,"INSERT OR IGNORE INTO staff_accounts(id,login,name,role,enabled,revision,salt,hash) VALUES($id,$login,$name,$role,1,1,$salt,$hash)",("$id",row.Id),("$login",login),("$name",row.Name),("$role",row.Role),("$salt",secret.Salt),("$hash",secret.Hash))!=1)return Results.Conflict(new{error="Логин уже занят."});
        t.Commit();return Results.Ok(row);
    }
    internal IResult Update(string id,UpdateRequest req,Action revoke){
        if(!Guid.TryParseExact(id,"N",out _)||!req.Confirmed||!Name(req.Name)||!Role(req.Role)||req.ExpectedRevision<1||req.Password!=null&&!Password(req.Password))return Results.BadRequest(new{error="Проверьте имя, роль, пароль и подтверждение."});
        (string Salt,string Hash)? secret=req.Password==null?null:Secret(req.Password);
        using var c=database.Open();using var t=c.BeginTransaction();
        if(Database.Execute(c,t,"UPDATE staff_accounts SET name=$name,role=$role,enabled=$enabled,revision=revision+1,salt=COALESCE($salt,salt),hash=COALESCE($hash,hash) WHERE id=$id AND revision=$revision",("$name",req.Name),("$role",req.Role),("$enabled",req.Enabled?1:0),("$salt",secret?.Salt),("$hash",secret?.Hash),("$id",id),("$revision",req.ExpectedRevision))!=1)return Results.Conflict(new{error="Аккаунт изменён или не найден. Обновите список."});
        t.Commit();revoke();return Results.NoContent();
    }
}
