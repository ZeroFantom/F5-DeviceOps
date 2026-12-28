using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using F5.Shared;

sealed class GuestSupport {
    readonly object gate=new();
    readonly GuestBrowserRequests browserRequests=new();
    readonly string configPath,knowledgePath,networkPath,automationPath,displayPath,peripheralPath,explorationPath;
    readonly HashSet<string> uiAutomation,displayChanges,peripheralChanges,windowExploration;
    readonly HashSet<string> networkTools;
    readonly Dictionary<string,long> networkRevocations=new(StringComparer.Ordinal);

    /// <summary>Отзыв любой из двух политик инвалидирует разрешение даже при повторном включении до следующего опроса.</summary>
    void RevokeNetwork(IEnumerable<string> stations){
        foreach(var station in stations)networkRevocations[station]=networkRevocations.GetValueOrDefault(station)+1;
    }

    internal T ObserveNetwork<T>(string id,Func<bool,bool,long,T> observe){
        lock(gate)return observe(networkTools.Contains(id),accountsEnabled.Contains(id),networkRevocations.GetValueOrDefault(id));
    }
    readonly HashSet<string> enabled;
    readonly string accountsPath;
    readonly HashSet<string> accountsEnabled;
    readonly string hiddenWidgetsPath;
    readonly HashSet<string> hiddenWidgets;
    readonly Dictionary<string,List<GuestNotice>> queues=new();
    readonly NoticeReceipts receipts=new();
    readonly Dictionary<string,DateTimeOffset> centerSent=new();
    readonly SemaphoreSlim refreshing=new(1,1);
    GuestKnowledge knowledge;
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    static readonly HttpClient Http=new(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(20)};
    record Config(string[] AgentIds,bool Enabled,bool Confirmed);
    record WidgetConfig(string[] AgentIds,bool? Enabled,bool Confirmed);
    record NoticeRequest(string[] AgentIds,string Kind,string Text,bool Confirmed,int? DurationSeconds=null,bool Track=false);
    public GuestSupport(string root){
        configPath=Path.Combine(root,"guest-support.json");knowledgePath=Path.Combine(root,"guest-knowledge.json");networkPath=Path.Combine(root,"guest-network-tools.json");networkTools=new HashSet<string>(Read<string[]>(networkPath)??[],StringComparer.Ordinal);
        enabled=new HashSet<string>(Read<string[]>(configPath)??[],StringComparer.Ordinal);
        accountsPath=Path.Combine(root,"guest-accounts-enabled.json");
        accountsEnabled=new HashSet<string>(File.Exists(accountsPath)?Read<string[]>(accountsPath)??[]:enabled.ToArray(),StringComparer.Ordinal);
        if(!File.Exists(accountsPath))Save(accountsPath,accountsEnabled.ToArray());
        // Store opt-outs so existing installations keep their desktop button after upgrade.
        hiddenWidgetsPath=Path.Combine(root,"guest-hidden-widgets.json");
        hiddenWidgets=new HashSet<string>(Read<string[]>(hiddenWidgetsPath)??[],StringComparer.Ordinal);
        automationPath=Path.Combine(root,"guest-ui-automation.json");uiAutomation=new HashSet<string>(Read<string[]>(automationPath)??[],StringComparer.Ordinal);
        displayPath=Path.Combine(root,"guest-display-changes.json");displayChanges=new HashSet<string>(Read<string[]>(displayPath)??[],StringComparer.Ordinal);
        peripheralPath=Path.Combine(root,"guest-peripheral-changes.json");peripheralChanges=new HashSet<string>(Read<string[]>(peripheralPath)??[],StringComparer.Ordinal);
        explorationPath=Path.Combine(root,"guest-window-exploration.json");windowExploration=new HashSet<string>(Read<string[]>(explorationPath)??[],StringComparer.Ordinal);
        knowledge=Read<GuestKnowledge>(knowledgePath)??new([]);
    }
    static T? Read<T>(string path) where T:class {try{return File.Exists(path)?JsonSerializer.Deserialize<T>(File.ReadAllText(path),Json):null;}catch{return null;}}
    static void Save<T>(string path,T value){var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";try{File.WriteAllText(tmp,JsonSerializer.Serialize(value,Json));File.Move(tmp,path,true);}finally{File.Delete(tmp);}}
    internal bool Enabled(string id){lock(gate)return enabled.Contains(id);}
    internal bool AccountsEnabled(string id){lock(gate)return accountsEnabled.Contains(id);}
    void Prune(){var now=DateTimeOffset.UtcNow;receipts.Prune(now);foreach(var id in queues.Keys.ToArray()){queues[id].RemoveAll(n=>n.Expires<=now);if(queues[id].Count==0)queues.Remove(id);}foreach(var id in centerSent.Where(x=>now-x.Value>TimeSpan.FromMinutes(2)).Select(x=>x.Key).ToArray())centerSent.Remove(id);}
    public GuestState State(string id){
        lock(gate){
            Prune();
            var active=enabled.Contains(id);
            var automation=active&&uiAutomation.Contains(id);
            return new(active,queues.TryGetValue(id,out var q)?q.OrderByDescending(n=>n.Kind=="center").ToArray():[],(active||accountsEnabled.Contains(id))&&networkTools.Contains(id),
                UiAutomation:automation,DisplayChanges:automation&&displayChanges.Contains(id),
                PeripheralChanges:automation&&peripheralChanges.Contains(id),WindowExploration:automation&&windowExploration.Contains(id),
                DesktopWidget:active&&!hiddenWidgets.Contains(id),AccountsEnabled:accountsEnabled.Contains(id));
        }
    }
    bool Ack(string id,GuestNoticeAck ack){
        lock(gate){
            Prune();
            if(!receipts.Accept(id,ack))return false;
            if(queues.TryGetValue(id,out var q))q.RemoveAll(x=>x.Id==ack.Id);
            return true;
        }
    }
    static string[] Targets(string[]? ids,Store store){if(ids==null||ids.Length is <1 or >100||ids.Any(id=>id==null||!Guid.TryParseExact(id,"N",out _)||!store.Exists(id)))throw new InvalidDataException("Выберите от 1 до 100 зарегистрированных ПК.");return ids.Distinct().ToArray();}
    static void CheckClubTargets(string[] ids,Store store){
        var club=store.RequireClub();
        if(ids.Any(id=>!string.Equals(store.ClubOf(id),club,StringComparison.Ordinal)))
            throw new InvalidDataException("Выберите зарегистрированные ПК текущего клуба.");
    }
    public void Map(RouteGroupBuilder admin,RouteGroupBuilder agent,Store store,RealtimeSignals signals,Func<HttpContext,string> bearer,GuestAccounts accounts){
        browserRequests.Map(admin,agent,store,accounts,Enabled,bearer);
        admin.MapGet("/guest-support/enabled-stations",()=>{
            // Never project notices, guest sessions or the knowledge base into the fleet view.
            var stations=store.Views();
            lock(gate)return Results.Ok(stations.Where(pc=>enabled.Contains(pc.Id)).Select(pc=>new{
                pc.Id,pc.Name,pc.Club,pc.Online,desktopWidget=!hiddenWidgets.Contains(pc.Id),networkTools=networkTools.Contains(pc.Id),uiAutomation=uiAutomation.Contains(pc.Id),
                displayChanges=uiAutomation.Contains(pc.Id)&&displayChanges.Contains(pc.Id),
                peripheralChanges=uiAutomation.Contains(pc.Id)&&peripheralChanges.Contains(pc.Id),
                windowExploration=uiAutomation.Contains(pc.Id)&&windowExploration.Contains(pc.Id)
            }).ToArray());
        });
        admin.MapGet("/guest-support/{id}",(string id)=>{
            if(!store.Exists(id))return Results.NotFound();
            var state=State(id);
            return Results.Ok(new{state.Enabled,state.DesktopWidget,state.NetworkTools,state.UiAutomation,
                state.DisplayChanges,state.PeripheralChanges,state.WindowExploration,state.AccountsEnabled,sources=Sources()});
        });
        admin.MapPost("/guest-support/config",(HttpContext ctx,Config req)=>{
            if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
            try{var ids=Targets(req.AgentIds,store);CheckClubTargets(ids,store);if(!req.Confirmed)return Results.BadRequest(new{error="Подтвердите изменение режима поддержки."});
                accounts.ApplySupportPolicy(ids,true,()=>{
                    // AI policy changes must not revoke account leases.
                    CheckClubTargets(ids,store);
                    lock(gate){var next=new HashSet<string>(enabled);foreach(var id in ids){if(req.Enabled)next.Add(id);else next.Remove(id);}Save(configPath,next.ToArray());enabled.Clear();enabled.UnionWith(next);}
                });
                foreach(var id in ids)signals.Wake(id,false);return Results.NoContent();
            }catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}
        });
        admin.MapPost("/guest-support/accounts",(HttpContext ctx,Config req)=>{
            if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
            try{
                var ids=Targets(req.AgentIds,store);CheckClubTargets(ids,store);
                if(!req.Confirmed)return Results.BadRequest(new{error="Подтвердите изменение доступа к гостевым аккаунтам."});
                accounts.ApplySupportPolicy(ids,req.Enabled,()=>{
                    CheckClubTargets(ids,store);
                    lock(gate){
                        var next=new HashSet<string>(accountsEnabled,StringComparer.Ordinal);
                        foreach(var id in ids){if(req.Enabled)next.Add(id);else next.Remove(id);}
                        Save(accountsPath,next.ToArray());accountsEnabled.Clear();accountsEnabled.UnionWith(next);
                        if(!req.Enabled)RevokeNetwork(ids);
                    }
                });
                foreach(var id in ids)signals.Wake(id,false);
                return Results.NoContent();
            }catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}
        });
        admin.MapPost("/guest-support/desktop-widget",(HttpContext ctx,WidgetConfig req)=>{
            if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
            if(!req.Confirmed||req.Enabled is not bool show)return Results.BadRequest(new{error="Укажите и подтвердите видимость виджета."});
            string[] ids;
            try{ids=Targets(req.AgentIds,store);}
            catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}
            lock(gate){
                if(ids.Any(id=>!enabled.Contains(id)))return Results.BadRequest(new{error="Сначала включите гостевой AI на выбранных ПК."});
                var next=new HashSet<string>(hiddenWidgets,StringComparer.Ordinal);
                if(show)next.ExceptWith(ids);else next.UnionWith(ids);
                Save(hiddenWidgetsPath,next.ToArray());
                hiddenWidgets.Clear();
                hiddenWidgets.UnionWith(next);
            }
            // Only refresh the UI. Do not revoke the guest session or change model and tool permissions.
            foreach(var id in ids)signals.Wake(id,false);
            return Results.NoContent();
        });
        admin.MapPost("/guest-support/network",(Config req)=>{
            try{var ids=Targets(req.AgentIds,store);if(!req.Confirmed)return Results.BadRequest(new{error="Требуется подтверждение."});
                lock(gate){var next=new HashSet<string>(networkTools);foreach(var id in ids){if(req.Enabled){if(!accountsEnabled.Contains(id)&&!enabled.Contains(id))return Results.BadRequest(new{error="Сначала включите гостевые аккаунты."});next.Add(id);}else next.Remove(id);}Save(networkPath,next.ToArray());networkTools.Clear();networkTools.UnionWith(next);if(!req.Enabled)RevokeNetwork(ids);}
                foreach(var id in ids)signals.Wake(id,false);return Results.NoContent();
            }catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}
        });
        admin.MapPost("/guest-support/ui-automation",(Config req)=>{
            try{var ids=Targets(req.AgentIds,store);if(!req.Confirmed)return Results.BadRequest(new{error="Требуется подтверждение."});
                lock(gate){var next=new HashSet<string>(uiAutomation);foreach(var id in ids){if(req.Enabled){if(!enabled.Contains(id))return Results.BadRequest(new{error="Сначала включите поддержку."});next.Add(id);}else next.Remove(id);}Save(automationPath,next.ToArray());uiAutomation.Clear();uiAutomation.UnionWith(next);}
                foreach(var id in ids)signals.Wake(id,false);return Results.NoContent();
            }catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}
        });
        admin.MapPost("/guest-support/display-changes",(Config req)=>{
            try{var ids=Targets(req.AgentIds,store);if(!req.Confirmed)return Results.BadRequest(new{error="Требуется подтверждение."});
                lock(gate){var next=new HashSet<string>(displayChanges);foreach(var id in ids){if(req.Enabled){if(!enabled.Contains(id)||!uiAutomation.Contains(id))return Results.BadRequest(new{error="Сначала включите поддержку и гостевые сценарии."});next.Add(id);}else next.Remove(id);}Save(displayPath,next.ToArray());displayChanges.Clear();displayChanges.UnionWith(next);}
                foreach(var id in ids)signals.Wake(id,false);return Results.NoContent();
            }catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}
        });
        admin.MapPost("/guest-support/peripheral-changes",(Config req)=>{
            try{var ids=Targets(req.AgentIds,store);if(!req.Confirmed)return Results.BadRequest(new{error="Требуется подтверждение."});
                lock(gate){var next=new HashSet<string>(peripheralChanges);foreach(var id in ids){if(req.Enabled){if(!enabled.Contains(id)||!uiAutomation.Contains(id))return Results.BadRequest(new{error="Сначала включите поддержку и гостевые сценарии."});next.Add(id);}else next.Remove(id);}Save(peripheralPath,next.ToArray());peripheralChanges.Clear();peripheralChanges.UnionWith(next);}
                foreach(var id in ids)signals.Wake(id,false);return Results.NoContent();
            }catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}
        });
        admin.MapPost("/guest-support/window-exploration",(Config req)=>{
            try{var ids=Targets(req.AgentIds,store);if(!req.Confirmed)return Results.BadRequest(new{error="Требуется подтверждение."});
                lock(gate){var next=new HashSet<string>(windowExploration);foreach(var id in ids){if(req.Enabled){if(!enabled.Contains(id)||!uiAutomation.Contains(id))return Results.BadRequest(new{error="Сначала включите поддержку и гостевые сценарии."});next.Add(id);}else next.Remove(id);}Save(explorationPath,next.ToArray());windowExploration.Clear();windowExploration.UnionWith(next);}
                foreach(var id in ids)signals.Wake(id,false);return Results.NoContent();
            }catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}
        });
        admin.MapGet("/guest-support/notice/{batch}",(string batch)=>{
            if(!Guid.TryParseExact(batch,"N",out _))return Results.BadRequest();
            lock(gate)return Results.Ok(receipts.Read(batch,DateTimeOffset.UtcNow));
        });
        admin.MapPost("/guest-support/notice",(HttpContext ctx,NoticeRequest req)=>{
            if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
            try{
                var ids=Targets(req.AgentIds,store);
                var text=req.Text?.Trim();
                if(!req.Confirmed||req.Kind is not ("center" or "toast")||string.IsNullOrWhiteSpace(text)||text.Length>1000||text.Any(c=>char.IsControl(c)&&c!='\n'&&c!='\r'&&c!='\t'))
                    return Results.BadRequest(new{error="Подтвердите сообщение длиной 1–1000 символов и выберите тип."});
                var center=req.Kind=="center";
                var batch=Guid.NewGuid().ToString("N");
                var maxSeconds=center?30:300;
                if(req.DurationSeconds is {} duration&&(duration<1||duration>maxSeconds))
                    return Results.BadRequest(new{error=$"Выберите длительность от 1 до {maxSeconds} секунд."});
                var result=new List<object>();
                var online=store.Views().Where(a=>a.Online).ToDictionary(a=>a.Id,a=>a.Snapshot?.AgentVersion);
                lock(gate){
                    Prune();
                    var now=DateTimeOffset.UtcNow;
                    // This is the delivery deadline. The display timer starts on the Agent.
                    var expires=center?now.AddMinutes(2):now.AddSeconds(20);
                    foreach(var id in ids){
                        if(!online.TryGetValue(id,out var version)){result.Add(new{id,status="offline"});continue;}
                        var timed=Version.TryParse(version,out var agentVersion)&&agentVersion>=new Version(1,1,18);
                        if(!timed&&req.DurationSeconds is not (null or 5)){result.Add(new{id,status="skipped"});continue;}
                        if(center&&centerSent.TryGetValue(id,out var last)&&now-last<TimeSpan.FromMinutes(1)){result.Add(new{id,status="cooldown"});continue;}
                        if(!queues.TryGetValue(id,out var q))queues[id]=q=[];
                        if(!center)q.RemoveAll(x=>x.Kind=="toast");
                        if(q.Count>=3){result.Add(new{id,status="busy"});continue;}
                        q.Add(new(Guid.NewGuid().ToString("N"),req.Kind,text,expires,timed?req.DurationSeconds:null));
                        if(center)centerSent[id]=now;
                        if(req.Track){
                            receipts.Track(batch,id,q[^1]);
                            result.Add(new{id,status="queued",batch});
                        }else result.Add(new{id,status="queued"});
                        signals.Wake(id,false);
                    }
                }
                return Results.Ok(result);
            }catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}
        });
        admin.MapPost("/guest-support/knowledge/refresh",async (HttpContext ctx)=>{await Refresh(ctx.RequestAborted);return Results.Ok(Sources());});
        agent.MapGet("/guest-knowledge",(HttpContext ctx,string id)=>{if(!store.Auth(id,bearer(ctx)))return Results.Unauthorized();if(!Enabled(id))return Results.StatusCode(403);lock(gate)return Results.Ok(knowledge);});
        agent.MapPost("/guest-notice/ack",(HttpContext ctx,string id,GuestNoticeAck ack)=>{if(!store.Auth(id,bearer(ctx)))return Results.Unauthorized();if(!Guid.TryParseExact(ack.Id,"N",out _))return Results.BadRequest();return Ack(id,ack)?Results.NoContent():Results.BadRequest();});
    }
    object[] Sources(){lock(gate)return new[]{GuestSources.Rules,GuestSources.Langame}.Select(url=>{var s=knowledge.Sources.FirstOrDefault(x=>x.Url==url);return (object)new{url,fetched=s?.Fetched,fresh=s!=null&&DateTimeOffset.UtcNow-s.Fetched<TimeSpan.FromHours(24)};}).ToArray();}
    public async Task Run(CancellationToken ct){while(!ct.IsCancellationRequested){bool needed;lock(gate)needed=enabled.Count>0&&(knowledge.Sources.Length!=2||knowledge.Sources.Any(x=>DateTimeOffset.UtcNow-x.Fetched>TimeSpan.FromHours(6)));if(needed)await Refresh(ct);await Task.Delay(TimeSpan.FromMinutes(10),ct);}}
    public async Task Refresh(CancellationToken ct){
        if(!await refreshing.WaitAsync(0,ct))return;
        try{foreach(var url in new[]{GuestSources.Rules,GuestSources.Langame}){try{
            using var response=await Http.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,ct);response.EnsureSuccessStatusCode();if(response.Content.Headers.ContentLength>2*1024*1024)throw new IOException("Source size");
            await using var stream=await response.Content.ReadAsStreamAsync(ct);using var bytes=new MemoryStream();var buffer=new byte[16384];int n;while((n=await stream.ReadAsync(buffer,ct))>0){if(bytes.Length+n>2*1024*1024)throw new IOException("Source size");bytes.Write(buffer,0,n);}
            var plain=Extract(Encoding.UTF8.GetString(bytes.ToArray()),url);if(plain==null)continue;
            lock(gate){var next=new GuestKnowledge(knowledge.Sources.Where(x=>x.Url!=url).Append(new GuestSource(url,plain,DateTimeOffset.UtcNow)).ToArray());Save(knowledgePath,next);knowledge=next;}
        }catch(Exception) when(!ct.IsCancellationRequested){/* Preserve last successful snapshot. */}}}finally{refreshing.Release();}
    }
    internal static string? Extract(string html,string url){
        // Fixed public pages only. Strip executable/hidden markup, retain paragraph boundaries.
        var opts=RegexOptions.IgnoreCase|RegexOptions.Singleline;var timeout=TimeSpan.FromSeconds(2);
        var text=Regex.Replace(html,@"<(script|style|noscript|svg|iframe)\b[^>]*>.*?</\1\s*>","",opts,timeout);
        text=Regex.Replace(text,@"<!--.*?-->","",opts,timeout);
        text=Regex.Replace(text,@"</?(?:p|h[1-6]|li|div|br|tr|td|section|article)\b[^>]*>","\n",opts,timeout);
        text=WebUtility.HtmlDecode(Regex.Replace(text,@"<[^>]+>","",opts,timeout));
        text=string.Join("\n",text.Split('\n').Select(x=>Regex.Replace(x,@"\s+"," ").Trim()).Where(x=>x.Length>0));
        var start=url==GuestSources.Rules?"ОФИЦИАЛЬНОЕ УВЕДОМЛЕНИЕ":"Профиль ЛК гостя используется";
        var end=url==GuestSources.Rules?"Спать на территории центра":"передайте данные в техническую поддержку.";
        var i=text.IndexOf(start,StringComparison.OrdinalIgnoreCase);if(i<0)return null;
        var j=text.IndexOf(end,i,StringComparison.OrdinalIgnoreCase);if(j<0)return null;
        var lineEnd=text.IndexOf('\n',j);if(lineEnd<0)lineEnd=text.Length;
        var result=text[i..lineEnd];return result.Length is >=500 and <=65000?result:null;
    }
}
