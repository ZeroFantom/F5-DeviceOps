using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using F5.Shared;

namespace F5.AgentInternal;

/// <summary>Локальный лабораторный прогон синтетических запросов. Не загружает модели, не запускает MCP или UIA.</summary>
internal static class GuestAiBenchmark {
    const string Alias="f5-ai-audit";
    static readonly Uri Endpoint=new("http://127.0.0.1:12345/");
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    sealed record Configuration(string Model,int Context,int Parallel,int? EvalBatch,bool? FlashAttention,bool? KvOnGpu);
    static bool ValidPair(string model,int context,int output)=>model switch{
        "1.5b"=>(context,output) is (2048,128) or (4096,128) or (4096,384) or (8192,512) or (16384,512),
        "7b"=>(context,output) is (8192,768) or (16384,1024) or (32768,1024),
        _=>false
    };
    static int? Number(JsonElement e,string key)=>e.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.Number&&v.TryGetInt32(out int n)&&n>=0?n:null;
    static bool? Flag(JsonElement e,string key)=>e.TryGetProperty(key,out var v)&&v.ValueKind is JsonValueKind.True or JsonValueKind.False?v.GetBoolean():null;
    internal static bool LoadedForSupport(JsonElement root,string alias)=>ReadConfig(root,4096,384,alias)!=null;
    static Configuration? ReadConfig(JsonElement root,int context,int output,string alias=Alias){
        try{
            Configuration? found=null;int loaded=0;
            foreach(var model in root.GetProperty("models").EnumerateArray()){
                foreach(var instance in model.GetProperty("loaded_instances").EnumerateArray()){
                    loaded++;
                    if(instance.GetProperty("id").GetString()!=alias)continue;
                    var key=model.GetProperty("key").GetString()?.ToLowerInvariant();
                    if(key?.StartsWith("qwen/",StringComparison.Ordinal)==true)key=key[5..];
                    var size=key switch{
                        "qwen2.5-1.5b-instruct" or "qwen2.5-1.5b-instruct@q4_k_m"=>"1.5b",
                        "qwen2.5-7b-instruct" or "qwen2.5-7b-instruct@q4_k_m"=>"7b",
                        _=>null};
                    if(found!=null||size==null||!ValidPair(size,context,output)||
                        model.GetProperty("type").GetString()!="llm"||model.GetProperty("format").GetString()!="gguf"||
                        !string.Equals(model.GetProperty("quantization").GetProperty("name").GetString(),"Q4_K_M",StringComparison.OrdinalIgnoreCase)||
                        Number(model,"max_context_length") is not int maximum||maximum<context)return null;
                    var config=instance.GetProperty("config");
                    if(Number(config,"context_length")!=context||Number(config,"parallel")!=1)return null;
                    found=new(size,context,1,Number(config,"eval_batch_size"),Flag(config,"flash_attention"),Flag(config,"offload_kv_cache_to_gpu"));
                }
            }
            return loaded==1?found:null;
        }catch(Exception e) when(e is InvalidOperationException or KeyNotFoundException){return null;}
    }
    static async Task<JsonDocument> Read(HttpResponseMessage response,int maxBytes,CancellationToken ct){
        response.EnsureSuccessStatusCode();
        if(response.Content.Headers.ContentLength>maxBytes)throw new IOException("Response too large");
        await using var input=await response.Content.ReadAsStreamAsync(ct);using var bytes=new MemoryStream();
        var buffer=new byte[8192];int count;
        while((count=await input.ReadAsync(buffer.AsMemory(),ct))>0){
            if(bytes.Length+count>maxBytes)throw new IOException("Response too large");
            bytes.Write(buffer,0,count);
        }
        return JsonDocument.Parse(bytes.ToArray(),new JsonDocumentOptions{MaxDepth=32});
    }
    static async Task<Configuration?> Observe(HttpClient client,int context,int output,CancellationToken ct){
        using var r=await client.GetAsync("api/v1/models",HttpCompletionOption.ResponseHeadersRead,ct);
        using var d=await Read(r,1024*1024,ct);return ReadConfig(d.RootElement,context,output);
    }
    internal sealed record CaseMetric(string Id,string Variant,string Status,bool ByteGuardFits,long? DurationMs,int? PromptTokens,int? CompletionTokens,bool? Match);
    // Nearest-rank percentiles. Missing metrics are not zero and invalid responses never become correct.
    static long? Percentile(IEnumerable<long> values,double p){
        var sorted=values.OrderBy(x=>x).ToArray();
        return sorted.Length==0?null:sorted[(int)Math.Ceiling(p*sorted.Length)-1];
    }
    internal sealed record GroupMetric(string Kind,string Variant,int Attempted,int Responses,int HttpErrors,int InvalidCompletions,int ByteGuardRejected,int UsagePairs,int? PlannerMatches,int? PlannerCases,long? DurationP50Ms,long? DurationP95Ms,long? PromptP50,long? PromptP95,long? CompletionP50,long? CompletionP95);
    internal static GroupMetric[] Summarize(IEnumerable<CaseMetric> rows)=>rows
        .GroupBy(x=>(Kind:x.Id.StartsWith("planner-",StringComparison.Ordinal)?"planner":"support",x.Variant))
        .OrderBy(x=>x.Key.Kind,StringComparer.Ordinal).ThenBy(x=>x.Key.Variant,StringComparer.Ordinal)
        .Select(g=>{
            var received=g.Where(x=>x.Status is "response" or "invalid-completion").ToArray();
            var planner=g.Key.Kind=="planner";
            return new GroupMetric(g.Key.Kind,g.Key.Variant,g.Count(),g.Count(x=>x.Status=="response"),
                g.Count(x=>x.Status=="http-error"),g.Count(x=>x.Status=="invalid-completion"),
                g.Count(x=>!x.ByteGuardFits),received.Count(x=>x.PromptTokens.HasValue&&x.CompletionTokens.HasValue),
                planner?g.Count(x=>x.Status=="response"&&x.Match==true):null,planner?g.Count():null,
                Percentile(received.Where(x=>x.DurationMs.HasValue).Select(x=>x.DurationMs!.Value),0.5),
                Percentile(received.Where(x=>x.DurationMs.HasValue).Select(x=>x.DurationMs!.Value),0.95),
                Percentile(received.Where(x=>x.PromptTokens.HasValue).Select(x=>(long)x.PromptTokens!.Value),0.5),
                Percentile(received.Where(x=>x.PromptTokens.HasValue).Select(x=>(long)x.PromptTokens!.Value),0.95),
                Percentile(received.Where(x=>x.CompletionTokens.HasValue).Select(x=>(long)x.CompletionTokens!.Value),0.5),
                Percentile(received.Where(x=>x.CompletionTokens.HasValue).Select(x=>(long)x.CompletionTokens!.Value),0.95));
        }).ToArray();
    internal sealed record PairedMetric(string Kind,int Pairs,long? PromptDeltaP50,long? DurationDeltaP50);
    internal static PairedMetric[] Compare(IEnumerable<CaseMetric> rows)=>rows
        .Where(x=>x.Status=="response").GroupBy(x=>x.Id,StringComparer.Ordinal)
        .Where(g=>g.Count()==2&&g.Count(x=>x.Variant=="baseline")==1&&g.Count(x=>x.Variant=="compact")==1)
        .Select(g=>(Kind:g.Key.StartsWith("planner-",StringComparison.Ordinal)?"planner":"support",
            Baseline:g.Single(x=>x.Variant=="baseline"),Compact:g.Single(x=>x.Variant=="compact")))
        .GroupBy(x=>x.Kind).OrderBy(g=>g.Key,StringComparer.Ordinal)
        .Select(g=>new PairedMetric(g.Key,g.Count(),
            Percentile(g.Where(x=>x.Baseline.PromptTokens.HasValue&&x.Compact.PromptTokens.HasValue)
                .Select(x=>(long)x.Compact.PromptTokens!.Value-x.Baseline.PromptTokens!.Value),0.5),
            Percentile(g.Where(x=>x.Baseline.DurationMs.HasValue&&x.Compact.DurationMs.HasValue)
                .Select(x=>x.Compact.DurationMs!.Value-x.Baseline.DurationMs!.Value),0.5))).ToArray();
    static string[] Variants(int index)=>index%2==0?["baseline","compact"]:["compact","baseline"];
    static string? ActionLabel(string? answer){
        if(answer==null||answer.Length>256)return null;
        try{
            using var d=JsonDocument.Parse(answer);var o=d.RootElement;
            return o.ValueKind==JsonValueKind.Object&&o.EnumerateObject().Count()==1&&o.TryGetProperty("action",out var a)&&a.ValueKind==JsonValueKind.String?a.GetString():null;
        }catch(JsonException){return null;}
    }
    /// <summary>Последовательно сравнивает два промпта с уже загруженной изолированной моделью и выводит JSON Lines.</summary>
    internal static async Task<int> Run(string contextArg,string outputArg,TextWriter writer){
        void Emit(object row){writer.WriteLine(JsonSerializer.Serialize(row,Json));writer.Flush();}
        if(!int.TryParse(contextArg,out int context)||!int.TryParse(outputArg,out int output)||
            !ValidPair("1.5b",context,output)&&!ValidPair("7b",context,output)){
            Emit(new{kind="error",code="invalid-profile"});return 2;
        }
        using var total=new CancellationTokenSource(TimeSpan.FromMinutes(30));
        using var client=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){BaseAddress=Endpoint,Timeout=TimeSpan.FromSeconds(45)};
        try{
            if(!OperatingSystem.IsWindows()||GuestResources.GameRunning()){Emit(new{kind="error",code="lab-desktop-required"});return 3;}
            var config=await Observe(client,context,output,total.Token);
            if(config==null){Emit(new{kind="error",code="unverified-lab-model"});return 3;}
            var before=GuestResources.FreeRamMiB();var vramBefore=await GuestResources.FreeVramMiB(total.Token);
            var profile=GuestProfile.Desktop with{Context=context,Output=output,Input=0};
            using var fixtureWriter=new StringWriter();GuestAiAudit.Export(fixtureWriter);
            var fixtureText=fixtureWriter.ToString();
            var fixtureHash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(fixtureText))).ToLowerInvariant();
            var runId=Guid.NewGuid().ToString("N");
            Emit(new{kind="start",version=ReleaseVersion.Current,reportSchema=2,runId,fixtureHash,utc=DateTimeOffset.UtcNow,synthetic=true,config,output,
                freeRamMiB=before,freeVramMiB=vramBefore,order="alternating",byteGuardOnly=true});
            using var fixture=JsonDocument.Parse(fixtureText);var support=fixture.RootElement.GetProperty("support");
            int completed=0,skipped=0,incorrect=0,missingUsage=0;
            var rows=new List<CaseMetric>();
            async Task Test(string id,string variant,string system,string input,int maxTokens,double temperature,string? expected,string? criterion){
                total.Token.ThrowIfCancellationRequested();
                if(GuestResources.GameRunning())throw new IOException("Game detected");
                if(await Observe(client,context,output,total.Token)!=config)throw new IOException("Lab configuration changed");
                var inputBytes=Encoding.UTF8.GetByteCount(system)+Encoding.UTF8.GetByteCount(input);
                // Raw prompt-quality comparison; do not silently omit fixtures that exceed production byte guard.
                var productionFits=profile.Fits(system,input,maxTokens,expected==null?128:192);
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(total.Token);limit.CancelAfter(TimeSpan.FromSeconds(45));
                var request=new{model=Alias,temperature,max_tokens=maxTokens,stream=false,messages=new[]{new{role="system",content=system},new{role="user",content=input}}};
                var watch=Stopwatch.StartNew();
                using var message=new HttpRequestMessage(HttpMethod.Post,"v1/chat/completions"){Content=JsonContent.Create(request)};
                using var response=await client.SendAsync(message,HttpCompletionOption.ResponseHeadersRead,limit.Token);
                if(!response.IsSuccessStatusCode){skipped++;rows.Add(new(id,variant,"http-error",productionFits,null,null,null,null));Emit(new{kind="case",id,variant,status="http-error",http=(int)response.StatusCode,productionFits,inputBytes});return;}
                using var d=await Read(response,65536,limit.Token);
                var root=d.RootElement;var answer=GuestModel.CompletionText(root,profile,maxTokens);
                var metric=GuestModel.Measure(root,"standard",watch.ElapsedMilliseconds,DateTimeOffset.UtcNow);
                string? finish=root.TryGetProperty("choices",out var choices)&&choices.ValueKind==JsonValueKind.Array&&choices.GetArrayLength()==1&&
                    choices[0].TryGetProperty("finish_reason",out var reason)&&reason.ValueKind==JsonValueKind.String?reason.GetString():null;
                bool? match=expected==null?null:ActionLabel(answer)==expected;
                if(metric.PromptTokens==null||metric.CompletionTokens==null)missingUsage++;
                if(answer==null||match==false)incorrect++;
                completed++;var elapsed=watch.ElapsedMilliseconds;var status=answer==null?"invalid-completion":"response";
                rows.Add(new(id,variant,status,productionFits,elapsed,metric.PromptTokens,metric.CompletionTokens,match));
                Emit(new{kind="case",id,variant,status,inputBytes,productionFits,finish,
                    promptTokens=metric.PromptTokens,completionTokens=metric.CompletionTokens,durationMs=elapsed,expected,match,criterion,answer});
            }
            int order=0;
            foreach(var item in support.GetProperty("cases").EnumerateArray()){
                var id=item.GetProperty("id").GetString()!;
                foreach(var variant in Variants(order++))
                    await Test(id,variant,support.GetProperty(variant).GetString()!,item.GetProperty("input").GetString()!,output,0.1,null,item.GetProperty("criterion").GetString());
            }
            int index=0;
            foreach(var item in fixture.RootElement.GetProperty("planner").EnumerateArray()){
                index++;
                foreach(var variant in Variants(order++))
                    await Test("planner-"+index,variant,item.GetProperty(variant).GetString()!,item.GetProperty("question").GetString()!,64,0,
                        item.GetProperty(variant=="baseline"?"baselineExpected":"expected").GetString(),null);
            }
            if(await Observe(client,context,output,total.Token)!=config)throw new IOException("Lab configuration changed");
            var expectedRows=2*(support.GetProperty("cases").GetArrayLength()+fixture.RootElement.GetProperty("planner").GetArrayLength());
            var complete=rows.Count==expectedRows&&rows.Select(x=>(x.Id,x.Variant)).Distinct().Count()==expectedRows;
            Emit(new{kind="summary",runId,fixtureHash,complete,expectedRows,attempted=rows.Count,completed,httpErrors=skipped,invalidOrMismatch=incorrect,missingUsage,
                groups=Summarize(rows),paired=Compare(rows),pairedDelta="compact-minus-baseline",
                freeRamMiB=GuestResources.FreeRamMiB(),freeVramMiB=await GuestResources.FreeVramMiB(total.Token),manualReviewRequired=true});
            return complete&&skipped==0&&incorrect==0&&missingUsage==0?0:4;
        }catch(Exception e) when(e is IOException or HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException or KeyNotFoundException){
            Emit(new{kind="error",code="lab-run-incomplete",category=e.GetType().Name});return 5;
        }
    }
    internal static void SelfTest(){
        const string example="""{"models":[{"type":"llm","key":"qwen/qwen2.5-1.5b-instruct","format":"gguf","quantization":{"name":"Q4_K_M"},"max_context_length":32768,"loaded_instances":[{"id":"f5-ai-audit","config":{"context_length":4096,"parallel":1,"flash_attention":true,"offload_kv_cache_to_gpu":false}}]}]}""";
        using var valid=JsonDocument.Parse(example);
        if(ReadConfig(valid.RootElement,4096,384) is not {Model:"1.5b",Parallel:1,FlashAttention:true,KvOnGpu:false}||
            ReadConfig(valid.RootElement,8192,512)!=null||ReadConfig(valid.RootElement,4096,1024)!=null)
            throw new InvalidOperationException("Lab configuration check failed");
        foreach(var bad in new[]{example.Replace("f5-ai-audit","f5-guest-support"),example.Replace("Q4_K_M","Q8_0"),example.Replace("\"parallel\":1","\"parallel\":4"),example.Replace("32768","2048")}){
            using var d=JsonDocument.Parse(bad);
            if(ReadConfig(d.RootElement,4096,384)!=null)throw new InvalidOperationException("Unsafe lab configuration accepted");
        }
        if(ActionLabel("{\"action\":\"none\"}")!="none"||ActionLabel("{\"action\":\"none\",\"extra\":1}")!=null||
            ActionLabel("{\"action\":\"none\",\"action\":\"volume_set\"}")!=null)
            throw new InvalidOperationException("Lab action contract failed");
        var rows=new CaseMetric[]{
            new("planner-1","baseline","response",true,100,100,5,true),
            new("planner-1","compact","response",true,80,40,5,true),
            new("planner-2","baseline","response",false,200,120,6,false),
            new("planner-2","compact","http-error",true,null,null,null,null),
            new("planner-3","baseline","invalid-completion",true,300,null,7,false),
            new("planner-3","compact","response",true,120,50,5,true),
            new("support-1","baseline","response",true,20,20,10,null)
        };
        var groups=Summarize(rows);
        var baseline=groups.Single(g=>g.Kind=="planner"&&g.Variant=="baseline");
        var compact=groups.Single(g=>g.Kind=="planner"&&g.Variant=="compact");
        var support=groups.Single(g=>g.Kind=="support");
        var paired=Compare(rows).Single();
        if(baseline is not {Attempted:3,Responses:2,InvalidCompletions:1,ByteGuardRejected:1,UsagePairs:2,PlannerMatches:1,PlannerCases:3,DurationP50Ms:200,DurationP95Ms:300,PromptP95:120}||
            compact is not {Attempted:3,HttpErrors:1,PlannerMatches:2,PlannerCases:3,DurationP50Ms:80,DurationP95Ms:120}||
            support.PlannerMatches!=null||support.PlannerCases!=null||
            paired is not {Kind:"planner",Pairs:1,PromptDeltaP50:-60,DurationDeltaP50:-20}||
            Summarize([]).Length!=0||Compare([]).Length!=0||
            !Variants(0).SequenceEqual(new[]{"baseline","compact"})||!Variants(1).SequenceEqual(new[]{"compact","baseline"}))
            throw new InvalidOperationException("Lab report aggregation failed");
        Console.WriteLine("PASS: fixed loopback lab model configuration, strict actions and comparative statistics");
    }
}
