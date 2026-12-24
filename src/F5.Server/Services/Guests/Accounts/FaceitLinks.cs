using F5.Shared;
using Net.Codecrete.QrCodeGenerator;
using System.Text.Json;

sealed partial class FaceitLinks {
    const string Prefix="faceit-cs2:v1:";
    sealed record Link(Guid Player,FaceitStats Stats,bool Visible);
    sealed record Pending(string Station,string Session,string State,string Verifier,DateTimeOffset Expires,
        string Stage="waiting",Link? Candidate=null,string? Confirmation=null);
    readonly object gate=new();
    readonly Dictionary<string,Link> links=new();
    readonly Dictionary<string,Pending> pending=new();
    readonly Dictionary<string,DateTimeOffset> retries=new();
    readonly HashSet<string> refreshing=new();
    readonly SemaphoreSlim capacity=new(4);
    readonly Database db;
    readonly FaceitClient? client;
    internal FaceitLinks(Database db,FaceitClient? client){
        this.db=db;this.client=client;
        using var c=db.Open();
        using var cmd=Database.Command(c,null,"SELECT id,payload FROM settings WHERE id GLOB $key",("$key",Prefix+"*"));
        using var reader=cmd.ExecuteReader();
        while(reader.Read()){
            var id=reader.GetString(0)[Prefix.Length..];
            if(Guid.TryParseExact(id,"N",out _))links[id]=Database.Decode<Link>(reader.GetString(1));
        }
    }
    void Save(string id,Link? value){
        using var c=db.Open();using var t=c.BeginTransaction();
        if(value==null)Database.Execute(c,t,"DELETE FROM settings WHERE id=$id",("$id",Prefix+id));
        else Database.Put(c,t,"settings",Prefix+id,Database.Json(value));
        t.Commit();
        if(value==null){links.Remove(id);retries.Remove(id);}else links[id]=value;
    }
    internal FaceitStats? Public(string id){
        lock(gate){
            if(links.GetValueOrDefault(id) is not {Visible:true} link)return null;
            RefreshIfNeeded(id,link);
            return link.Stats;
        }
    }
    string? RefreshIfNeeded(string id,Link? link){
        var now=DateTimeOffset.UtcNow;
        if(retries.TryGetValue(id,out var next)&&next>now)return "refresh";
        if(client!=null&&link!=null&&now-link.Stats.Updated>=TimeSpan.FromMinutes(30)&&refreshing.Add(id))
            _=Task.Run(()=>Refresh(id,link));
        return null;
    }
    internal void Expire(){lock(gate)Prune();}
    void Prune(){
        foreach(var id in pending.Where(x=>x.Value.Expires<=DateTimeOffset.UtcNow).Select(x=>x.Key).ToArray())pending.Remove(id);
    }
    internal FaceitView View(string id,string session){
        lock(gate){
            var link=links.GetValueOrDefault(id);
            var active=pending.GetValueOrDefault(id);
            if(active?.Session!=session||active.Expires<=DateTimeOffset.UtcNow)active=null;
            var issue=RefreshIfNeeded(id,link);
            return new(client!=null,link?.Stats,link?.Visible==true,active?.Stage,active?.Confirmation,active?.Candidate?.Stats.Nick,Issue:issue);
        }
    }
    async Task Refresh(string id,Link previous){
        await capacity.WaitAsync();
        try{
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(18));
            var stats=await client!.Fetch(previous.Player,timeout.Token);
            lock(gate){
                // A background response must never undo a hide or unlink.
                if(links.GetValueOrDefault(id) is {} current&&current.Player==previous.Player)Save(id,current with{Stats=stats});
            }
        }catch(Exception){lock(gate)if(links.ContainsKey(id))retries[id]=DateTimeOffset.UtcNow.AddMinutes(5);}
        finally{lock(gate)refreshing.Remove(id);capacity.Release();}
    }

    internal IResult Change(string id,string station,string session,FaceitControl command){
        lock(gate){
            Prune();
            var link=links.GetValueOrDefault(id);
            var p=pending.GetValueOrDefault(id);
            switch(command.Action){
                case "start":
                    if(client==null||link!=null)return Results.Conflict();
                    if(p?.Session==session&&p.Stage=="waiting")return Code(p);
                    if(p?.Session==session&&p.Stage=="checking")return Results.Conflict();
                    if(pending.Count>=256&&p==null)return Results.StatusCode(429);
                    pending[id]=new(station,session,FaceitClient.Random(),FaceitClient.Random(),DateTimeOffset.UtcNow.AddMinutes(5));
                    return Code(pending[id]);
                case "confirm":
                    if(link!=null||p is not {Stage:"confirm",Candidate:{} next}||p.Station!=station||p.Session!=session||
                        command.Confirmation==null||command.Confirmation!=p.Confirmation)return Results.Conflict();
                    if(links.Values.Any(x=>x.Player==next.Player)){pending.Remove(id);return Results.Conflict();}
                    Save(id,next);pending.Remove(id);break;
                case "cancel":
                    if(p?.Session==session)pending.Remove(id);
                    break;
                case "publish" or "hide" when link!=null:
                    Save(id,link with{Visible=command.Action=="publish"});break;
                case "unlink" when link!=null:
                    pending.Remove(id);Save(id,null);break;
                default:return Results.BadRequest();
            }
            return Results.Ok(View(id,session));

            IResult Code(Pending row){
                var url=client!.Authorize(row.State,row.Verifier);
                var qr=QrCode.EncodeText(url,QrCode.Ecc.Medium).ToPngBitmap(4,5);
                return Results.Ok(View(id,session) with{Qr=qr});
            }
        }
    }
    internal async Task<bool> Callback(string? state,string? code,string? issuer,Func<string,string,bool> live,CancellationToken cancel){
        if(client==null||state is not {Length:43}||code is not {Length:>0 and <=2048}||code.Any(char.IsControl)||
            !string.IsNullOrEmpty(issuer)&&issuer!=FaceitClient.Issuer)return false;
        string id;Pending ticket;
        lock(gate){
            Prune();
            var found=pending.FirstOrDefault(x=>x.Value.State==state&&x.Value.Stage=="waiting");
            if(found.Value==null)return false;
            id=found.Key;ticket=found.Value with{Stage="checking"};pending[id]=ticket;
        }
        try{
            if(!live(ticket.Station,ticket.Session))return false;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var player=await client.Identity(code,ticket.Verifier,timeout.Token);
            var stats=await client.Fetch(player,timeout.Token);
            if(!live(ticket.Station,ticket.Session))return false;
            lock(gate){
                if(pending.GetValueOrDefault(id)!=ticket||ticket.Expires<=DateTimeOffset.UtcNow)return false;
                pending[id]=ticket with{Stage="confirm",Candidate=new(player,stats,false),Confirmation=FaceitClient.Random(),Verifier=""};
                return true;
            }
        }catch(Exception){return false;}
        finally{
            lock(gate)if(pending.GetValueOrDefault(id)==ticket)pending[id]=ticket with{Stage="failed",Verifier=""};
        }
    }
}
