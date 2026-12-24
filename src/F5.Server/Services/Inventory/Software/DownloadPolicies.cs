using F5.Shared;

internal sealed record DownloadFeed(string Game,string[] Names,DateTimeOffset? Updated=null,bool Failed=false);
internal sealed record DownloadPolicy(long Revision,bool UseGitHub,DownloadName[] Manual,DownloadFeed[] Feeds);
internal sealed record DownloadEdit(long Revision,bool UseGitHub,DownloadName[] Manual);

internal sealed class DownloadPolicies
{
    const string Key="download-rules:v1";
    readonly Database db;
    readonly object gate=new();
    readonly SemaphoreSlim updating=new(1,1);
    DateTimeOffset retryAfter;
    volatile DownloadPolicy current;
    volatile DownloadName[] effective;

    internal DownloadPolicies(Database database)
    {
        db=database;
        using var c=db.Open();
        current=EquipmentHistory.Read<DownloadPolicy>(c,null,Key)??new(0,true,[],[new("cs2",[]),new("dota2",[])]);
        effective=Merge(current);
    }

    internal DownloadPolicy Read()=>current;
    internal DownloadName[] ForAgent()=>effective;
    internal bool Accepts(string? code)=>code is {Length:<=80}&&code.StartsWith("list:",StringComparison.Ordinal)
        &&effective.Any(n=>n.Code==code);

    static DownloadName[] Merge(DownloadPolicy state)
    {
        IEnumerable<DownloadName> names=state.Manual;
        if(state.UseGitHub)
            names=names.Concat(state.Feeds.SelectMany(feed=>feed.Names.Select(name=>new DownloadName(feed.Game,name))));
        return names.DistinctBy(n=>DownloadName.Compact(n.Name)).ToArray();
    }

    void Save(DownloadPolicy next)
    {
        var merged=Merge(next);
        using var c=db.Open();using var t=c.BeginTransaction();
        Database.Put(c,t,"settings",Key,Database.Json(next));t.Commit();
        effective=merged;
        current=next;
    }

    internal IResult Edit(DownloadEdit edit)
    {
        if(edit.Manual is not {Length:<=DownloadName.ManualLimit})
            return Results.BadRequest(new{error="Можно указать до 200 названий."});
        var names=new Dictionary<string,DownloadName>();
        foreach(var value in edit.Manual){
            if(value==null||DownloadName.Create(value.Game,value.Name) is not {} item)
                return Results.BadRequest(new{error="Укажите игру и название из 4–64 букв или цифр. Можно использовать пробел, точку, дефис и подчёркивание. Избегайте общих имён вроде loader."});
            if(!names.TryAdd(DownloadName.Compact(item.Name),item))
                return Results.BadRequest(new{error="Это название уже есть в списке. Регистр и разделители не учитываются."});
        }
        lock(gate){
            if(current.Revision!=edit.Revision)
                return Results.Conflict(new{error="Список изменился. Обновите данные и повторите действие."});
            Save(current with{Revision=checked(current.Revision+1),UseGitHub=edit.UseGitHub,Manual=names.Values.ToArray()});
            return Results.Ok(current);
        }
    }

    internal async Task Run(ILogger log,CancellationToken ct)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromMinutes(1));
        do{await Refresh(log,false,ct);}while(await timer.WaitForNextTickAsync(ct));
    }

    internal async Task<bool> Refresh(ILogger log,bool force,CancellationToken ct,
        Func<string,CancellationToken,Task<string[]>>? load=null)
    {
        if(!await updating.WaitAsync(0,ct))return false;
        try{
            var old=current;
            var now=DateTimeOffset.UtcNow;
            if(!old.UseGitHub||(!force&&now<retryAfter))return false;
            var feeds=old.Feeds.ToArray();
            var changed=false;
            for(var i=0;i<feeds.Length;i++){
                var prior=feeds[i];
                if(!force&&!prior.Failed&&prior.Updated>now.AddDays(-1))continue;
                changed=true;
                try{
                    var names=await (load??DownloadFeeds.Load)(prior.Game,ct);
                    if(names.Length*2<prior.Names.Length)throw new InvalidDataException("Unexpected shrink");
                    feeds[i]=new(prior.Game,names,DateTimeOffset.UtcNow);
                }catch(Exception e) when(!ct.IsCancellationRequested){
                    log.LogWarning("Download list {Game} unavailable: {Type}",prior.Game,e.GetType().Name);
                    feeds[i]=prior with{Failed=true};
                }
            }
            if(!changed)return false;
            ct.ThrowIfCancellationRequested();
            lock(gate){
                // Feed sync does not invalidate unrelated edits or restore a disabled subscription.
                if(!current.UseGitHub)return false;
                Save(current with{Feeds=feeds});
            }
            retryAfter=DateTimeOffset.UtcNow.AddMinutes(feeds.Any(x=>x.Failed)?30:5);
            return true;
        }finally{updating.Release();}
    }

    internal static async Task SelfTest()
    {
        var cs=DownloadFeeds.Parse("cs2",Database.Json(new{
            cheats=new[]{"Aimware","Neverlose","ClubSample","FixtureName","ExampleName","Midnight","Loader"}
                .Select(brand=>new{cheat=brand,risk="high",files=new[]{brand+".exe"}})
        }));
        var dota=DownloadFeeds.Parse("dota2","""
            bool ContainsCriticalToken(const std::wstring& value) {
              static const std::vector<std::wstring> critical = {
                L"example", L"hwid", L"melonity", L"ambrela", L"ambrella", L"clubfixture", L"scumhack"
              };
            }
            """);
        if(cs.Length!=5||dota.Length!=4||!dota.Contains("clubfixture")||cs.Contains("Loader")||cs.Contains("Midnight"))
            throw new Exception("Download feed filters");
        var root=Directory.CreateTempSubdirectory();
        try{
            var db=new Database(root.FullName);
            var policies=new DownloadPolicies(db);
            var log=Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
            var custom=new DownloadName("cs2","ManualFixture");
            await policies.Refresh(log,false,default,(game,_)=>{
                if(game=="cs2")policies.Edit(new(0,true,[custom]));
                return Task.FromResult(game=="cs2"?cs:dota);
            });
            if(!policies.Accepts(custom.Code)||policies.ForAgent().Length!=10)throw new Exception("Concurrent edit");
            var reloaded=new DownloadPolicies(db);
            if(await reloaded.Refresh(log,false,default,(_,_)=>throw new Exception("Unexpected sync")))
                throw new Exception("Daily cadence");
            await reloaded.Refresh(log,true,default,(game,_)=>game=="cs2"
                ?Task.FromResult(new[]{"onlyone"}):Task.FromResult(DownloadFeeds.Parse("dota2","bad format")));
            if(reloaded.Read().Feeds.Any(f=>!f.Failed||f.Updated==null)||!reloaded.ForAgent().SequenceEqual(policies.ForAgent()))
                throw new Exception("Last good feeds not retained");
            reloaded.Edit(new(1,false,[custom]));
            if(!reloaded.ForAgent().SequenceEqual([custom]))throw new Exception("Download feeds opt-out");
            Console.WriteLine("PASS: download feeds, concurrent edits, daily sync, persistence and fallback");
        }finally{
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            root.Delete(true);
        }
    }
}
