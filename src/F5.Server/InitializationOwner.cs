using System.Security.Cryptography;

/// <summary>Сохраняемый выбор единственного владельца до завершения мастера.
/// Не содержит пароля или верификатора. При миграции требует действующие личные реквизиты.</summary>
internal sealed class InitializationOwner(Database database,AdminAccounts accounts,ServerInitialization initialization){
    const string Key="initialization-owner:v1";
    readonly object gate=new();
    sealed record Selection(string OwnerId);
    internal sealed record OwnerView(string Id,string Login,string Name,bool TelegramLinked);
    static OwnerView View(AdminAccounts.Account a)=>new(a.Id,a.Login,a.Name,a.TelegramId!=null);
    string? ReadId(){
        using var c=database.Open();using var cmd=Database.Command(c,null,"SELECT payload FROM settings WHERE id=$id",("$id",Key));
        if(cmd.ExecuteScalar() is not string json)return null;
        var saved=Database.Decode<Selection>(json);
        if(!Guid.TryParseExact(saved.OwnerId,"N",out _))throw new InvalidDataException("Invalid initialization owner selection");
        return saved.OwnerId;
    }
    internal OwnerView? Current(){lock(gate){
        var id=ReadId();
        if(id==null)return null;
        return View(accounts.FindActive(id)??throw new InvalidDataException("Selected owner account is missing or disabled"));
    }}
    /// <summary>При чистой установке создаёт первый аккаунт; при миграции выбирает существующий.
    /// Выбор нельзя изменить через повторный запуск мастера.</summary>
    internal OwnerView? Select(AdminAccounts.Credentials? credentials,bool confirmExisting){
        lock(gate){
            if(initialization.Read()!=null||credentials==null)return null;
            var id=ReadId();
            if(id!=null){
                var current=accounts.Authenticate(credentials);
                return current?.Id==id?View(current):null;
            }
            AdminAccounts.Account? owner;
            if(confirmExisting)owner=accounts.Authenticate(credentials);
            else owner=accounts.CreateFirst(credentials);
            if(owner==null||!accounts.IsCurrent(owner))return null;
            using var c=database.Open();using var t=c.BeginTransaction();
            // The account file is written before the selection. If interrupted here,
            // retry with explicit existing-account confirmation and the original password.
            // Never replace an account to recover this intermediate state.
            var changed=Database.Execute(c,t,"INSERT OR IGNORE INTO settings(id,payload) VALUES($id,$p)",("$id",Key),("$p",Database.Json(new Selection(owner.Id))));
            if(changed!=1)return null;
            t.Commit();return View(owner);
        }
    }
    internal static void SelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-setup-owner-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try{
            var db=new Database(root);var accounts=new AdminAccounts(root);var init=new ServerInitialization(root);
            var selection=new InitializationOwner(db,accounts,init);
            var creds=new AdminAccounts.Credentials("owner","Fixture-password-123","Owner");
            if(selection.Current()!=null||selection.Select(creds,true)!=null)throw new Exception("Fresh setup adopted missing owner");
            var owner=selection.Select(creds,false)??throw new Exception("First owner not created");
            var other=new AdminAccounts.Credentials("other","Fixture-password-456","Other");
            if(selection.Select(other,false)!=null||accounts.List().Length!=1)throw new Exception("Second owner created");
            var reopened=new InitializationOwner(new Database(root),new AdminAccounts(root),init);
            if(reopened.Current()!=owner||reopened.Select(creds,false)!=owner||reopened.Select(creds with{Password="Wrong-password-123"},true)!=null)
                throw new Exception("Owner retry changed account or accepted wrong password");
            var migration=Path.Combine(root,"migration");var migratedDb=new Database(migration);var migratedAccounts=new AdminAccounts(migration);
            var existing=migratedAccounts.Create(other)??throw new Exception("Migration fixture failed");
            var migrated=new InitializationOwner(migratedDb,migratedAccounts,new ServerInitialization(migration));
            if(migrated.Select(creds,false)!=null||migrated.Select(other,false)!=null||migratedAccounts.List().Length!=1)
                throw new Exception("Migration implicitly replaced existing owner");
            if(migrated.Select(other,true)?.Id!=existing.Id||migratedAccounts.Authenticate(other)?.Id!=existing.Id)
                throw new Exception("Explicit migration did not preserve account identity");
            Console.WriteLine("PASS: initial owner creation, restart, password verification and explicit legacy migration");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(root,true);}
    }
}
