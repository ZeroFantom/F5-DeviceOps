using System.Security.Cryptography;
using F5.Shared;

// Opt-in, same-club, bounded in-memory relay. No remote file paths or guest execution.
sealed class StationTransfers(Store store,RealtimeSignals signals) {
    readonly object gate=new();
    sealed class Entry(TransferView view){internal TransferView View=view;internal byte[]? Bytes;}
    readonly Dictionary<string,Entry> entries=new(StringComparer.Ordinal);
    const int MaxOffers=64,MaxTotal=64*1024*1024;
    bool SameClub(string source,string target)=>store.ClubOf(source) is {} club&&string.Equals(club,store.ClubOf(target),StringComparison.Ordinal);
    bool Member(Entry e,string id)=>e.View.SourceId==id||e.View.TargetId==id;
    bool Current(Entry e)=>SameClub(e.View.SourceId,e.View.TargetId);
    static bool Pending(string state)=>state is "offered" or "accepted" or "ready";
    static void Clear(Entry e){if(e.Bytes!=null)CryptographicOperations.ZeroMemory(e.Bytes);e.Bytes=null;}
    void Prune(){var now=DateTimeOffset.UtcNow;foreach(var id in entries.Where(x=>x.Value.View.ExpiresAt<=now||!Current(x.Value)).Select(x=>x.Key).ToArray()){Clear(entries[id]);entries.Remove(id);}}
    bool Authorized(string id,string token,string? session)=>store.Auth(id,token)&&store.PinStatus(id,session).SessionValid;
    void Notify(TransferView v){signals.Wake(v.SourceId,false);signals.Wake(v.TargetId,false);}
    void Finish(Entry e,string state){Clear(e);e.View=e.View with{State=state,ExpiresAt=DateTimeOffset.UtcNow.AddMinutes(2)};Notify(e.View);}
    IResult List(string id){
        lock(gate){Prune();var club=store.ClubOf(id);var peers=store.Views().Where(x=>x.Id!=id&&x.Club==club&&x.Online&&x.AdminPinReady&&x.AdminPinConfigured&&x.StationToolsReady).Select(x=>new TransferPeer(x.Id,x.Name)).ToArray();
        return Results.Ok(new TransferList(peers,entries.Values.Where(e=>Member(e,id)&&Current(e)).Select(e=>e.View).ToArray()));}
    }
    IResult Offer(string id,TransferOfferRequest req){
        if(!TransferPolicy.Id(req.TargetId)||req.TargetId==id||!TransferPolicy.Name(req.Name)||req.Size<1||req.Size>TransferPolicy.MaxBytes||!TransferPolicy.Hash(req.Sha256))return Results.BadRequest();
        lock(gate){Prune();var views=store.Views();var a=views.FirstOrDefault(x=>x.Id==id);var b=views.FirstOrDefault(x=>x.Id==req.TargetId);if(a==null||b==null||!SameClub(id,b.Id)||!b.Online||!a.StationToolsReady||!b.StationToolsReady||!b.AdminPinReady||!b.AdminPinConfigured)return Results.Conflict();
            if(entries.Count>=MaxOffers||entries.Values.Count(e=>Member(e,id)&&Pending(e.View.State))>=4||entries.Values.Count(e=>Member(e,b.Id)&&Pending(e.View.State))>=4)return Results.StatusCode(429);
            var view=new TransferView(Guid.NewGuid().ToString("N"),id,a.Name,b.Id,b.Name,req.Name,req.Size,req.Sha256.ToUpperInvariant(),"offered",0,DateTimeOffset.UtcNow.AddMinutes(10));entries.Add(view.Id,new(view));Notify(view);return Results.Ok(view);}
    }
    IResult Act(string id,TransferAction req,bool accept){
        lock(gate){Prune();if(!entries.TryGetValue(req.Id??"",out var e)||!Member(e,id)||!Current(e))return Results.NotFound();var v=e.View;
            if(accept){
                if(v.TargetId!=id)return Results.StatusCode(403);if(v.State!="offered")return Results.Conflict();
                if(entries.Values.Sum(x=>(long)(x.Bytes?.Length??0))+v.Size>MaxTotal)return Results.StatusCode(429);
                e.Bytes=new byte[checked((int)v.Size)];e.View=v with{State="accepted"};Notify(e.View);return Results.Ok(e.View);
            }
            if(!Pending(v.State))return Results.Conflict();Finish(e,"cancelled");return Results.NoContent();}
    }
    IResult Upload(string id,TransferChunkRequest req){
        if(req.Data is not {Length:>=1 and <=TransferPolicy.ChunkBytes}||req.Offset<0)return Results.BadRequest();
        lock(gate){Prune();if(!entries.TryGetValue(req.Id??"",out var e)||!Member(e,id)||!Current(e))return Results.NotFound();var v=e.View;if(v.SourceId!=id)return Results.StatusCode(403);
            if(v.State!="accepted"||e.Bytes==null||req.Offset!=v.Uploaded||req.Offset>v.Size-req.Data.Length)return Results.Conflict();
            Buffer.BlockCopy(req.Data,0,e.Bytes,checked((int)req.Offset),req.Data.Length);var uploaded=v.Uploaded+req.Data.Length;e.View=v with{Uploaded=uploaded};
            if(uploaded==v.Size){var actual=Convert.ToHexString(SHA256.HashData(e.Bytes));if(!actual.Equals(v.Sha256,StringComparison.OrdinalIgnoreCase)){Finish(e,"hash-failed");return Results.BadRequest();}e.View=e.View with{State="ready"};Notify(e.View);}
            return Results.Ok(e.View);}
    }
    IResult Read(string id,TransferReadRequest req){
        lock(gate){Prune();if(!entries.TryGetValue(req.Id??"",out var e)||!Member(e,id)||!Current(e))return Results.NotFound();var v=e.View;if(v.TargetId!=id)return Results.StatusCode(403);
            if(v.State!="ready"||e.Bytes==null||req.Offset<0||req.Offset>=v.Size)return Results.Conflict();
            var size=(int)Math.Min(TransferPolicy.ChunkBytes,v.Size-req.Offset);var data=new byte[size];Buffer.BlockCopy(e.Bytes,(int)req.Offset,data,0,size);return Results.Ok(new TransferChunk(req.Offset,data));}
    }
    IResult Receipt(string id,TransferReceipt req){
        lock(gate){Prune();if(!entries.TryGetValue(req.Id??"",out var e)||!Member(e,id)||!Current(e))return Results.NotFound();var v=e.View;if(v.TargetId!=id)return Results.StatusCode(403);
            if(!TransferPolicy.Hash(req.Sha256)||!v.Sha256.Equals(req.Sha256,StringComparison.OrdinalIgnoreCase))return Results.BadRequest();
            if(v.State=="completed")return Results.NoContent();if(v.State!="ready")return Results.Conflict();Finish(e,"completed");return Results.NoContent();}
    }
    internal bool PendingFor(string id){lock(gate){Prune();return entries.Values.Any(e=>e.View.TargetId==id&&e.View.State is "offered" or "ready");}}
    internal async Task Cleanup(CancellationToken ct){using var timer=new PeriodicTimer(TimeSpan.FromSeconds(30));while(await timer.WaitForNextTickAsync(ct)){lock(gate)Prune();}}
    internal void Map(RouteGroupBuilder agent,Func<HttpContext,string> bearer){
        agent.MapPost("/transfer/list",(HttpContext c,string id,AdminPinSession r)=>Authorized(id,bearer(c),r.Session)?List(id):Results.StatusCode(403));
        agent.MapPost("/transfer/offer",(HttpContext c,string id,TransferOfferRequest r)=>Authorized(id,bearer(c),r.Session)?Offer(id,r):Results.StatusCode(403));
        agent.MapPost("/transfer/accept",(HttpContext c,string id,TransferAction r)=>Authorized(id,bearer(c),r.Session)?Act(id,r,true):Results.StatusCode(403));
        agent.MapPost("/transfer/cancel",(HttpContext c,string id,TransferAction r)=>Authorized(id,bearer(c),r.Session)?Act(id,r,false):Results.StatusCode(403));
        agent.MapPost("/transfer/upload",(HttpContext c,string id,TransferChunkRequest r)=>Authorized(id,bearer(c),r.Session)?Upload(id,r):Results.StatusCode(403));
        agent.MapPost("/transfer/read",(HttpContext c,string id,TransferReadRequest r)=>Authorized(id,bearer(c),r.Session)?Read(id,r):Results.StatusCode(403));
        agent.MapPost("/transfer/receipt",(HttpContext c,string id,TransferReceipt r)=>Authorized(id,bearer(c),r.Session)?Receipt(id,r):Results.StatusCode(403));
    }
}
