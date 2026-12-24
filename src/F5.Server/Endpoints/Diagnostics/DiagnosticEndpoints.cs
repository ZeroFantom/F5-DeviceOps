using F5.Shared;

/// <summary>Административные маршруты чтения диагностических данных.</summary>
/// <remarks>Регистрация только в существующей административной группе; ошибки хранилища
/// обрабатываются общим ApiDiagnostics, а ошибки входного фильтра возвращают 400.</remarks>
internal static class DiagnosticEndpoints
{
    /// <summary>Регистрирует журналы, фоновые задачи и рекомендации без изменения политик станции.</summary>
    internal static void Map(RouteGroupBuilder admin,StationDiagnostics stationDiagnostics,DiagnosticStore diagnosticStore,
        WorkerDiagnostics workerDiagnostics,Store store,HardwareStore hardware,SoftwareStore software,
        VendorCatalog vendorCatalog,NetworkTrafficStore traffic,ClubAnalytics analytics,Func<HttpContext,bool> authorizeAi,Func<HttpContext,bool> ownerAi,AdminAiPolicy aiPolicy)
    {
        object AiSettings(HttpContext ctx,AdminAiPolicy.State state)=>new{state.Revision,state.Enabled,configured=AdminAiModel.Configured(state.Effective),canChange=ownerAi(ctx),provider="local",settings=ownerAi(ctx)?state.Effective:null};
        admin.MapGet("/diagnostics/ai-settings",(HttpContext ctx)=>Results.Ok(AiSettings(ctx,aiPolicy.Read())));
        admin.MapPost("/diagnostics/ai-settings",(HttpContext ctx,AdminAiPolicy.Change req)=>{
            if(!authorizeAi(ctx))return Results.Unauthorized();
            if(!ownerAi(ctx))return Results.StatusCode(403);
            if(!AdminAiPolicy.Valid(req))return Results.BadRequest();
            var state=aiPolicy.Set(req);
            return state==null?Results.Conflict():Results.Ok(AiSettings(ctx,state));
        });
        admin.MapGet("/diagnostics/ai-models",async Task<IResult>(HttpContext ctx)=>{
            ctx.Response.Headers.CacheControl="no-store";
            if(!authorizeAi(ctx))return Results.Unauthorized();
            if(!ownerAi(ctx))return Results.StatusCode(403);
            if(ctx.Request.Query.Count!=0)return Results.BadRequest();
            var models=await AdminAiModel.List(ctx.RequestAborted);
            if(!authorizeAi(ctx))return Results.Unauthorized();
            return ownerAi(ctx)?Results.Ok(models):Results.StatusCode(403);
        });
        admin.MapGet("/diagnostics/ai-readiness",async Task<IResult>(HttpContext ctx)=>{
            ctx.Response.Headers.CacheControl="no-store";
            if(!authorizeAi(ctx))return Results.Unauthorized();
            if(ctx.Request.Query.Count!=0)return Results.BadRequest();
            using var lease=aiPolicy.Begin(ctx.RequestAborted,out var settings);
            if(lease==null)return Results.StatusCode(403);
            try{
                var result=await AdminAiModel.Probe(settings,lease.Token);
                if(lease.IsCancellationRequested)return Results.StatusCode(403);
                return authorizeAi(ctx)?Results.Ok(result):Results.Unauthorized();
            }catch(OperationCanceledException) when(!ctx.RequestAborted.IsCancellationRequested&&lease.IsCancellationRequested){return Results.StatusCode(403);}
        });
        admin.MapPost("/diagnostics/ai-ask", async Task<IResult>(HttpContext ctx,AdminAiModel.Request req) => {
            if(!authorizeAi(ctx))return Results.Unauthorized();
            if(ctx.Request.Query.Count!=0||!AdminAiModel.Valid(req))return Results.BadRequest();
            var sources=new List<AdminAiModel.Source>();
            if(req.StationId==null){
                if(req.GameKey!=null)return Results.BadRequest();
                foreach(var tool in AdminAiTools.Descriptors){
                    var name=tool.Name;
                    sources.Add(new(name,tool.Description,()=>AdminAiTools.Invoke(name,System.Text.Json.JsonSerializer.SerializeToElement(new{}),
                        ()=>AdminAiContext.Build(hardware.WithHealth(store.Views()),DateTimeOffset.UtcNow),
                        workerDiagnostics.Snapshot,()=>diagnosticStore.Read(null,null,200))!));
                }
            }else{
                var id=req.StationId;
                if(!Guid.TryParseExact(id,"N",out var guid)||id!=guid.ToString("N"))return Results.BadRequest();
                if(!store.Exists(id))return Results.NotFound();
                AgentView Pc()=>store.Views().FirstOrDefault(a=>a.Id==id)??throw new InvalidOperationException("Station no longer registered");
                sources.Add(new("station","Состояние и события выбранной станции",()=>{
                    var pc=Pc();var now=DateTimeOffset.UtcNow;
                    return AdminAiStation.Build(pc,hardware.ReadRecommendationInput(pc,now),
                        hardware.ReadFleetRestarts([pc],7,200,0,null,null,now),software.ReadAssessments(id,vendorCatalog.View(),now).Sample,now);
                }));
                if(req.GameKey!=null){
                    if(!UsageCatalog.ValidName(req.GameKey)||UsageCatalog.Game(req.GameKey) is not {} game)return Results.BadRequest();
                    sources.Add(new("performance","Игровая производительность выбранной станции",()=>{
                        var pc=Pc();var now=DateTimeOffset.UtcNow;
                        return AdminAiPerformance.Build(pc,game,analytics.ComparePerformance([pc],game,24,now),
                            analytics.ReadHourly([pc],game,true,24,now),hardware.ReadRecommendationInput(pc,now).Latest,traffic.Read(pc,false),now);
                    }));
                }
            }
            using var lease=aiPolicy.Begin(ctx.RequestAborted,out var settings);
            if(lease==null)return Results.Json(new{error="Admin AI отключён старшим администратором."},statusCode:403);
            try{
                var result=await AdminAiModel.Ask(req,sources.ToArray(),settings,()=>authorizeAi(ctx)&&!lease.IsCancellationRequested,lease.Token);
                // Policy revocation is not a personal-session authentication failure.
                return lease.IsCancellationRequested&&!ctx.RequestAborted.IsCancellationRequested?Results.StatusCode(403):result;
            }
            catch(OperationCanceledException) when(!ctx.RequestAborted.IsCancellationRequested&&lease.IsCancellationRequested){return Results.StatusCode(403);}
        });
        admin.MapGet("/diagnostics/ai-tools", (HttpContext ctx) => {
            if(ctx.Request.Query.Count!=0)return Results.BadRequest();
            return Results.Ok(AdminAiTools.List());
        });
        admin.MapGet("/diagnostics/ai-tools/{name}", (HttpContext ctx,string name) => {
            if(ctx.Request.Query.Count!=0)return Results.BadRequest();
            if(!AdminAiTools.Known(name))return Results.NotFound();
            var value=AdminAiTools.Invoke(name,System.Text.Json.JsonSerializer.SerializeToElement(new{}),
                ()=>AdminAiContext.Build(hardware.WithHealth(store.Views()),DateTimeOffset.UtcNow),
                workerDiagnostics.Snapshot,()=>diagnosticStore.Read(null,null,200));
            return value==null?Results.NotFound():Results.Ok(value);
        });
        admin.MapGet("/diagnostics/ai-performance/{id}/{gameKey}", (HttpContext ctx,string id,string gameKey) => {
            if(ctx.Request.Query.Count!=0||!Guid.TryParseExact(id,"N",out var guid)||id!=guid.ToString("N")||
                !UsageCatalog.ValidName(gameKey)||UsageCatalog.Game(gameKey) is not {} game)return Results.BadRequest();
            if(store.Views().FirstOrDefault(a=>a.Id==id) is not {} pc)return Results.NotFound();
            var now=DateTimeOffset.UtcNow;
            return Results.Ok(AdminAiPerformance.Build(pc,game,analytics.ComparePerformance([pc],game,24,now),
                analytics.ReadHourly([pc],game,true,24,now),hardware.ReadRecommendationInput(pc,now).Latest,traffic.Read(pc,false),now));
        });
        admin.MapGet("/diagnostics/ai-station/{id}", (HttpContext ctx,string id) => {
            if(ctx.Request.Query.Count!=0||!Guid.TryParseExact(id,"N",out var guid)||id!=guid.ToString("N"))return Results.BadRequest();
            if(store.Views().FirstOrDefault(a=>a.Id==id) is not {} pc)return Results.NotFound();
            var now=DateTimeOffset.UtcNow;
            var hw=hardware.ReadRecommendationInput(pc,now);
            var restarts=hardware.ReadFleetRestarts([pc],7,200,0,null,null,now);
            var sw=software.ReadAssessments(id,vendorCatalog.View(),now);
            return Results.Ok(AdminAiStation.Build(pc,hw,restarts,sw.Sample,now));
        });
        admin.MapGet("/diagnostics/ai-context", (HttpContext ctx) => {
            ctx.Response.Headers.CacheControl="no-store";
            return Results.Ok(AdminAiContext.Build(hardware.WithHealth(store.Views()),DateTimeOffset.UtcNow));
        });
        admin.MapGet("/diagnostics/stations", (string? stationId, string? component, string? severity, int? limit) =>
        {
            if (StationDiagnostics.FilterError(stationId, component, severity) is {} error) return Results.BadRequest(new { error });
            return Results.Ok(stationDiagnostics.Read(stationId, component, severity, limit ?? 100));
        });
        admin.MapGet("/diagnostics/maintenance",(string? status,string? query,int? page,int? size,string? stationId)=>{
            if(stationId!=null&&!Guid.TryParseExact(stationId,"N",out _))return Results.BadRequest();
            if(!FleetMaintenance.Valid(status,query)||page is <0 or >10000||size is not (null or 25 or 50 or 100))return Results.BadRequest();
            return Results.Ok(hardware.ReadFleetMaintenance(store.Views(),status,query,page??0,size??25,DateTimeOffset.UtcNow,stationId));
        });
        admin.MapGet("/diagnostics/recommendations/{id}",(string id)=>{
            if(!Guid.TryParseExact(id,"N",out _))return Results.BadRequest(new {error="Неверный ID станции."});
            if(store.Views().FirstOrDefault(a=>a.Id==id) is not {} pc)return Results.NotFound();
            var now=DateTimeOffset.UtcNow;var sw=software.ReadAssessments(id,vendorCatalog.View(),now);
            return Results.Ok(StationRecommendations.Evaluate(pc,hardware.ReadRecommendationInput(pc,now),sw.Sample,sw.Assessments,traffic.Read(pc,false),now));
        });
        admin.MapGet("/diagnostics/workers", () => Results.Ok(workerDiagnostics.Snapshot()));
        admin.MapGet("/diagnostics/errors", (string? severity, string? errorId, int? limit) =>
        {
            if (DiagnosticStore.FilterError(severity, errorId) is {} error) return Results.BadRequest(new { error });
            var view = diagnosticStore.Read(severity, errorId, limit ?? 100);
            return Results.Ok(new { entries = view.Entries.Select(e => new { e.Id, e.At, e.Severity, e.Code, e.Component, e.Context, e.ErrorId, e.Status, recommendation = DiagnosticStore.Recommendation(e.Code) }), view.DroppedSinceStart, view.RetentionDays, view.MaxEntries });
        });
    }
}
