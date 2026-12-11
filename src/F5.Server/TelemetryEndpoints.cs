using F5.Shared;

/// <summary>Маршруты телеметрии, инвентаризации, эталонов и сетевого лимита.</summary>
/// <remarks>Использует существующие проверки подтверждения, принадлежности станции и готовности измерений.</remarks>
internal static class TelemetryEndpoints
{
    /// <summary>Регистрирует аналитические и сетевые маршруты, включая подтверждённое изменение лимита.</summary>
    internal static void MapNetwork(RouteGroupBuilder admin,Store store,ClubAnalytics analytics,
        NetworkTrafficStore traffic,RouterTrafficLimits trafficLimits,EventStore events)
    {
        admin.MapGet("/analytics",(string? id,int? days)=>{var all=store.Views();if(id!=null&&!all.Any(a=>a.Id==id))return Results.NotFound();return Results.Ok(analytics.Read(id==null?all:all.Where(a=>a.Id==id).ToArray(),days??7,DateTimeOffset.UtcNow));});
        admin.MapGet("/network-traffic",()=>Results.Ok(store.Views().Select(a=>traffic.Read(a,false))));
        admin.MapGet("/network-traffic/{id}",(string id)=>store.Views().FirstOrDefault(a=>a.Id==id) is {} a?Results.Ok(traffic.Read(a,true)):Results.NotFound());
        admin.MapGet("/network-traffic/{id}/limit",async Task<IResult>(string id,HttpContext ctx)=>store.Views().Any(a=>a.Id==id)?Results.Ok(await trafficLimits.Read(id,ctx.RequestAborted)):Results.NotFound());
        admin.MapPost("/network-traffic/{id}/limit",async Task<IResult>(string id,TrafficLimitRequest req,HttpContext ctx)=>{var all=store.Views();if(!all.Any(a=>a.Id==id))return Results.NotFound();var result=await trafficLimits.Change(id,traffic.Target(id,all),req,ctx.RequestAborted);events.Audit("traffic limit requested pc="+id+" mbps="+req.Mbps);return result;});
    }

    /// <summary>Регистрирует чтение оборудования и ПО, а также сохранение подтверждённых эталонов.</summary>
    sealed record PreparationRecheckRequest(bool Confirm);
    internal static void MapInventory(RouteGroupBuilder admin,Store store,SoftwareStore software,
        VendorCatalog vendorCatalog,HardwareStore hardware)
    {
        admin.MapGet("/agents/{id}/software", (string id)=>store.Exists(id)?Results.Ok(software.Read(id,vendorCatalog.View(),store.RgbSnapshot(id))):Results.NotFound());
        admin.MapGet("/software/baselines", ()=>software.Baselines());
        admin.MapPost("/software/baselines", (Dictionary<string,string> req)=>{try{software.Set(req);return Results.NoContent();}catch(InvalidDataException e){return Results.BadRequest(new {error=e.Message});}});
        admin.MapGet("/incidents",(string? id,int? days,int? limit,int? offset,int? eventId,string? origin)=>{
            if(eventId!=null&&eventId is not (41 or 1074 or 6008 or 1001)||origin!=null&&origin is not ("unknown" or "telegram" or "admin-api" or "local-service")||offset<0)return Results.BadRequest();
            var stations=store.Views();
            if(id!=null&&!stations.Any(a=>a.Id==id))return Results.NotFound();
            return Results.Ok(hardware.ReadFleetRestarts(id==null?stations:stations.Where(a=>a.Id==id).ToArray(),days??7,limit??50,offset??0,eventId,origin,DateTimeOffset.UtcNow));
        });
        admin.MapGet("/agents/{id}/hardware", (string id) => store.Views().FirstOrDefault(a=>a.Id==id) is {} a ? Results.Ok(hardware.ReadStation(a)) : Results.NotFound());
        admin.MapPost("/agents/{id}/hardware/preparation-recheck",(string id,PreparationRecheckRequest req,HttpContext ctx)=>{
            if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
            if(!req.Confirm)return Results.BadRequest(new{error="Подтвердите проверку выбранного ПК."});
            if(store.Views().FirstOrDefault(a=>a.Id==id) is not {} a)return Results.NotFound();
            var latest=hardware.ReadRecommendationInput(a,DateTimeOffset.UtcNow).Latest;
            if(!a.ServiceOnline||latest?.Sample.PreparationSupported!=true||DateTimeOffset.UtcNow-latest.At>TimeSpan.FromMinutes(3))
                return Results.Conflict(new{error="Нужна новая совместимая служба и свежая телеметрия."});
            return Results.Ok(store.Batch(new BatchJob([id],MaintenanceJobs.PreparationRecheck),"admin-api"));
        });
        admin.MapPost("/agents/{id}/hardware/component-baseline", (string id,ComponentCaptureRequest req)=>{
            if(!req.Confirm)return Results.BadRequest(new {error="Требуется подтверждение сохранения эталона"});
            if(store.Views().FirstOrDefault(a=>a.Id==id) is not {} a)return Results.NotFound();
            if(!hardware.CaptureComponentBaseline(a,req.ReadingAt))return Results.Conflict(new {error="Нужен актуальный полный снимок комплектующих от работающей службы. Обновите данные ПК."});
            return Results.NoContent();
        });
        admin.MapPost("/agents/{id}/hardware/peripheral-baseline", (string id,PeripheralCaptureRequest req)=>{
            if(!req.Confirm)return Results.BadRequest(new {error="Требуется подтверждение сохранения эталона"});
            if(store.Views().FirstOrDefault(a=>a.Id==id) is not {} a)return Results.NotFound();
            if(!hardware.CapturePeripheralBaseline(a,req.InventoryAt))return Results.Conflict(new {error="Инвентаризация изменилась, устарела или недоступна. Обновите данные ПК."});
            return Results.NoContent();
        });
    }
}
