using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Text;
using System.Text.Json;
using F5.Shared;

/// <summary>Изолированный MCP JSON-RPC транспорт создания неподписанных черновиков; не подключает сервер, БД или учётные данные.</summary>
internal sealed class ScenarioMcp(bool peripheral=false) {
    const string Protocol="2025-11-25";
    const int MaxLine=32768;
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    bool initialized,ready;
    static object Schema(Dictionary<string,object> properties,string[] required)=>new{type="object",properties,required,additionalProperties=false};
    static object TextField(int max)=>new{type="string",maxLength=max};
    static object EnumField(params string[] values)=>new{type="string",@enum=values};
    enum OfflineTool {
        [McpCommand("f5_scenario_catalog","Read the built-in permitted FlaUI navigation actions. No station or account data.",Risk=McpRisk.ReadOnly)] Catalog,
        [McpCommand("f5_scenario_draft","Build a validated unsigned scenario draft for import into Scenario Studio. Does not sign, publish, execute, reserve an ID or contact a station.",Risk=McpRisk.ReadOnly,ArgumentKind=McpArgumentKind.Structured)] Draft,
        [McpCommand("f5_peripheral_assess","Interpret supplied local diagnostic category statuses offline. No station access, credentials, execution or input events. Unknown does not mean healthy.",Risk=McpRisk.ReadOnly,ArgumentKind=McpArgumentKind.Structured)] Peripheral
    }
    static readonly McpCommandCatalog.Descriptor[] Catalog=McpCommandCatalog.Read<OfflineTool>();
    static McpCommandCatalog.Descriptor Descriptor(string name)=>Catalog.Single(x=>x.Name==name);
    object[] Tools()=>peripheral?[
        Descriptor("f5_peripheral_assess").Tool(Schema(new(){["findings"]=new{type="array",maxItems=8,items=Schema(new(){["key"]=EnumField(DiagnosticFindings.Keys(CommandId.DeviceTestLocal)),["state"]=EnumField("ok","attention","unknown")},["key","state"])}},["findings"]))
    ]:[
        Descriptor("f5_scenario_catalog").Tool(),
        Descriptor("f5_scenario_draft").Tool(Schema(new(){
            ["id"]=new{type="string",pattern="^[a-z0-9][a-z0-9-]{2,47}$"},
            ["name"]=TextField(80),["dialog"]=EnumField("sound","mouse"),["days"]=new{type="integer",minimum=1,maximum=90},
            ["steps"]=new{type="array",minItems=1,maxItems=4,items=Schema(new(){["kind"]=EnumField("tab","button"),["name"]=TextField(80)},["kind","name"])}
        },["id","name","dialog","days","steps"]))
    ];
    static object Result(JsonElement? id,object result)=>new{jsonrpc="2.0",id,result};
    static object Error(JsonElement? id,int code,string message)=>new{jsonrpc="2.0",id,error=new{code,message}};
    static object ToolResult(JsonElement? id,object data,bool failed=false)=>Result(id,new{content=new[]{new{type="text",text=JsonSerializer.Serialize(data,Json)}},isError=failed});
    static bool UniqueObject(JsonElement element)=>element.ValueKind==JsonValueKind.Object&&element.EnumerateObject().GroupBy(x=>x.Name,StringComparer.Ordinal).All(g=>g.Count()==1);
    static bool Exact(JsonElement element,params string[] names)=>UniqueObject(element)&&element.EnumerateObject().Count()==names.Length&&names.All(n=>element.TryGetProperty(n,out _));
    object? Call(JsonElement? id,JsonElement parameters){
        if(parameters.EnumerateObject().Any(p=>p.Name is not ("name" or "arguments" or "_meta"))||!parameters.TryGetProperty("name",out var tool)||tool.ValueKind!=JsonValueKind.String)return Error(id,-32602,"Invalid tool name");
        if(parameters.TryGetProperty("_meta",out var meta)&&!UniqueObject(meta))return Error(id,-32602,"Invalid metadata");
        if(!parameters.TryGetProperty("arguments",out var args))args=JsonSerializer.SerializeToElement(new{});
        if(peripheral){
            if(tool.GetString()!="f5_peripheral_assess")return Error(id,-32602,"Unknown tool");
            if(!Exact(args,"findings")||args.GetProperty("findings").ValueKind!=JsonValueKind.Array||
                args.GetProperty("findings").GetArrayLength()>8||args.GetProperty("findings").EnumerateArray().Any(x=>!Exact(x,"key","state")))return ToolResult(id,new{error="Invalid diagnostic categories"},true);
            try{
                var findings=args.GetProperty("findings").Deserialize<DiagnosticFinding[]>(Json);
                if(findings==null||!DiagnosticFindings.Valid(CommandId.DeviceTestLocal,findings))return ToolResult(id,new{error="Invalid or duplicate diagnostic categories"},true);
                return ToolResult(id,PeripheralAssessment.Assess(findings));
            }catch(JsonException){return ToolResult(id,new{error="Invalid diagnostic values"},true);}
        }
        switch(tool.GetString()){
            case "f5_scenario_catalog":
                if(!Exact(args))return Error(id,-32602,"No arguments expected");
                return ToolResult(id,new{revision=GuestScenarioCatalog.Revision,maxSteps=GuestScenarioCatalog.MaxSteps,dialogs=GuestScenarioCatalog.List()});
            case "f5_scenario_draft":
                if(!Exact(args,"id","name","dialog","days","steps")||args.GetProperty("steps").ValueKind!=JsonValueKind.Array||args.GetProperty("steps").GetArrayLength()>4||args.GetProperty("steps").EnumerateArray().Any(s=>!Exact(s,"kind","name")))return ToolResult(id,new{error="Invalid draft arguments"},true);
                try{
                    var request=args.Deserialize<GuestScenarioLibrary.DraftRequest>(Json);
                    var draft=request==null?null:GuestScenarioLibrary.BuildDraft(request,DateTimeOffset.UtcNow);
                    return draft==null?ToolResult(id,new{error="Draft rejected by shared scenario validator"},true):ToolResult(id,new{draft,offline=true,notice="Unsigned draft. Import into Scenario Studio; check ID availability on server before signing."});
                }catch(JsonException){return ToolResult(id,new{error="Invalid draft values"},true);}
            default:return Error(id,-32602,"Unknown tool");
        }
    }
    object? Dispatch(JsonElement root){
        if(root.ValueKind!=JsonValueKind.Object)return Error(null,-32600,"Invalid request");
        JsonElement? id=root.TryGetProperty("id",out var token)?token.Clone():null;
        if(id is {} i&&i.ValueKind is not (JsonValueKind.String or JsonValueKind.Number))return Error(null,-32600,"Invalid request ID");
        if(root.EnumerateObject().GroupBy(x=>x.Name,StringComparer.Ordinal).Any(g=>g.Count()!=1)||!root.TryGetProperty("jsonrpc",out var version)||version.ValueKind!=JsonValueKind.String||version.GetString()!="2.0"||!root.TryGetProperty("method",out var method)||method.ValueKind!=JsonValueKind.String)return Error(id,-32600,"Invalid request");
        var m=method.GetString();
        // Reject non-protocol envelope fields; malformed notifications cannot advance
        // initialization and never receive a response.
        if(root.EnumerateObject().Any(p=>p.Name is not ("jsonrpc" or "id" or "method" or "params")))
            return id==null?null:Error(id,-32600,"Invalid request");
        if(id==null){
            // Notifications never execute tools or produce responses. Only a valid initialized notification advances the lifecycle.
            if(m=="notifications/initialized"&&initialized&&(!root.TryGetProperty("params",out var notice)||UniqueObject(notice)&&notice.EnumerateObject().All(p=>p.Name=="_meta"&&UniqueObject(p.Value))))ready=true;
            return null;
        }
        if(m=="ping"){
            if(root.TryGetProperty("params",out var ping)&&(!UniqueObject(ping)||ping.EnumerateObject().Any(p=>p.Name!="_meta"||!UniqueObject(p.Value))))
                return Error(id,-32602,"Invalid ping parameters");
            return Result(id,new{});
        }
        if(m=="initialize"){
            if(initialized)return Error(id,-32600,"Already initialized");
            if(!root.TryGetProperty("params",out var pars)||!UniqueObject(pars)||!pars.TryGetProperty("protocolVersion",out var v)||v.ValueKind!=JsonValueKind.String||string.IsNullOrWhiteSpace(v.GetString()))return Error(id,-32602,"Protocol version required");
            initialized=true;return Result(id,new{protocolVersion=Protocol,capabilities=new{tools=new{listChanged=false}},serverInfo=new{name=peripheral?"F5 Peripheral Assessment":"F5 Scenario Authoring",version="1.1.0"},instructions=peripheral?"Offline assessment of explicitly supplied diagnostic categories only. No station access or execution.":"Offline authoring only. No signing, publishing, station access or execution."});
        }
        if(!ready)return Error(id,-32002,"Initialize first");
        if(m=="tools/list"){
            if(root.TryGetProperty("params",out var list)&&
                (list.ValueKind!=JsonValueKind.Object||list.EnumerateObject().GroupBy(x=>x.Name,StringComparer.Ordinal).Any(g=>g.Count()!=1)||
                 list.EnumerateObject().Any(p=>p.Name!="_meta"||!UniqueObject(p.Value))))return Error(id,-32602,"Invalid list parameters");
            return Result(id,new{tools=Tools()});
        }
        if(m!="tools/call")return Error(id,-32601,"Method not found");
        if(!root.TryGetProperty("params",out var args)||args.ValueKind!=JsonValueKind.Object||args.EnumerateObject().GroupBy(x=>x.Name,StringComparer.Ordinal).Any(g=>g.Count()!=1))return Error(id,-32602,"Invalid params");
        return Call(id,args);
    }
    /// <summary>Читает ограниченные JSON-RPC сообщения по строкам и возвращает только ответы протокола.</summary>
    internal static async Task Run(TextReader input,TextWriter output,bool peripheral=false){
        var server=new ScenarioMcp(peripheral);var line=new StringBuilder();bool overflow=false;var chunk=new char[4096];int read;
        while((read=await input.ReadAsync(chunk.AsMemory()))>0){
            for(int i=0;i<read;i++){
                var ch=chunk[i];if(ch!='\n'){if(!overflow){if(line.Length>=MaxLine){overflow=true;line.Clear();}else line.Append(ch);}continue;}
                object? reply;
                if(overflow)reply=Error(null,-32600,"Message too large");
                else if(line.Length==0)reply=null;
                else{
                    try{using var doc=JsonDocument.Parse(line.ToString(),new JsonDocumentOptions{MaxDepth=16});reply=server.Dispatch(doc.RootElement);}
                    catch(JsonException){reply=Error(null,-32700,"Parse error");}
                    catch(InvalidOperationException){reply=Error(null,-32602,"Invalid parameters");}
                }
                line.Clear();overflow=false;
                if(reply!=null){await output.WriteLineAsync(JsonSerializer.Serialize(reply,Json));await output.FlushAsync();}
            }
        }
    }
}
