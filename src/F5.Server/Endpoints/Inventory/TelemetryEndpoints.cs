using F5.Shared;

/// <summary>Маршруты телеметрии, инвентаризации, эталонов и сетевого лимита.</summary>
/// <remarks>Использует существующие проверки подтверждения, принадлежности станции и готовности измерений.</remarks>
internal static class TelemetryEndpoints
{
    /// <summary>Регистрирует аналитические и сетевые маршруты, включая подтверждённое изменение лимита.</summary>
    internal static void MapNetwork(RouteGroupBuilder admin,Store store,ClubAnalytics analytics,
        NetworkTrafficStore traffic,RouterTrafficLimits trafficLimits,EventStore events)
    {
        // Game titles are canonical display names (e.g. PUBG: BATTLEGROUNDS), not process names.
        static bool ValidSubject(string name,bool game)=>UsageCatalog.ValidName(name)||game&&UsageCatalog.GameTitles.Contains(name,StringComparer.Ordinal);
        admin.MapGet("/analytics",(string? id,int? days)=>{var all=store.Views();if(id!=null&&!all.Any(a=>a.Id==id))return Results.NotFound();return Results.Ok(analytics.Read(id==null?all:all.Where(a=>a.Id==id).ToArray(),days??7,DateTimeOffset.UtcNow));});
        admin.MapGet("/analytics/station-activity", (string? id, int? page) => {
            if (page is < 0 or > 10000 || id != null && !Guid.TryParseExact(id, "N", out _)) return Results.BadRequest();
            var all = store.Views();
            if (id != null && !all.Any(a => a.Id == id)) return Results.NotFound();
            return Results.Ok(analytics.ReadStationActivity(all, id, page ?? 0, DateTimeOffset.UtcNow));
        });
        admin.MapGet("/analytics/hourly",(string name,bool game,string? id,int? hours)=>{
            if(!ValidSubject(name,game)||hours is <1 or >168)return Results.BadRequest();
            var all=store.Views();if(id!=null&&!all.Any(a=>a.Id==id))return Results.NotFound();
            return Results.Ok(analytics.ReadHourly(id==null?all:all.Where(a=>a.Id==id).ToArray(),name,game,hours??24,DateTimeOffset.UtcNow));
        });
        admin.MapGet("/analytics/sessions",(string name,bool game,string? id,int? days,int? page)=>{
            if(!ValidSubject(name,game)||days is <1 or >90||page is <0 or >99)return Results.BadRequest();
            var all=store.Views();if(id!=null&&!all.Any(a=>a.Id==id))return Results.NotFound();
            return Results.Ok(analytics.ReadSessions(id==null?all:all.Where(a=>a.Id==id).ToArray(),name,game,days??7,page??0,DateTimeOffset.UtcNow));
        });
        admin.MapGet("/analytics/frames",(string name,string? id,int? hours)=>{
            if(!ValidSubject(name,true)||hours is <1 or >168)return Results.BadRequest();
            var all=store.Views();if(id!=null&&!all.Any(a=>a.Id==id))return Results.NotFound();
            return Results.Ok(analytics.ReadFrames(id==null?all:all.Where(a=>a.Id==id).ToArray(),name,hours??24,DateTimeOffset.UtcNow));
        });
        admin.MapGet("/analytics/performance",(string name,int? hours)=>{
            if(!ValidSubject(name,true)||hours is <1 or >168)return Results.BadRequest();
            return Results.Ok(analytics.ComparePerformance(store.Views(),name,hours??24,DateTimeOffset.UtcNow));
        });
        admin.MapGet("/analytics/heatmap",(string? name,bool? game,string? id,int? days,int? offset)=>{
            if(name!=null&&!ValidSubject(name,game??true)||days is <1 or >30||offset is < -720 or >840||offset.HasValue&&offset.Value%60!=0)return Results.BadRequest();
            var all=store.Views();if(id!=null&&!all.Any(a=>a.Id==id))return Results.NotFound();
            return Results.Ok(analytics.ReadHeatmap(id==null?all:all.Where(a=>a.Id==id).ToArray(),name,game??true,days??7,offset??0,DateTimeOffset.UtcNow));
        });
        admin.MapPost("/network-traffic/{id}/control",(string id,NetworkAction request,HttpContext context)=>{
            if(!AdminSessions.SameOrigin(context))return Results.StatusCode(403);
            if(!store.Exists(id))return Results.NotFound();
            var response=traffic.Schedule(id,request);
            if(response is IStatusCodeHttpResult {StatusCode:200})
                events.Audit($"station network pc={id} action={request.Action} adapter={request.AdapterId} mbps={request.Mbps}");
            return response;
        });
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
        admin.MapGet("/software/games",(string? query,int? page,int? size)=>
            !GameInventoryCatalog.Valid(query,page,size)?Results.BadRequest():Results.Ok(
                software.ReadGameCatalog(store.Views(),query,page??0,size??25,DateTimeOffset.UtcNow)));
        admin.MapGet("/software/baselines", ()=>software.Baselines());
        admin.MapPost("/software/baselines", (Dictionary<string,string> req)=>{try{software.Set(req);return Results.NoContent();}catch(InvalidDataException e){return Results.BadRequest(new {error=e.Message});}});
        admin.MapGet("/hardware/seat-preferences",()=>Results.Ok(hardware.ReadSeats(store.Views(),DateTimeOffset.UtcNow)));
        admin.MapPost("/agents/{id}/hardware/monitor-lookup",async(string id,MonitorSources.Request req,HttpContext ctx)=>{
            if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
            if(store.Views().FirstOrDefault(a=>a.Id==id) is not {} a)return Results.NotFound();
            try{
                var result=await hardware.LookupSeat(a,req,ctx.RequestAborted);
                return result==null?Results.BadRequest(new{error="Проверьте точную модель и адрес официального источника."}):Results.Ok(result);
            }catch(Exception e) when(e is HttpRequestException or InvalidDataException or System.Text.Json.JsonException or OperationCanceledException or System.Text.RegularExpressions.RegexMatchTimeoutException){
                return Results.Conflict(new{error="Источник недоступен, формат не поддерживается или достигнут лимит. Сохранённые данные не изменены."});
            }
        });
        admin.MapPost("/agents/{id}/hardware/monitor-passport",(string id,SeatPreferences.Update req,HttpContext ctx)=>{
            if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
            if(!SeatPreferences.Valid(req))return Results.BadRequest(new{error="Проверьте характеристики и подтверждение."});
            if(store.Views().FirstOrDefault(a=>a.Id==id) is not {} a)return Results.NotFound();
            return hardware.SaveSeatPassport(a,req,DateTimeOffset.UtcNow)?Results.NoContent():Results.Conflict(new{error="Модель или версия паспорта изменилась. Обновите список."});
        });
        admin.MapGet("/hardware/load",()=>Results.Ok(hardware.LiveLoad(store.Views())));
        admin.MapGet("/hardware/configuration",(string? status,string? query,int? page,int? size,string? stationId)=>{
            if(stationId!=null&&!Guid.TryParseExact(stationId,"N",out _))return Results.BadRequest();
            if(!ConfigurationProfiles.FilterValid(status,query)||page is <0 or >10000||size is not (null or 25 or 50 or 100))return Results.BadRequest();
            return Results.Ok(hardware.ReadConfigurationProfiles(store.Views(),status,query,page??0,size??25,DateTimeOffset.UtcNow,stationId));
        });
        admin.MapGet("/hardware/catalog",(string? category,string? query,string? manufacturer,bool? freshOnly,int? page,int? size,string? stationId)=>{
            if(stationId!=null&&!Guid.TryParseExact(stationId,"N",out _))return Results.BadRequest();
            if(!FleetInventory.FilterValid(category,query,manufacturer)||page is <0 or >10000||size is not (null or 25 or 50 or 100))return Results.BadRequest();
            return Results.Ok(hardware.ReadCatalog(store.Views(),category,query,manufacturer,freshOnly??false,page??0,size??25,DateTimeOffset.UtcNow,stationId));
        });
        admin.MapGet("/incidents",(string? id,int? days,int? limit,int? offset,int? eventId,string? origin,string? process,uint? reasonCode)=>{
            process=process?.ToLowerInvariant();
            if(process!=null&&!RestartEvidenceRules.ProcessName(process)||days is <1 or >7||limit is <1 or >200)return Results.BadRequest();
            if(eventId!=null&&eventId is not (41 or 1074 or 6008 or 1001)||origin!=null&&origin is not ("unknown" or "telegram" or F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin or "local-service")||offset<0)return Results.BadRequest();
            var stations=store.Views();
            if(id!=null&&!stations.Any(a=>a.Id==id))return Results.NotFound();
            return Results.Ok(hardware.ReadFleetRestarts(id==null?stations:stations.Where(a=>a.Id==id).ToArray(),days??7,limit??50,offset??0,eventId,origin,DateTimeOffset.UtcNow,process,reasonCode,includeCoverage:true));
        });
        admin.MapGet("/agents/{id}/hardware", (string id) => store.Views().FirstOrDefault(a=>a.Id==id) is {} a ? Results.Ok(hardware.ReadStation(a)) : Results.NotFound());
        admin.MapPost("/agents/{id}/hardware/preparation-recheck",(string id,PreparationRecheckRequest req,HttpContext ctx)=>{
            if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
            if(!req.Confirm)return Results.BadRequest(new{error="Подтвердите проверку выбранного ПК."});
            if(store.Views().FirstOrDefault(a=>a.Id==id) is not {} a)return Results.NotFound();
            var latest=hardware.ReadRecommendationInput(a,DateTimeOffset.UtcNow).Latest;
            if(!a.ServiceOnline||latest?.Sample.PreparationSupported!=true||DateTimeOffset.UtcNow-latest.At>TimeSpan.FromMinutes(3))
                return Results.Conflict(new{error="Нужна новая совместимая служба и свежая телеметрия."});
            return Results.Ok(store.Batch(new BatchJob([id],MaintenanceJobs.PreparationRecheck),F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin));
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
