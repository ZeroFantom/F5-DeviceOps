using F5.Shared;
using System.IO.Compression;
using System.Text.Json;

/// <summary>Optional corroboration from an accepted pinned SSH login; never grants access.</summary>
internal static class SshPersistenceEvidence {
    internal sealed record Observation(string State,DateTimeOffset ObservedAt,DateTimeOffset? BootAt,DateTimeOffset? TransitionAt);
    sealed record History(DateTimeOffset ObservedAt,DateTimeOffset BootEstimate,UwfHistoryRules.Entry[] System,UwfHistoryRules.Entry[] Op,UwfHistoryRules.Entry[] Admin,bool Complete);
    static readonly Dictionary<string,Observation> rows=new(StringComparer.Ordinal);
    static readonly object gate=new();
    static bool Negative(string state)=>state is "likely-protected" or "conflict" or "transition-pending";
    static bool SameBoot(DateTimeOffset? a,DateTimeOffset? b)=>a is {} x&&b is {} y&&Math.Abs((x-y).TotalSeconds)<=1;
    static bool Fresh(Observation x,DateTimeOffset now)=>x.ObservedAt<=now.AddMinutes(1)&&x.ObservedAt>=now.AddMinutes(-3)&&x.BootAt is {} b&&b<=x.ObservedAt;
    internal static Observation? Normalize(string payload,DateTimeOffset now){
        if(payload.Length is <2 or >7000)return null;
        try{
            using var input=new MemoryStream(Convert.FromBase64String(payload));
            using var gzip=new GZipStream(input,CompressionMode.Decompress);
            using var decoded=new MemoryStream();var buffer=new byte[2048];int count;
            while((count=gzip.Read(buffer))>0){if(decoded.Length+count>65536)return null;decoded.Write(buffer,0,count);}
            var h=JsonSerializer.Deserialize<History>(decoded.ToArray(),new JsonSerializerOptions(JsonSerializerDefaults.Web){MaxDepth=8});
            if(h==null||!h.Complete||h.System==null||h.Op==null||h.Admin==null||h.System.Length>128||h.Op.Length>128||h.Admin.Length>128||
               h.System.Any(x=>x==null)||h.Op.Any(x=>x==null)||h.Admin.Any(x=>x==null)||h.ObservedAt>now.AddMinutes(1)||h.ObservedAt<now.AddMinutes(-3))return null;
            if(h.System.Any(x=>x.RecordId<=0||x.At>h.ObservedAt||x.At<h.ObservedAt.AddDays(-7))||
               h.System.Zip(h.System.Skip(1),(a,b)=>a.RecordId>=b.RecordId||a.At>b.At).Any(x=>x))return null;
            var boots=h.System.Where(x=>x.Id==12).ToArray();
            if(boots.Length<2||Math.Abs((boots[^1].At-h.BootEstimate).TotalSeconds)>120)return null;
            // Synthetic context is only an evaluator input, never a station identity or persisted boot ID.
            var result=UwfHistoryRules.Evaluate(new("00000000000000000000000000000001",["C:"]),h.ObservedAt,h.BootEstimate,h.System,h.Op,h.Admin,true);
            var view=new Observation(result.State,result.ObservedAt,result.BootAt??boots[^1].At,result.TransitionAt);
            return Fresh(view,now)?view:null;
        }catch(Exception e)when(e is JsonException or InvalidOperationException or ArgumentException or FormatException or InvalidDataException or IOException or OverflowException){return null;}
    }
    static void Prune(DateTimeOffset now){foreach(var id in rows.Where(x=>!Fresh(x.Value,now)).Select(x=>x.Key).ToArray())rows.Remove(id);}
    internal static void Record(string id,Observation value,DateTimeOffset now){
        if(!Guid.TryParseExact(id,"N",out _)||!Fresh(value,now))return;
        lock(gate){Prune(now);if(rows.TryGetValue(id,out var old)){
            if(old.ObservedAt>=value.ObservedAt||Negative(old.State)&&!Negative(value.State)&&SameBoot(old.BootAt,value.BootAt))return;
        }else if(rows.Count>=10000)return;rows[id]=value;}
    }
    internal static Observation? Read(string id,DateTimeOffset now){lock(gate){Prune(now);return rows.GetValueOrDefault(id);}}
    internal static bool Conflicts(Observation? ssh,DateTimeOffset? boot,DateTimeOffset localAt,DateTimeOffset now){
        if(ssh==null||!Fresh(ssh,now)||boot==null||boot>localAt||localAt>now.AddMinutes(1)||localAt<now.AddMinutes(-3))return false;
        if(boot>ssh.ObservedAt.AddSeconds(1))return false; // newer proven local boot
        return !SameBoot(ssh.BootAt,boot)||Negative(ssh.State);
    }
    internal static bool Protective(Observation? ssh)=>ssh!=null&&Negative(ssh.State);
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;var boot=now.AddMinutes(-5);
        var positive=new Observation("likely-unprotected",now.AddSeconds(-10),boot,boot.AddSeconds(-47));
        var negative=positive with{State="conflict"};
        if(Conflicts(positive,boot,now,now)||!Conflicts(negative,boot,now,now)||Conflicts(null,boot,now,now)||
           !Conflicts(positive,boot.AddSeconds(4),now,now)||Conflicts(negative,now.AddSeconds(-2),now,now)||
           Normalize("invalid",now)!=null)throw new Exception("Optional SSH evidence conflict");
        string Encode(History h){
            using var mem=new MemoryStream();
            using(var zip=new GZipStream(mem,CompressionLevel.SmallestSize,true))zip.Write(JsonSerializer.SerializeToUtf8Bytes(h,new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            return Convert.ToBase64String(mem.ToArray());
        }
        var entries=new UwfHistoryRules.Entry[]{new(1,boot.AddHours(-1),12,4),new(2,boot,12,4)};
        var transition=new UwfHistoryRules.Entry(1,boot.AddSeconds(-47),1002,4);
        var history=new History(now,boot,entries,[transition],[],true);
        if(Normalize(Encode(history),now) is not {State:"likely-unprotected"}||
           Normalize(Encode(history with{Admin=[new(1,transition.At,99,2)]}),now) is not {State:"conflict",BootAt:{} } conflict||conflict.BootAt!=boot||
           Normalize(Encode(history with{Complete=false}),now)!=null||
           Normalize(Encode(history with{BootEstimate=boot.AddMinutes(5)}),now)!=null||
           Normalize(Convert.ToBase64String(new byte[]{1,2,3}),now)!=null)
            throw new Exception("Bounded SSH history classification");
        var id=Guid.NewGuid().ToString("N");Record(id,negative,now);Record(id,positive with{ObservedAt=now},now);
        if(!Protective(Read(id,now))||Read(id,now.AddMinutes(4))!=null)throw new Exception("Optional SSH negative retention");
        Console.WriteLine("PASS: optional SSH UWF evidence blocks contradictions, never grants, expires; no network");
    }
}
