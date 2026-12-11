using F5.Shared;

/// <summary>Административные маршруты чтения диагностических данных.</summary>
/// <remarks>Регистрация только в существующей административной группе; ошибки хранилища
/// обрабатываются общим ApiDiagnostics, а ошибки входного фильтра возвращают 400.</remarks>
internal static class DiagnosticEndpoints
{
    /// <summary>Регистрирует журналы, фоновые задачи и рекомендации без изменения политик станции.</summary>
    internal static void Map(RouteGroupBuilder admin,StationDiagnostics stationDiagnostics,DiagnosticStore diagnosticStore,
        WorkerDiagnostics workerDiagnostics,Store store,HardwareStore hardware,SoftwareStore software,
        VendorCatalog vendorCatalog,NetworkTrafficStore traffic,ClubAnalytics analytics)
    {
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
        admin.MapGet("/diagnostics/maintenance",(string? status,string? query,int? page,int? size)=>{
            if(!FleetMaintenance.Valid(status,query)||page is <0 or >10000||size is not (null or 25 or 50 or 100))return Results.BadRequest();
            return Results.Ok(hardware.ReadFleetMaintenance(store.Views(),status,query,page??0,size??25,DateTimeOffset.UtcNow));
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
