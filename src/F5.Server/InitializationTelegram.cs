using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

/// <summary>Одноразовое подтверждение личного Telegram старшего администратора.
/// Только единственный polling worker передаёт сюда подлинные обновления Bot API.
/// Не принимает Telegram ID как доказательство от HTTP-клиента.</summary>
internal sealed class InitializationTelegram(ServerInitialization initialization,InitializationOwner owner,AdminAccounts accounts,TimeProvider? clock=null,Database? database=null){
    readonly object gate=new();
    readonly TimeProvider time=clock??TimeProvider.System;
    static readonly TimeSpan Lifetime=TimeSpan.FromMinutes(10);
    sealed record Pending(string Id,string OwnerId,long BotId,byte[] Hash,long? ExpectedId,string? ExpectedUsername,DateTimeOffset Issued,DateTimeOffset Expires,Candidate? Candidate=null,bool Delivered=false);
    Pending? pending;
    const string ProofKey="initialization-telegram:v1";
    internal sealed record VerifiedLink(string OwnerId,long BotId,long UserId,DateTimeOffset ConfirmedUtc);
    internal sealed record Challenge(string Id,string Command,DateTimeOffset Expires);
    internal sealed record Candidate(string ChallengeId,long BotId,long UserId,string? Username);
    internal sealed record Status(string Id,DateTimeOffset Expires,long? UserId,string? Username,bool Delivered);
    static bool ValidId(long id)=>id is >0 and <=4503599627370495;
    static byte[] Hash(string code)=>SHA256.HashData(Encoding.UTF8.GetBytes(code));
    DateTimeOffset Now=>time.GetUtcNow();
    string? CurrentOwner()=>initialization.Read()?.OwnerId??owner.Current()?.Id;
    bool Current(Pending p)=>Now<p.Expires&&CurrentOwner()==p.OwnerId;
    /// <summary>Вызывается только после авторизации мастера и проверки текущего бота через getMe.</summary>
    internal Challenge? Begin(long botId,string? target){
        lock(gate){
            var selected=CurrentOwner();if(selected==null||!ValidId(botId))return null;
            var account=accounts.FindActive(selected);if(account==null)return null;
            long? expectedId=null;string? expectedUsername=null;
            var input=target?.Trim()??"";
            if(long.TryParse(input,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var number)&&ValidId(number))expectedId=number;
            else if(Regex.IsMatch(input,@"\A@[A-Za-z0-9_]{5,32}\z"))expectedUsername=input[1..];
            else if(input.Length!=0)return null;
            if(account.TelegramId is {} linked){
                if(expectedId!=null&&expectedId!=linked)return null;
                expectedId=linked; // migration cannot silently replace an existing verified identity
            }
            var code=Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            var now=Now;var id=Guid.NewGuid().ToString("N");
            pending=new(id,selected,botId,Hash(code),expectedId,expectedUsername,now,now+Lifetime);
            return new(id,"/start "+code,now+Lifetime);
        }
    }
    // A code is consumed once a matching private message is accepted. Delivery is a
    // separate result: only a successful sendMessage permits local confirmation.
    internal Candidate? Observe(long botId,JsonElement message){
        if(!PrivateMessage(message,out var user,out var username,out var sent,out var text))return null;
        if(!text.StartsWith("/start ",StringComparison.Ordinal)||text.Length!=39)return null;
        var code=text[7..];if(!code.All(Uri.IsHexDigit))return null;
        lock(gate){
            if(pending is not {} p||!Current(p)||p.BotId!=botId||p.Candidate!=null||sent<p.Issued.AddSeconds(-1)||sent>Now.AddSeconds(15)||
                p.ExpectedId!=null&&p.ExpectedId!=user||p.ExpectedUsername!=null&&!string.Equals(p.ExpectedUsername,username,StringComparison.OrdinalIgnoreCase)||
                !CryptographicOperations.FixedTimeEquals(Hash(code),p.Hash))return null;
            var account=accounts.FindActive(p.OwnerId);
            if(account==null||account.TelegramId!=null&&account.TelegramId!=user||accounts.FindTelegram(user) is {} other&&other.Id!=p.OwnerId)return null;
            var candidate=new Candidate(p.Id,botId,user,username);
            pending=p with{Candidate=candidate};return candidate;
        }
    }
    internal static bool PrivateMessage(JsonElement m,out long user,out string? username,out DateTimeOffset sent,out string text){
        user=0;username=null;sent=default;text="";
        if(m.ValueKind!=JsonValueKind.Object||!m.TryGetProperty("chat",out var chat)||chat.ValueKind!=JsonValueKind.Object||
            !chat.TryGetProperty("type",out var type)||type.ValueKind!=JsonValueKind.String||type.GetString()!="private"||
            !chat.TryGetProperty("id",out var cid)||cid.ValueKind!=JsonValueKind.Number||!cid.TryGetInt64(out var chatId)||
            !m.TryGetProperty("from",out var from)||from.ValueKind!=JsonValueKind.Object||
            !from.TryGetProperty("id",out var uid)||uid.ValueKind!=JsonValueKind.Number||!uid.TryGetInt64(out user)||!ValidId(user)||chatId!=user||
            !from.TryGetProperty("is_bot",out var isBot)||isBot.ValueKind!=JsonValueKind.False||
            !m.TryGetProperty("date",out var date)||date.ValueKind!=JsonValueKind.Number||!date.TryGetInt64(out var epoch)||epoch<0||epoch>253402300799||
            !m.TryGetProperty("text",out var body)||body.ValueKind!=JsonValueKind.String)return false;
        sent=DateTimeOffset.FromUnixTimeSeconds(epoch);text=body.GetString()??"";
        if(from.TryGetProperty("username",out var name)&&name.ValueKind==JsonValueKind.String){
            var value=name.GetString();if(value!=null&&Regex.IsMatch(value,@"\A[A-Za-z0-9_]{5,32}\z"))username=value;
        }
        return true;
    }
    internal bool MarkDelivered(Candidate candidate){
        lock(gate){
            if(pending is not {} p||!Current(p)||p.Candidate!=candidate)return false;
            pending=p with{Delivered=true};return true;
        }
    }
    internal Status? Read(long currentBotId){
        lock(gate){
            if(pending is not {} p||!Current(p)||p.BotId!=currentBotId)return null;
            return new(p.Id,p.Expires,p.Candidate?.UserId,p.Candidate?.Username,p.Delivered);
        }
    }
    // The local setup user must explicitly confirm the exact candidate. Call from
    // the bot configuration write lock so the bot cannot change during binding.
    internal bool Confirm(long currentBotId,string challengeId,long userId){
        lock(gate){
            if(pending is not {} p||!Current(p)||p.BotId!=currentBotId||p.Id!=challengeId||!p.Delivered||p.Candidate?.UserId!=userId)return false;
            if(!accounts.BindInvitedTelegram(p.OwnerId,userId))return false;
            if(database!=null){
                using var db=database.Open();using var tx=db.BeginTransaction();
                Database.Put(db,tx,"settings",ProofKey,Database.Json(new VerifiedLink(p.OwnerId,p.BotId,userId,Now)));
                tx.Commit();
            }
            pending=null;return true;
        }
    }
    // Persist only the verified identifiers. A previously manually linked ID is not a proof.
    internal VerifiedLink? Verified(long currentBotId){
        lock(gate){
            if(database==null||initialization.Read()!=null)return null;
            using var db=database.Open();using var cmd=Database.Command(db,null,"SELECT payload FROM settings WHERE id=$id",("$id",ProofKey));
            if(cmd.ExecuteScalar() is not string json)return null;
            var proof=Database.Decode<VerifiedLink>(json);
            if(!Guid.TryParseExact(proof.OwnerId,"N",out _)||!ValidId(proof.BotId)||!ValidId(proof.UserId)||proof.ConfirmedUtc==default)
                throw new InvalidDataException("Invalid Telegram setup proof");
            return proof.BotId==currentBotId&&owner.Current()?.Id==proof.OwnerId&&accounts.FindTelegram(proof.UserId)?.Id==proof.OwnerId?proof:null;
        }
    }
    internal void Revoke(){lock(gate)pending=null;}
    sealed class TestClock:TimeProvider{
        internal DateTimeOffset Current=new(2026,1,1,0,0,0,TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow()=>Current;
    }
    internal static void SelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-setup-telegram-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try{
            var init=new ServerInitialization(root);var accounts=new AdminAccounts(root);var owners=new InitializationOwner(new Database(root),accounts,init);
            var selected=owners.Select(new("owner","Fixture-password-123","Owner"),false)??throw new Exception("Owner fixture");
            var clock=new TestClock();var db=new Database(root);var link=new InitializationTelegram(init,owners,accounts,clock,db);
            const long bot=123456,user=123457;
            JsonElement Message(string text,long id=user,long? chatId=null,string type="private",string name="owner_test",bool isBot=false,DateTimeOffset? sent=null)=>
                JsonSerializer.SerializeToElement(new{chat=new{id=chatId??id,type},from=new{id,username=name,is_bot=isBot},date=(sent??clock.Current).ToUnixTimeSeconds(),text});
            var c=link.Begin(bot,"@OWNER_TEST")??throw new Exception("Challenge fixture");
            if(link.Observe(bot+1,Message(c.Command))!=null||link.Observe(bot,Message(c.Command,type:"group"))!=null||
                link.Observe(bot,Message(c.Command,chatId:user+1))!=null||link.Observe(bot,Message(c.Command,name:"other_user"))!=null||
                link.Observe(bot,Message(c.Command,isBot:true))!=null||link.Observe(bot,Message(c.Command,sent:clock.Current.AddMinutes(-1)))!=null)
                throw new Exception("Invalid Telegram update accepted");
            var candidate=link.Observe(bot,Message(c.Command))??throw new Exception("Valid challenge denied");
            if(link.Observe(bot,Message(c.Command))!=null||link.Confirm(bot,c.Id,user)||accounts.FindTelegram(user)!=null)
                throw new Exception("Replay or untested binding accepted");
            if(!link.MarkDelivered(candidate)||link.Confirm(bot+1,c.Id,user)||link.Confirm(bot,c.Id,user+1)||!link.Confirm(bot,c.Id,user)||
                accounts.FindTelegram(user)?.Id!=selected.Id||link.Confirm(bot,c.Id,user))
                throw new Exception("Exact binding/consumption failed");
            var reopened=new InitializationTelegram(init,owners,accounts,clock,new Database(root));
            if(reopened.Verified(bot)?.UserId!=user||reopened.Verified(bot+1)!=null)throw new Exception("Verified Telegram proof did not persist or matched another bot");
            if(link.Begin(bot,(user+1).ToString())!=null)throw new Exception("Migration changed existing Telegram identity");
            c=link.Begin(bot,user.ToString())!;clock.Current+=Lifetime;
            if(link.Observe(bot,Message(c.Command))!=null)throw new Exception("Expired challenge accepted");
            c=link.Begin(bot,user.ToString())!;var next=link.Begin(bot,user.ToString())!;
            if(link.Observe(bot,Message(c.Command))!=null||link.Observe(bot,Message(next.Command))==null)
                throw new Exception("Superseded challenge accepted");
            link.Revoke();if(link.Read(bot)!=null)throw new Exception("Challenge not revoked");
            init.Complete(new ServerInitialization.Evidence("CI",selected.Id,0,0,new string('A',64),new string('B',64),"test",true,true,true,true,false,false,true,Guid.NewGuid().ToString("N"),true));
            var late=link.Begin(bot,user.ToString())??throw new Exception("Post-initialization binding denied");
            var lateCandidate=link.Observe(bot,Message(late.Command))??throw new Exception("Post-initialization challenge denied");
            if(!link.MarkDelivered(lateCandidate)||!link.Confirm(bot,late.Id,user)||!init.IsOwner(selected.Id))throw new Exception("Post-initialization binding failed");
            Console.WriteLine("PASS: verified Telegram owner challenge, private chat, replay, delivery and local confirmation");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(root,true);}
    }
}
