using System.Security.Cryptography;
using System.Text;
internal sealed record ModelCacheJob(string Id,string Club,string Revision,string State,string Stage,int? Percent,DateTimeOffset Updated,ModelCacheReport? Report=null);
internal sealed class ModelCacheJobs{
    const string ActiveKey="model-cache-active";
    readonly Database db;readonly ClubStorage? storage;readonly CancellationToken stopping;readonly object gate=new();
    CancellationTokenSource? activeCancel;string? activeId;
    static string Key(string club)=>"model-cache-job:"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(club.Trim().ToUpperInvariant())));
    static bool Active(ModelCacheJob? j)=>j?.State is "running" or "cancelling";
    internal ModelCacheJobs(Database db,ClubStorage? storage,CancellationToken stopping){
        this.db=db;this.storage=storage;this.stopping=stopping;
        using var c=db.Open();using var t=c.BeginTransaction();
        var last=EquipmentHistory.Read<ModelCacheJob>(c,t,ActiveKey);
        if(Active(last)){var interrupted=last! with{State="interrupted",Stage="Сервер перезапущен; продолжите вручную",Updated=DateTimeOffset.UtcNow};Write(c,t,interrupted);}
        t.Commit();
    }
    static void Write(Microsoft.Data.Sqlite.SqliteConnection c,Microsoft.Data.Sqlite.SqliteTransaction t,ModelCacheJob j){
        Database.Put(c,t,"settings",ActiveKey,Database.Json(j));
        Database.Put(c,t,"settings",Key(j.Club),Database.Json(j));
    }
    internal ModelCacheJob? View(string club){using var c=db.Open();return EquipmentHistory.Read<ModelCacheJob>(c,null,Key(club));}
    ModelCacheJob? Reserve(string club,string revision){
        using var c=db.Open();using var t=c.BeginTransaction();
        if(Active(EquipmentHistory.Read<ModelCacheJob>(c,t,ActiveKey)))return null;
        var job=new ModelCacheJob(Guid.NewGuid().ToString("N"),club,revision,"running","Подготовка",0,DateTimeOffset.UtcNow);
        Write(c,t,job);t.Commit();return job;
    }
    bool Update(ModelCacheJob j){
        using var c=db.Open();using var t=c.BeginTransaction();
        var old=EquipmentHistory.Read<ModelCacheJob>(c,t,ActiveKey);
        if(old?.Id!=j.Id||!Active(old))return false;
        if(old!.State=="cancelling"&&j.State=="running")return false;
        Write(c,t,j with{Updated=DateTimeOffset.UtcNow});t.Commit();return true;
    }
    internal ModelCacheJob? Start(string club){
        lock(gate){
            var revision=storage?.Revision(club);if(revision==null||stopping.IsCancellationRequested||activeCancel!=null)return null;
            var job=Reserve(club,revision);if(job==null)return null;
            var cancel=CancellationTokenSource.CreateLinkedTokenSource(stopping);cancel.CancelAfter(TimeSpan.FromMinutes(90));activeCancel=cancel;activeId=job.Id;
            _=Task.Run(()=>Run(job,cancel));return job;
        }
    }
    internal bool Cancel(string club){
        lock(gate){
            var j=View(club);if(j==null||j.Id!=activeId||j.State!="running"||activeCancel==null)return false;
            if(!Update(j with{State="cancelling",Stage="Остановка"}))return false;
            activeCancel.Cancel();return true;
        }
    }
    async Task Run(ModelCacheJob job,CancellationTokenSource cancel){
        var last=DateTimeOffset.MinValue;
        try{
            if(storage==null||storage.Revision(job.Club)!=job.Revision)throw new InvalidDataException("Storage changed");
            var report=await storage.FillModels(job.Club,(stage,pct)=>{
                cancel.Token.ThrowIfCancellationRequested();
                var now=DateTimeOffset.UtcNow;if(now-last<TimeSpan.FromSeconds(2))return;last=now;
                Update(job with{Stage=stage,Percent=pct});
            },cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            bool valid=report.Files.All(x=>x.State=="verified");
            Update(job with{State=valid?"completed":"failed",Stage=valid?"Все части проверены":"Не все части прошли проверку",Percent=valid?100:null,Report=report});
        }catch(OperationCanceledException){Update(job with{State=stopping.IsCancellationRequested?"interrupted":"cancelled",Stage="Прервано; повтор использует частичные файлы",Percent=View(job.Club)?.Percent});}
        catch(InvalidDataException){Update(job with{State="failed",Stage="Не совпадает файл, лицензия или метаданные. Проверьте хранилище",Percent=View(job.Club)?.Percent});}
        catch{Update(job with{State="failed",Stage="Проверьте хранилище, источник и свободное место",Percent=View(job.Club)?.Percent});}
        finally{lock(gate){activeId=null;activeCancel=null;cancel.Dispose();}}
    }
    internal static void PersistenceTest(){
        var dir=Path.Combine(Path.GetTempPath(),"f5-model-jobs-"+Guid.NewGuid().ToString("N"));
        try{
            var s=new ModelCacheJobs(new Database(dir),null,CancellationToken.None);var a=s.Reserve("Club A","r1")??throw new Exception("Expected reservation");
            if(s.Reserve("Club B","r1")!=null||s.View("club a")?.Id!=a.Id||s.View("Club B")!=null||!s.Update(a with{Percent=33,Stage="fixture"}))throw new Exception("Model job reservation");
            s=new ModelCacheJobs(new Database(dir),null,CancellationToken.None);
            if(s.View("Club A") is not {State:"interrupted",Percent:33})throw new Exception("Model job recovery");
            var b=s.Reserve("Club B","r2")??throw new Exception("Expected retry");
            if(s.Update(a with{State="completed"})||!s.Update(b with{State="cancelling"})||s.Update(b with{Percent=50})||!s.Update(b with{State="cancelled"})||s.Reserve("Club A","r1")==null)throw new Exception("Model job transition");
            Console.WriteLine("PASS: model cache job persistence, isolation and interruption");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}
