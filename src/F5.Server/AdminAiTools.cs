using System.Text.Json;
using F5.Shared;

/// <summary>Явный внутренний каталог диагностических инструментов. Не является внешним MCP-транспортом.</summary>
internal static class AdminAiTools {
    enum AdminTool {
        [McpCommand("f5_admin_fleet_health","Агрегированное состояние зарегистрированных станций и свежесть измерений.",Risk=McpRisk.ReadOnly)] Fleet,
        [McpCommand("f5_admin_workers","Состояние фоновых задач сервера, без содержимого журналов.",Risk=McpRisk.ReadOnly)] Workers,
        [McpCommand("f5_admin_diagnostics","Сводка последних сохранённых диагностических событий, без текстов и идентификаторов.",Risk=McpRisk.ReadOnly)] Diagnostics
    }
    static readonly McpCommandCatalog.Descriptor[] Catalog=McpCommandCatalog.Read<AdminTool>();
    internal static IReadOnlyList<McpCommandCatalog.Descriptor> Descriptors=>Array.AsReadOnly(Catalog);
    internal static object[] List()=>Catalog.Select(t=>(object)new {
        name=t.Name,description=t.Description,
        inputSchema=new{type="object",properties=new Dictionary<string,object>(),required=Array.Empty<string>(),additionalProperties=false},
        annotations=new{readOnlyHint=t.Risk==McpRisk.ReadOnly,destructiveHint=t.Risk!=McpRisk.ReadOnly,idempotentHint=true,openWorldHint=false}
    }).ToArray();
    internal static bool Known(string name)=>Catalog.Any(t=>t.Name==name);
    // Sources are host-owned delegates; neither name nor arguments may specify an arbitrary route.
    internal static object? Invoke(string name,JsonElement arguments,Func<AdminAiContext.Context> fleet,
        Func<WorkerDiagnostics.WorkerState[]> workers,Func<DiagnosticStore.View> diagnostics){
        if(Catalog.SingleOrDefault(t=>t.Name==name) is not {} descriptor||descriptor.Risk!=McpRisk.ReadOnly||!descriptor.Matches(arguments,null))return null;
        return name switch{
            "f5_admin_fleet_health"=>fleet(),
            "f5_admin_workers"=>WorkerSummary(workers()),
            "f5_admin_diagnostics"=>DiagnosticSummary(diagnostics()),
            _=>null
        };
    }
    internal sealed record Workers(int Total,int Running,int Registered,int Failed,int Stopped,int Unknown,int WithFailures);
    internal static Workers WorkerSummary(WorkerDiagnostics.WorkerState[] rows)=>new(rows.Length,
        rows.Count(x=>x.State=="running"),rows.Count(x=>x.State=="registered"),rows.Count(x=>x.State=="failed"),
        rows.Count(x=>x.State=="stopped"),rows.Count(x=>x.State is not ("running" or "registered" or "failed" or "stopped")),
        rows.Count(x=>x.FailureCount>0));
    internal sealed record Diagnostics(int Sampled,int Errors,int Warnings,int Unknown,long DroppedSinceStart,int RetentionDays,int MaxEntries,bool MayBeIncomplete);
    internal static Diagnostics DiagnosticSummary(DiagnosticStore.View view)=>new(view.Entries.Length,
        view.Entries.Count(x=>x.Severity=="error"),view.Entries.Count(x=>x.Severity=="warning"),
        view.Entries.Count(x=>x.Severity is not ("error" or "warning")),view.DroppedSinceStart,view.RetentionDays,view.MaxEntries,true);
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;var calls=0;
        var empty=JsonSerializer.SerializeToElement(new{});
        AdminAiContext.Context Fleet(){calls++;return AdminAiContext.Build([],now);}
        WorkerDiagnostics.WorkerState[] WorkersSource(){calls++;return [new("secret-worker","failed",now,1,now,"private-code","private-text"),new("worker","running",now,0,null,null,null)];}
        DiagnosticStore.View Logs(){calls++;return new([new("secret-id",now,"error","secret-code","server","secret-context","secret-error",500)],3,7,5000);}
        object? Call(string name,JsonElement args)=>Invoke(name,args,Fleet,WorkersSource,Logs);
        if(List().Length!=3||Catalog.Any(t=>t.Risk!=McpRisk.ReadOnly||t.ArgumentKind!=McpArgumentKind.None||t.NetworkRequired)||Call("restart",empty)!=null||Call("f5_admin_workers",JsonSerializer.SerializeToElement(new{command="restart"}))!=null||calls!=0)
            throw new InvalidOperationException("Admin AI tool allowlist");
        if(Call("f5_admin_fleet_health",empty) is not AdminAiContext.Context||Call("f5_admin_workers",empty) is not Workers {Total:2,Failed:1,Running:1,WithFailures:1}||
            Call("f5_admin_diagnostics",empty) is not Diagnostics {Sampled:1,Errors:1,DroppedSinceStart:3,MayBeIncomplete:true}||calls!=3)
            throw new InvalidOperationException("Admin AI diagnostic routing");
        var json=JsonSerializer.Serialize(new[]{Call("f5_admin_workers",empty),Call("f5_admin_diagnostics",empty)});
        if(json.Contains("secret",StringComparison.Ordinal)||json.Contains("private",StringComparison.Ordinal))throw new InvalidOperationException("Admin AI raw data disclosure");
    }
}
