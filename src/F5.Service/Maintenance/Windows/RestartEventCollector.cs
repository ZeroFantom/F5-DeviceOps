using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using F5.Shared;
using static F5.Shared.RestartEvidenceRules;
using Microsoft.Extensions.Logging;

/// <summary>Отдельный сбор событий System, быстрый сигнал watcher и ограниченный повторный опрос после потери связи.</summary>
internal static class RestartEventCollector {
    const string Query="*[System[((Provider[@Name='Microsoft-Windows-Kernel-General'] and EventID=12) or (Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41) or (Provider[@Name='User32'] and EventID=1074) or (Provider[@Name='EventLog'] and EventID=6008) or (Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001)) and TimeCreated[timediff(@SystemTime) <= 604800000]]]";
    static readonly Regex Exe=new(@"(?:^|[\\/])([a-z0-9_.-]{1,128}\.exe)(?:\s+\([^)]*\))?$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static readonly Regex JobComment=new(@"\AF5 DeviceOps job:([a-f0-9]{32})\z",RegexOptions.CultureInvariant);
    static (string,int,long,DateTimeOffset) Key(RestartEvidence e)=>(e.Provider,e.EventId,e.RecordId,e.At);
    internal static RestartEvidence Decode(long id,DateTimeOffset at,string provider,int eventId,string xml){
        int? eventPid=null;string? process=null,job=null;uint? bug=null,reason=null;
        if(xml.Length<=128*1024&&(eventId==1074||eventId==41)){
            var root=XDocument.Parse(xml);XNamespace ns="http://schemas.microsoft.com/win/2004/08/events/event";
            string? Field(string name)=>root.Root?.Element(ns+"EventData")?.Elements(ns+"Data").FirstOrDefault(e=>(string?)e.Attribute("Name")==name)?.Value;
            if(eventId==1074){
                var execution=root.Root?.Element(ns+"System")?.Element(ns+"Execution");
                if(int.TryParse((string?)execution?.Attribute("ProcessID"),NumberStyles.None,CultureInfo.InvariantCulture,out var pid)&&pid>0)eventPid=pid;
                var match=Exe.Match(Field("param1")??"");
                if(match.Success)process=match.Groups[1].Value.ToLowerInvariant();
                var raw=Field("param4");
                if(raw is {Length:>=3 and <=10}&&raw.StartsWith("0x",StringComparison.OrdinalIgnoreCase)&&
                   uint.TryParse(raw.AsSpan(2),NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out var parsed))reason=parsed;
                var comment=JobComment.Match(Field("param6")??"");
                if(process=="shutdown.exe"&&comment.Success)job=comment.Groups[1].Value;
            }
            if(eventId==41&&uint.TryParse(Field("BugcheckCode"),NumberStyles.None,CultureInfo.InvariantCulture,out var code))bug=code;
        }
        return new(id,at,provider,eventId,process,job,bug,reason,EventProcessId:eventPid);
    }
    // Read newest first. A Kernel-General 12 boundary describes the boot in which an
    // event was logged, not the cause or time of a preceding shutdown. Do not send it
    // as a fifth incident type: old servers still accept the original event set.
    static void BindBoot(List<RestartEvidence> rows,int start,long id,DateTimeOffset at){
        for(int i=start;i<rows.Count;i++){
            var row=rows[i];
            if(row.RecordId>id&&at<=row.At&&row.At-at<=TimeSpan.FromDays(7))rows[i]=row with{BootAt=at};
        }
    }
    static RestartEvidence[] Read(CancellationToken ct){
        using var reader=new EventLogReader(new EventLogQuery("System",PathType.LogName,Query){ReverseDirection=true});
        var list=new List<RestartEvidence>();int start=0;
        for(int i=0;i<256&&!ct.IsCancellationRequested;i++){
            using var record=reader.ReadEvent(TimeSpan.FromSeconds(2));
            if(record==null)break;
            if(record.Id==12){
                if(record.ProviderName=="Microsoft-Windows-Kernel-General"&&record.RecordId is >0&&record.TimeCreated is {} boot)
                    BindBoot(list,start,record.RecordId.Value,boot.ToUniversalTime());
                start=list.Count; // Even an unreadable boundary prevents crossing into a different boot.
                if(list.Count>=100)break;
                continue;
            }
            if(list.Count>=100||record.RecordId is not {} id||id<=0||record.TimeCreated is not {} time||record.ProviderName is not {} provider)continue;
            var at=new DateTimeOffset(time.ToUniversalTime());
            try{list.Add(Decode(id,at,provider,record.Id,record.ToXml()));}
            catch(Exception e) when(e is System.Xml.XmlException or EventLogException){list.Add(new(id,at,provider,record.Id));}
        }
        return list.ToArray();
    }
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
        var clients=new ShutdownClients(Path.Combine(folder,"restart-clients-"+station+".json"));
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var monitoring=Task.Run(()=>clients.Watch(log,lifetime.Token));
        var path=Path.Combine(folder,"restart-events-"+station+".json");
        RestartEvidence[] pending=[];var sent=new Dictionary<(string,int,long,DateTimeOffset),bool>();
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
                    var recent=clients.Match(Read(ct));var next=Merge(pending,recent.Where(e=>!sent.TryGetValue(Key(e),out var hadClient)||!hadClient&&e.WmiClientPid!=null),now);
                    if(!pending.SequenceEqual(next)){pending=next;try{Save(path,pending);}catch(Exception e){log.LogWarning("Restart evidence spool write: {Type}",e.GetType().Name);}}
                }catch(Exception e) when(!ct.IsCancellationRequested){log.LogWarning("Restart event read: {Type}",e.GetType().Name);}
                try{
                    var fresh=Merge([],pending,DateTimeOffset.UtcNow);
                    if(!pending.SequenceEqual(fresh)){pending=fresh;try{Save(path,pending);}catch(Exception e){log.LogWarning("Restart evidence expiry spool: {Type}",e.GetType().Name);}}
                    if(pending.Length>0){
                        var batch=pending.Take(100).ToArray();
                        using var reply=await post("restart-evidence",new RestartEvidenceBatch(DateTimeOffset.UtcNow,batch));
                        if(reply.IsSuccessStatusCode){
                            foreach(var e in batch)sent[Key(e)]=e.WmiClientPid!=null;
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
        }finally{
            lifetime.Cancel();
            if(watcher!=null){try{watcher.Enabled=false;}catch{}watcher.Dispose();}
            await monitoring;
        }
    }
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;
        var xml="""<Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event"><System><Execution ProcessID="3504"/></System><EventData><Data Name="param1">C:\Windows\System32\shutdown.exe (TEST)</Data><Data Name="param6">F5 DeviceOps job:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa</Data></EventData></Event>""";
        var e=Decode(1,now,"User32",1074,xml);
        var k=Decode(2,now,"Microsoft-Windows-Kernel-Power",41,"""<Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event"><EventData><Data Name="BugcheckCode">278</Data></EventData></Event>""");
        if(e.EventProcessId!=3504||e.Process!="shutdown.exe"||e.JobId!=new string('a',32)||k.BugCheckCode!=278||Merge([k with{BugCheckCode=null}],[k],now).Single().BugCheckCode!=278||Merge([e],[e],now).Length!=1)throw new Exception("Restart collector decoding or deduplication");
        var wmi=Decode(14,now,"User32",1074,xml.Replace("shutdown.exe",@"wbem\WmiPrvSE.exe").Replace("</EventData>","<Data Name=\"param4\">0x50001</Data></EventData>"));
        var unknown=Decode(13,now,"User32",1074,xml.Replace("</EventData>","<Data Name=\"param4\">0xFFFF12345</Data></EventData>"));
        if(wmi.Process!="wmiprvse.exe"||wmi.JobId!=null||wmi.ReasonCode!=0x50001||unknown.ReasonCode!=null)throw new Exception("User32 reason code or attribution");
        var rows=new List<RestartEvidence>{wmi,unknown with{At=now.AddMinutes(-11)}};
        BindBoot(rows,0,12,now.AddMinutes(-10));
        rows.Add(e with{RecordId=10,At=now.AddMinutes(-20)});
        BindBoot(rows,2,9,now.AddMinutes(-25));
        if(rows[0].BootAt!=now.AddMinutes(-10)||rows[1].BootAt!=null||rows[2].BootAt!=now.AddMinutes(-25)||
            Merge([rows[0] with{ReasonCode=null}],[wmi],now).Single()!=rows[0])throw new Exception("Windows boot boundaries");
        var dir=Path.Combine(Path.GetTempPath(),"f5-restart-spool-"+Guid.NewGuid().ToString("N"));
        try{ShutdownClients.SelfTest(dir,wmi);var path=Path.Combine(dir,"events.json");Save(path,[e,k]);if(!Load(path).SequenceEqual(new[]{e,k}))throw new Exception("Restart spool roundtrip");}
        finally{if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}
