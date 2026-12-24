using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

/// <summary>Приглашения персонала: только владелец, подтверждение личного Telegram через polling,
/// отдельное финальное согласие владельца. Пароль хранится только как хеш временного черновика.
/// Незавершённые приглашения не переживают перезапуск, не создают активных аккаунтов.</summary>
internal sealed class StaffInvitations(ServerInitialization initialization,AdminAccounts accounts,TimeProvider? clock=null){
    readonly object gate=new();
    readonly Dictionary<string,Pending> pending=new(StringComparer.Ordinal);
    readonly TimeProvider time=clock??TimeProvider.System;
    static readonly TimeSpan Lifetime=TimeSpan.FromMinutes(10);
    DateTimeOffset Now=>time.GetUtcNow();
    sealed record Pending(string Id,string OwnerId,long BotId,AdminAccounts.Account Draft,string Target,long? ExpectedId,string? ExpectedUsername,byte[] Hash,DateTimeOffset Issued,DateTimeOffset Expires,Candidate? Candidate=null,bool Delivered=false);
    internal sealed record Request(string Login,string Name,string Password,string Target,bool Confirm);
    internal sealed record Candidate(string Id,long BotId,long UserId,string? Username);
    internal sealed record Challenge(string Id,string Command,DateTimeOffset Expires);
    internal sealed record View(string Id,string Login,string Name,string Target,DateTimeOffset Expires,long? UserId,string? Username,bool Delivered);
    static byte[] Hash(string code)=>SHA256.HashData(Encoding.UTF8.GetBytes(code));
    static bool ValidId(long id)=>id is >0 and <=4503599627370495;
    bool IsOwner(string? actor)=>actor!=null&&initialization.IsOwner(actor)&&accounts.FindActive(actor)!=null;
    void Prune(){foreach(var id in pending.Where(x=>x.Value.Expires<=Now).Select(x=>x.Key).ToArray())pending.Remove(id);}
    internal Challenge? Begin(string? actor,long bot,Request? req){
        if(!IsOwner(actor)||!ValidId(bot)||req?.Confirm!=true)return null;
        var target=req.Target?.Trim()??"";long? expectedId=null;string? username=null;
        if(long.TryParse(target,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var id)&&ValidId(id))expectedId=id;
        else if(Regex.IsMatch(target,@"\A@[A-Za-z0-9_]{5,32}\z"))username=target[1..];
        else return null;
        lock(gate){
            Prune();
            if(!IsOwner(actor)||pending.Count>=20||expectedId!=null&&accounts.TelegramInUse(expectedId.Value))return null;
            if(string.IsNullOrWhiteSpace(req.Login)||string.IsNullOrEmpty(req.Password))return null;
            var login=req.Login.ToLowerInvariant();
            if(pending.Values.Any(p=>p.Draft.Login==login||string.Equals(p.Target,target,StringComparison.OrdinalIgnoreCase)))return null;
            var draft=accounts.PrepareInvitation(new(req.Login,req.Password,req.Name));if(draft==null)return null;
            var code=Convert.ToHexString(RandomNumberGenerator.GetBytes(16));var now=Now;var key=Guid.NewGuid().ToString("N");
            pending.Add(key,new(key,actor!,bot,draft,target,expectedId,username,Hash(code),now,now+Lifetime));
            return new(key,"/start staff_"+code,now+Lifetime);
        }
    }
    internal View[]? List(string? actor,long bot){
        lock(gate){if(!IsOwner(actor))return null;Prune();return pending.Values.Where(p=>p.BotId==bot&&p.OwnerId==actor).Select(p=>new View(p.Id,p.Draft.Login,p.Draft.Name,p.Target,p.Expires,p.Candidate?.UserId,p.Candidate?.Username,p.Delivered)).ToArray();}
    }
    internal bool Cancel(string? actor,string id){
        lock(gate){if(!IsOwner(actor)||!pending.TryGetValue(id,out var p)||p.OwnerId!=actor)return false;return pending.Remove(id);}
    }
    internal Candidate? Observe(long bot,JsonElement message){
        if(!InitializationTelegram.PrivateMessage(message,out var user,out var username,out var sent,out var text)||!text.StartsWith("/start staff_",StringComparison.Ordinal)||text.Length!=45)return null;
        var code=text[13..];if(!code.All(Uri.IsHexDigit))return null;
        lock(gate){
            Prune();
            foreach(var p in pending.Values){
                if(p.BotId!=bot||p.Candidate!=null||!IsOwner(p.OwnerId)||sent<p.Issued.AddSeconds(-1)||sent>Now.AddSeconds(15)||
                    p.ExpectedId!=null&&p.ExpectedId!=user||p.ExpectedUsername!=null&&!string.Equals(p.ExpectedUsername,username,StringComparison.OrdinalIgnoreCase)||
                    !CryptographicOperations.FixedTimeEquals(Hash(code),p.Hash)||accounts.TelegramInUse(user))continue;
                var candidate=new Candidate(p.Id,bot,user,username);
                pending[p.Id]=p with{Candidate=candidate};return candidate;
            }
            return null;
        }
    }
    internal bool MarkDelivered(Candidate candidate){
        lock(gate){Prune();if(!pending.TryGetValue(candidate.Id,out var p)||p.Candidate!=candidate||!IsOwner(p.OwnerId))return false;
            pending[p.Id]=p with{Delivered=true};return true;}
    }
    // Call while holding TelegramClub's writes semaphore. Account is published only
    // after the exact verified user has bot access. No user-supplied password is needed here.
    internal AdminAccounts.Account? Confirm(string? actor,long bot,string id,long user,Action<AdminAccounts.Account,long> persistBotAccess){
        lock(gate){
            Prune();
            if(!IsOwner(actor)||!pending.TryGetValue(id,out var p)||p.OwnerId!=actor||p.BotId!=bot||!p.Delivered||p.Candidate?.UserId!=user)return null;
            var account=accounts.ActivateInvitation(p.Draft,user,()=>persistBotAccess(p.Draft,user));
            if(account!=null)pending.Remove(id);
            return account;
        }
    }
    sealed class TestClock:TimeProvider{
        internal DateTimeOffset Current=new(2026,1,1,0,0,0,TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow()=>Current;
    }
    internal static void SelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-staff-invites-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try{
            var init=new ServerInitialization(root);var accounts=new AdminAccounts(root);
            var owner=accounts.Create(new("owner","Fixture-owner-password","Owner"),123456)!;
            init.Complete(new("CI",owner.Id,123455,123456,new string('A',64),new string('B',64),"test",true,true,true,true,true,true,true,Guid.NewGuid().ToString("N"),true));
            var clock=new TestClock();var invites=new StaffInvitations(init,accounts,clock);
            var request=new Request("employee","Employee","Fixture-staff-password","@employee_test",true);
            const long bot=123455,user=123457;
            JsonElement Message(string text,long id=user,string username="employee_test",string type="private")=>JsonSerializer.SerializeToElement(new{chat=new{id,type},from=new{id,username,is_bot=false},date=clock.Current.ToUnixTimeSeconds(),text});
            if(invites.Begin(null,bot,request)!=null||invites.Begin("not-owner",bot,request)!=null||invites.Begin(owner.Id,bot,request with{Target=""})!=null)throw new Exception("Unauthorized invitation");
            var challenge=invites.Begin(owner.Id,bot,request)??throw new Exception("Invitation fixture");
            if(accounts.Authenticate(new(request.Login,request.Password))!=null||accounts.List().Length!=1||invites.Begin(owner.Id,bot,request)!=null)throw new Exception("Pending invitation activated or duplicated");
            if(invites.Observe(bot+1,Message(challenge.Command))!=null||invites.Observe(bot,Message(challenge.Command,type:"group"))!=null||invites.Observe(bot,Message(challenge.Command,username:"wrong_user"))!=null)throw new Exception("Invalid update accepted");
            var candidate=invites.Observe(bot,Message(challenge.Command))??throw new Exception("Valid invitation rejected");
            int writes=0;void Save(AdminAccounts.Account a,long id){if(a.Login!="employee"||id!=user)throw new Exception("Wrong identity");writes++;}
            if(invites.Confirm(owner.Id,bot,challenge.Id,user,Save)!=null||invites.Observe(bot,Message(challenge.Command))!=null||!invites.MarkDelivered(candidate)||
                invites.Confirm(null,bot,challenge.Id,user,Save)!=null||invites.Confirm(owner.Id,bot,challenge.Id,user+1,Save)!=null||writes!=0)throw new Exception("Invitation confirmation guard");
            var activated=invites.Confirm(owner.Id,bot,challenge.Id,user,Save)??throw new Exception("Activation failed");
            if(writes!=1||accounts.FindTelegram(user)?.Id!=activated.Id||accounts.Authenticate(new(request.Login,request.Password))?.Id!=activated.Id||invites.Confirm(owner.Id,bot,challenge.Id,user,Save)!=null)throw new Exception("Activation or replay");
            if(invites.Begin(owner.Id,bot,request with{Login="other",Target=user.ToString()})!=null)throw new Exception("Duplicate Telegram account");
            var next=invites.Begin(owner.Id,bot,request with{Login="other",Target="123458"})!;
            clock.Current+=Lifetime;
            if(invites.List(owner.Id,bot)?.Length!=0||invites.Observe(bot,Message(next.Command,id:123458))!=null)throw new Exception("Expired invitation accepted");
            var cancelled=invites.Begin(owner.Id,bot,request with{Login="other",Target="123458"})!;
            if(!invites.Cancel(owner.Id,cancelled.Id)||invites.Observe(bot,Message(cancelled.Command,id:123458))!=null)throw new Exception("Cancelled invitation accepted");
            var reopened=new StaffInvitations(init,new AdminAccounts(root),clock);
            if(reopened.List(owner.Id,bot)?.Length!=0||new AdminAccounts(root).FindTelegram(user)?.Id!=activated.Id)throw new Exception("Account persistence failed");
            Console.WriteLine("PASS: verified staff invitation, owner-only activation, expiry, cancellation and replay");
        }finally{Directory.Delete(root,true);}
    }
}
