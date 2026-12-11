using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using F5.Shared;
using Microsoft.Extensions.Logging;

/// <summary>Отдельный сбор событий System, быстрый сигнал watcher и ограниченный повторный опрос после потери связи.</summary>
internal static class RestartEventCollector {
    const string Query="*[System[((Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41) or (Provider[@Name='User32'] and EventID=1074) or (Provider[@Name='EventLog'] and EventID=6008) or (Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001)) and TimeCreated[timediff(@SystemTime) <= 604800000]]]";
    static readonly Regex Exe=new(@"(?:^|[\\/])([a-z0-9_.-]{1,128}\.exe)(?:\s+\([^)]*\))?$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static readonly Regex JobComment=new(@"\AF5 DeviceOps job:([a-f0-9]{32})\z",RegexOptions.CultureInvariant);
    static (string,int,long,DateTimeOffset) Key(RestartEvidence e)=>(e.Provider,e.EventId,e.RecordId,e.At);
    internal static RestartEvidence Decode(long id,DateTimeOffset at,string provider,int eventId,string xml){
        string? process=null,job=null;uint? bug=null;
        if(xml.Length<=128*1024&&(eventId==1074||eventId==41)){
            var root=XDocument.Parse(xml);XNamespace ns="http://schemas.microsoft.com/win/2004/08/events/event";
            string? Field(string name)=>root.Root?.Element(ns+"EventData")?.Elements(ns+"Data").FirstOrDefault(e=>(string?)e.Attribute("Name")==name)?.Value;
            if(eventId==1074){
                var match=Exe.Match(Field("param1")??"");
                if(match.Success)process=match.Groups[1].Value.ToLowerInvariant();
                var comment=JobComment.Match(Field("param6")??"");
                if(process=="shutdown.exe"&&comment.Success)job=comment.Groups[1].Value;
            }
            if(eventId==41&&uint.TryParse(Field("BugcheckCode"),NumberStyles.None,CultureInfo.InvariantCulture,out var code))bug=code;
        }
        return new(id,at,provider,eventId,process,job,bug);
    }
    static RestartEvidence[] Read(CancellationToken ct){
        using var reader=new EventLogReader(new EventLogQuery("System",PathType.LogName,Query){ReverseDirection=true});
        var list=new List<RestartEvidence>();
        for(int i=0;i<100&&!ct.IsCancellationRequested;i++){
            using var record=reader.ReadEvent(TimeSpan.FromSeconds(2));
            if(record==null)break;
            if(record.RecordId is not {} id||id<=0||record.TimeCreated is not {} time||record.ProviderName is not {} provider)continue;
            var at=new DateTimeOffset(time.ToUniversalTime());
            try{list.Add(Decode(id,at,provider,record.Id,record.ToXml()));}
            catch(Exception e) when(e is System.Xml.XmlException or EventLogException){list.Add(new(id,at,provider,record.Id));}
        }
        return list.ToArray();
    }
    static RestartEvidence[] Merge(IEnumerable<RestartEvidence> old,IEnumerable<RestartEvidence> incoming,DateTimeOffset now)=>
        old.Concat(incoming).Where(x=>x!=null&&x.RecordId>0&&x.At>=now.AddDays(-7)&&x.At<=now.AddMinutes(2)&&
            ((x.Provider,x.EventId) is ("Microsoft-Windows-Kernel-Power",41) or ("User32",1074) or ("EventLog",6008) or ("Microsoft-Windows-WER-SystemErrorReporting",1001))&&
            (x.Process==null||x.EventId==1074&&Regex.IsMatch(x.Process,@"\A[a-z0-9_.-]{1,128}\.exe\z",RegexOptions.CultureInvariant))&&
            (x.JobId==null||x.EventId==1074&&x.Process=="shutdown.exe"&&Guid.TryParseExact(x.JobId,"N",out _))&&(x.BugCheckCode==null||x.EventId==41))
        .GroupBy(Key).Select(g=>g.OrderByDescending(x=>x.BugCheckCode.HasValue).ThenByDescending(x=>x.JobId!=null).First())
        .OrderByDescending(x=>x.At).ThenByDescending(x=>x.RecordId).Take(500).ToArray();
    static void Save(string path,RestartEvidence[] rows){
        var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{Directory.CreateDirectory(Path.GetDirectoryName(path)!);using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(stream,rows);stream.Flush(true);}File.Move(tmp,path,true);}
        finally{try{File.Delete(tmp);}catch{}}
    }
    static RestartEvidence[] Load(string path){
        if(!File.Exists(path))return [];
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length>512*1024)throw new InvalidDataException("Restart spool too large");
        return JsonSerializer.Deserialize<RestartEvidence[]>(stream)??[];
    }
    internal static async Task Run(string station,string folder,Func<string,object,Task<HttpResponseMessage>> post,ILogger log,CancellationToken ct){
        if(!Guid.TryParseExact(station,"N",out _))return;
        await Task.Yield(); // Do not block heartbeat startup on Windows Event Log I/O.
        var path=Path.Combine(folder,"restart-events-"+station+".json");
        RestartEvidence[] pending=[];var sent=new HashSet<(string,int,long,DateTimeOffset)>();
        try{pending=Merge([],Load(path),DateTimeOffset.UtcNow);}catch(Exception e){log.LogWarning("Restart evidence spool read: {Type}",e.GetType().Name);}
        using var wake=new SemaphoreSlim(0,1);
        EventLogWatcher? watcher=null;
        void Pulse(){try{wake.Release();}catch(SemaphoreFullException){}catch(ObjectDisposedException){}}
        try{
            try{
                watcher=new EventLogWatcher(new EventLogQuery("System",PathType.LogName,Query));
                watcher.EventRecordWritten+=(sender,args)=>{using var record=args.EventRecord;Pulse();};
                watcher.Enabled=true;
            }catch(Exception e){log.LogWarning("Restart watcher unavailable; polling: {Type}",e.GetType().Name);}
            while(!ct.IsCancellationRequested){
                var now=DateTimeOffset.UtcNow;
                try{
                    var recent=Read(ct);var next=Merge(pending,recent.Where(e=>!sent.Contains(Key(e))),now);
                    if(!pending.SequenceEqual(next)){pending=next;try{Save(path,pending);}catch(Exception e){log.LogWarning("Restart evidence spool write: {Type}",e.GetType().Name);}}
                }catch(Exception e) when(!ct.IsCancellationRequested){log.LogWarning("Restart event read: {Type}",e.GetType().Name);}
                try{
                    var fresh=Merge([],pending,DateTimeOffset.UtcNow);
                    if(!pending.SequenceEqual(fresh)){pending=fresh;try{Save(path,pending);}catch(Exception e){log.LogWarning("Restart evidence expiry spool: {Type}",e.GetType().Name);}}
                    if(pending.Length>0){
                        var batch=pending.Take(100).ToArray();
                        using var reply=await post("restart-evidence",new RestartEvidenceBatch(DateTimeOffset.UtcNow,batch));
                        if(reply.IsSuccessStatusCode){
                            foreach(var e in batch)sent.Add(Key(e));
                            if(sent.Count>2000)sent.Clear();
                            pending=pending.Skip(batch.Length).ToArray();
                            try{Save(path,pending);}catch(Exception e){log.LogWarning("Restart evidence acknowledgement spool: {Type}",e.GetType().Name);}
                        }else if(reply.StatusCode!=System.Net.HttpStatusCode.NotFound)log.LogWarning("Restart evidence not acknowledged: {Status}",(int)reply.StatusCode);
                    }
                }catch(OperationCanceledException) when(ct.IsCancellationRequested){break;}
                catch(Exception e){log.LogWarning("Restart evidence delivery: {Type}",e.GetType().Name);}
                try{
                    // Minimum spacing even during a burst, with a 20-second fallback if watcher is absent.
                    await Task.Delay(TimeSpan.FromSeconds(2),ct);
                    await wake.WaitAsync(TimeSpan.FromSeconds(18),ct);
                }catch(OperationCanceledException){break;}
            }
        }finally{if(watcher!=null){try{watcher.Enabled=false;}catch{}watcher.Dispose();}}
    }
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;
        var xml="""<Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event"><EventData><Data Name="param1">C:\Windows\System32\shutdown.exe (TEST)</Data><Data Name="param6">F5 DeviceOps job:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa</Data></EventData></Event>""";
        var e=Decode(1,now,"User32",1074,xml);
        var k=Decode(2,now,"Microsoft-Windows-Kernel-Power",41,"""<Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event"><EventData><Data Name="BugcheckCode">278</Data></EventData></Event>""");
        if(e.Process!="shutdown.exe"||e.JobId!=new string('a',32)||k.BugCheckCode!=278||Merge([k with{BugCheckCode=null}],[k],now).Single().BugCheckCode!=278||Merge([e],[e],now).Length!=1)throw new Exception("Restart collector decoding or deduplication");
        var dir=Path.Combine(Path.GetTempPath(),"f5-restart-spool-"+Guid.NewGuid().ToString("N"));
        try{var path=Path.Combine(dir,"events.json");Save(path,[e,k]);if(!Load(path).SequenceEqual(new[]{e,k}))throw new Exception("Restart spool roundtrip");}
        finally{if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}
