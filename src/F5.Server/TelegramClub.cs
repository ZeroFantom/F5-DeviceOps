using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using F5.Shared;

// One Telegram bot per club. Telegram users never receive the server administrator key.
sealed class TelegramClub
{
    public record Setup(string Club,string Token,string? BaseUrl,long[] UserIds);
    public record Employee(long UserId,string Name,string Role,string[] Permissions);
    public record EmployeeUpdate(Employee[] Employees);
    public record LocalBinding(long TelegramId,bool Confirm);
    static readonly string[] AllPermissions=["software","hardware","events","power-control","network-traffic","network-limit","process-view","process-close","job-notifications","guest-tickets","device-test","inventory","agent-fullscreen","restart-pc","restart-firmware","rgb-pc","rgb-mouse","browser-normal","browser-private","browser-no-private","fix-browser-privacy","fix-apex-diagnose","fix-windows-diagnose","fix-boot-diagnose","fix-storage-health","fix-windows-chkdsk-read","fix-windows-sfc-verify","fix-windows-dism-check","fix-windows-dism-scan","fix-windows-dism-restore","fix-windows-sfc-repair","fix-apex-network","fix-apex-network-restart","fix-apex-warp","fix-network-stage-zapret","update-software-scan","update-nvidia-check","update-nvidia-driver","update-nvidia-app","update-ghub","update-steam","launcher-review-steam","launcher-review-epic","launcher-review-riot","launcher-review-battlenet","launcher-review-tlauncher","software-review-msi","software-review-warp","software-review-fixnet"];
    static Employee Administrator(long id,string name="")=>new(id,name,"admin",AllPermissions);
    static Employee[] Employees(Saved s)=>(s.Employees??s.UserIds.Select(id=>Administrator(id)).ToArray()).Select(e=>Administrator(e.UserId,e.Name)).ToArray();
    static bool Allowed(Employee e,string permission)=>e.Role=="admin"&&AllPermissions.Contains(permission,StringComparer.Ordinal);
    static bool ValidEmployees(Employee[]? rows)=>rows!=null&&rows.Length<=100&&rows.All(e=>e!=null&&e.UserId>0&&e.UserId<=4503599627370495&&e.Name!=null&&e.Name.Length<=80)&&rows.Select(e=>e.UserId).Distinct().Count()==rows.Length;
    sealed record Saved(string Id,string Club,string TokenCipher,string BaseUrl,long[] UserIds,long BotId,string Username,Employee[]? Employees=null,HealthAlertPolicy? HealthAlerts=null,EquipmentAlertPolicy? EquipmentAlerts=null,GuestAlertPolicy? GuestAlerts=null);
    public record ActionRequest(string[] AgentIds,string Kind,string? Color,bool Confirmed,bool Notify=false,bool ConfirmServicing=false);
    public record ProcessAction(string LeaseId,int Pid,string StartedUtcTicks,bool Confirmed);
    sealed record Notice(string ClubId,long BotId,long User,string Kind,(string Pc,string Job)[] Jobs,DateTimeOffset Until);
    readonly System.Collections.Concurrent.ConcurrentQueue<Notice> notices=new();
    int noticeCount;
    bool Track(string clubId,long user,string kind,object[] results){
        var saved=Find(clubId); if(saved==null)return false;
        var jobs=results.Select(r=>JsonSerializer.SerializeToElement(r,Json)).Where(r=>r.GetProperty("status").GetString()=="queued").Select(r=>(r.GetProperty("id").GetString()!,r.GetProperty("jobId").GetString()!)).ToArray();
        if(jobs.Length==0)return false;
        if(Interlocked.Increment(ref noticeCount)>128){Interlocked.Decrement(ref noticeCount);return false;}
        notices.Enqueue(new(clubId,saved.BotId,user,kind,jobs,DateTimeOffset.UtcNow.AddHours(25)));return true;
    }
    public async Task DeliverNotices(Store store,EventStore events,CancellationToken ct){
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(15));
        while(await timer.WaitForNextTickAsync(ct)){
            var count=Math.Min(notices.Count,128);for(var i=0;i<count&&notices.TryDequeue(out var n);i++){
                var requeued=false;try{
                    var saved=Find(n.ClubId);var employee=saved==null?null:Employees(saved).FirstOrDefault(e=>e.UserId==n.User);
                    if(saved==null||saved.BotId!=n.BotId||employee==null||accounts.FindTelegram(n.User)==null||!Allowed(employee,"job-notifications")||!Allowed(employee,n.Kind)){continue;}
                    var jobs=n.Jobs.Select(j=>store.JobStatus(j.Pc,j.Job,saved.Club)).ToArray();
                    if(jobs.Any(j=>j!=null&&(j.State is "queued" or "delivered"))&&DateTimeOffset.UtcNow<n.Until){notices.Enqueue(n);requeued=true;continue;}
                    var ok=jobs.Count(j=>j?.State=="completed");var failed=jobs.Count(j=>j?.State is "failed" or "declined" or "expired");
                    // No raw installer output, token, or sensitive PC data is sent to chat.
                    var latest=Find(n.ClubId);var current=latest==null?null:Employees(latest).FirstOrDefault(e=>e.UserId==n.User);
                    if(latest!=null&&latest.BotId==n.BotId&&current!=null&&accounts.FindTelegram(n.User)!=null&&Allowed(current,"job-notifications")&&Allowed(current,n.Kind)){
                        await Call(protector.Unprotect(latest.TokenCipher),"sendMessage",new{chat_id=n.User,text=$"F5 · {latest.Club}\n{n.Kind}\nУспешно: {ok} / {jobs.Length}\nОшибка или истечение: {failed}\nНе подтверждено: {jobs.Length-ok-failed}"},ct);
                        events.Audit("telegram job notification delivered club="+n.ClubId);
                    }
                }catch(Exception) when(!ct.IsCancellationRequested){events.Audit("telegram job notification failed club="+n.ClubId);}finally{if(!requeued)Interlocked.Decrement(ref noticeCount);}
            }
        }
    }
    static string ProcessLeaseId(string club,long user,string lease)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("telegram:"+club+":"+user+":"+lease)))[..32].ToLowerInvariant();
    readonly string file; readonly IDataProtector protector; readonly AdminAccounts accounts; readonly SemaphoreSlim writes=new(1,1);
    readonly object gate=new(); readonly HttpClient http=new(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(15)};
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    Saved[] records;
    public TelegramClub(string dataDir,IDataProtectionProvider provider,AdminAccounts accounts){this.accounts=accounts;file=Path.Combine(dataDir,"telegram-clubs.json");protector=provider.CreateProtector("F5.Telegram.Bots.v1");records=File.Exists(file)?JsonSerializer.Deserialize<Saved[]>(File.ReadAllText(file),Json)??[]:[];}
    static object View(Saved s)=>new {s.Id,s.Club,s.BaseUrl,userIds=Employees(s).Select(e=>e.UserId).ToArray(),employees=Employees(s),s.BotId,s.Username,healthAlerts=s.HealthAlerts??new HealthAlertPolicy(Recipients:[]),equipmentAlerts=s.EquipmentAlerts??new EquipmentAlertPolicy(Recipients:[]),guestAlerts=s.GuestAlerts??new GuestAlertPolicy(Recipients:[])};
    public object[] List(){lock(gate)return records.Select(View).ToArray();}
    Saved? Find(string id){lock(gate)return records.FirstOrDefault(x=>x.Id==id);}
    void Save(Saved[] next){lock(gate){var temp=file+".tmp";File.WriteAllText(temp,JsonSerializer.Serialize(next,Json));File.Move(temp,file,true);records=next;}}
    async Task<JsonElement> Call(string token,string method,object body,CancellationToken ct){
        // Do not surface exceptions containing a URL with the bot token.
        try{using var r=await http.PostAsJsonAsync("https://api.telegram.org/bot"+token+"/"+method,body,ct);if(!r.IsSuccessStatusCode)throw new InvalidDataException("Telegram отклонил запрос ("+(int)r.StatusCode+").");var data=await r.Content.ReadFromJsonAsync<JsonElement>(Json,ct);if(!data.GetProperty("ok").GetBoolean())throw new InvalidDataException("Telegram не подтвердил операцию.");return data.GetProperty("result");}
        catch(InvalidDataException){throw;}catch(Exception){throw new InvalidDataException("Не удалось связаться с Telegram. Проверьте токен и доступ к api.telegram.org.");}
    }
    public async Task<object> Configure(Setup req,CancellationToken ct){
        if(string.IsNullOrWhiteSpace(req.Club)||req.Club.Length>80||req.UserIds is null||req.UserIds.Length>100||req.UserIds.Any(x=>x<=0||x>4503599627370495))throw new InvalidDataException("Нужны клуб и до 100 Telegram ID.");
        // Legacy BaseUrl requests remain readable but are not used; the club server stays local.
        await writes.WaitAsync(ct);try{
            Saved? old;lock(gate){if(records.Length>1)throw new InvalidDataException("Сохранено несколько старых подключений: сначала отключите лишние.");old=records.SingleOrDefault();if(old!=null&&!old.Club.Equals(req.Club.Trim(),StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("На сервере уже подключён бот. Отключите его перед сменой клуба.");}
            var token=string.IsNullOrWhiteSpace(req.Token)&&old!=null?protector.Unprotect(old.TokenCipher):req.Token?.Trim();
            if(token==null||!Regex.IsMatch(token,@"\A[0-9]{5,20}:[A-Za-z0-9_-]{20,100}\z"))throw new InvalidDataException("Некорректный токен BotFather.");
            var me=await Call(token,"getMe",new{},ct);var botId=me.GetProperty("id").GetInt64();var username=me.GetProperty("username").GetString()??"";
            lock(gate)if(records.Any(x=>x.BotId==botId&&x.Id!=old?.Id))throw new InvalidDataException("Этот бот уже привязан к другому клубу.");
            var id=old?.Id??Guid.NewGuid().ToString("N");
            var oldEmployees=old==null?Array.Empty<Employee>():Employees(old);
            var users=req.UserIds.Distinct().Select(u=>oldEmployees.FirstOrDefault(e=>e.UserId==u)??Administrator(u)).ToArray();
            // Bot configuration changes do not silently revoke or elevate existing users.
            if(old!=null)users=oldEmployees.Concat(users.Where(e=>!oldEmployees.Any(o=>o.UserId==e.UserId))).ToArray();
            if(users.Length>100)throw new InvalidDataException("Не более 100 сотрудников.");
            // Remove the former Mini App menu when switching an existing installation.
            await Call(token,"setChatMenuButton",new{menu_button=new{type="default"}},ct);
            await Call(token,"deleteWebhook",new{drop_pending_updates=false},ct);
            await Call(token,"setMyCommands",new{commands=new[]{new{command="start",description="Подключение к боту F5"},new{command="help",description="Доступные команды"},new{command="status",description="Состояние компьютеров клуба"}}},ct);
            var saved=new Saved(id,req.Club.Trim(),protector.Protect(token),"",users.Select(e=>e.UserId).ToArray(),botId,username,users,old?.BotId==botId?old.HealthAlerts:null,old?.BotId==botId?old.EquipmentAlerts:null,old?.BotId==botId?old.GuestAlerts:null);
            Save([saved]);return View(saved);
        }finally{writes.Release();}
    }
    public async Task<object?> SetEmployees(string id,Employee[] rows,CancellationToken ct){
        if(!ValidEmployees(rows))throw new InvalidDataException("Проверьте уникальные Telegram ID и имена администраторов (0–100).");
        await writes.WaitAsync(ct);try{var s=Find(id);if(s==null)return null;var next=s with{UserIds=rows.Select(e=>e.UserId).ToArray(),Employees=rows.Select(e=>Administrator(e.UserId,e.Name)).ToArray()};Save(records.Select(x=>x.Id==id?next:x).ToArray());return View(next);}finally{writes.Release();}
    }
    public async Task<object?> SetHealthAlerts(string id,HealthAlertPolicy p,CancellationToken ct){
        if(!HealthAlerts.Valid(p))throw new InvalidDataException("Проверьте пороги, интервал (30–1440 мин.) и до 10 получателей.");
        await writes.WaitAsync(ct);try{
            var s=Find(id);if(s==null)return null;
            if(p.Recipients!.Any(u=>!Employees(s).Any(e=>e.UserId==u&&Allowed(e,"hardware"))))throw new InvalidDataException("Получатели должны быть сотрудниками клуба с правом просмотра оборудования.");
            var next=s with{HealthAlerts=p};Save(records.Select(x=>x.Id==id?next:x).ToArray());return View(next);
        }finally{writes.Release();}
    }
    public async Task<object?> SetEquipmentAlerts(string id,EquipmentAlertPolicy p,CancellationToken ct){
        if(!EquipmentAlerts.Valid(p))throw new InvalidDataException("Проверьте интервал 5–60 мин. и до 10 получателей.");
        await writes.WaitAsync(ct);try{
            var s=Find(id);if(s==null)return null;
            if(p.Recipients!.Any(u=>!Employees(s).Any(e=>e.UserId==u&&Allowed(e,"hardware"))))throw new InvalidDataException("Получатели должны быть сотрудниками клуба с правом оборудования.");
            var next=s with{EquipmentAlerts=p with{Since=DateTimeOffset.UtcNow}};Save(records.Select(x=>x.Id==id?next:x).ToArray());return View(next);
        }finally{writes.Release();}
    }
    internal async Task<object?> SetGuestAlerts(string id,GuestAlertPolicy p,CancellationToken ct){
        if(!GuestTicketAlerts.Valid(p))throw new InvalidDataException("Выберите до 10 уникальных получателей.");
        await writes.WaitAsync(ct);try{
            var s=Find(id);if(s==null)return null;
            if(p.Recipients!.Any(u=>!Employees(s).Any(e=>e.UserId==u&&Allowed(e,"guest-tickets"))))throw new InvalidDataException("Получатели должны иметь право обработки обращений.");
            var next=s with{GuestAlerts=p with{Since=DateTimeOffset.UtcNow}};Save(records.Select(x=>x.Id==id?next:x).ToArray());return View(next);
        }finally{writes.Release();}
    }
    internal async Task DeliverGuestAlerts(Store store,Database database,EventStore events,CancellationToken ct){
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(15));
        while(await timer.WaitForNextTickAsync(ct)){
            try{
                Saved[] clubs;lock(gate)clubs=records.Where(s=>s.GuestAlerts?.Enabled==true).ToArray();
                if(clubs.Length==0)continue;
                int budget=10;var all=store.Views();
                foreach(var club in clubs){
                    if(budget==0)break;
                    var policy=club.GuestAlerts!;if(!GuestTicketAlerts.Valid(policy))continue;
                    var stations=all.Where(a=>string.Equals(a.Club,club.Club,StringComparison.OrdinalIgnoreCase)).ToDictionary(a=>a.Id,a=>a.Name,StringComparer.Ordinal);
                    foreach(var user in policy.Recipients!){
                        if(budget==0)break;ct.ThrowIfCancellationRequested();
                        if(accounts.FindTelegram(user)==null||!ReferenceEquals(Find(club.Id),club)||!Employees(club).Any(e=>e.UserId==user&&Allowed(e,"guest-tickets")))continue;
                        var batch=GuestTicketAlerts.Reserve(database,club.Id,club.BotId,user,policy,stations,DateTimeOffset.UtcNow);
                        if(batch.Length==0)continue;budget--;
                        if(accounts.FindTelegram(user)==null||!ReferenceEquals(Find(club.Id),club)){GuestTicketAlerts.Complete(database,club.Id,club.BotId,user,batch,"skipped");continue;}
                        string status="unconfirmed";
                        try{
                            await Call(protector.Unprotect(club.TokenCipher),"sendMessage",new{chat_id=user,text=GuestTicketAlerts.Message(club.Club,batch)},ct);
                            status="sent";
                        }catch(Exception) when(!ct.IsCancellationRequested){}
                        GuestTicketAlerts.Complete(database,club.Id,club.BotId,user,batch,status);
                        events.Audit("telegram guest ticket digest "+status+" club="+club.Id+" count="+batch.Length);
                    }
                }
            }catch(Exception) when(!ct.IsCancellationRequested){events.Audit("telegram guest ticket digest cycle failed");}
        }
    }
    public async Task DeliverEquipmentAlerts(Store store,Database database,EventStore events,CancellationToken ct){
        using var timer=new PeriodicTimer(TimeSpan.FromMinutes(1));
        while(await timer.WaitForNextTickAsync(ct)){
            try{
                Saved[] clubs;lock(gate)clubs=records.Where(s=>s.EquipmentAlerts?.Enabled==true).ToArray();
                if(clubs.Length==0)continue;
                var all=store.Views();var now=DateTimeOffset.UtcNow;var until=now.AddMinutes(-1);int budget=10;
                foreach(var club in clubs){
                    if(budget==0)break;
                    var policy=club.EquipmentAlerts!;
                    if(!EquipmentAlerts.Valid(policy)||policy.Since is not {} since||since>=until)continue;
                    var stations=all.Where(a=>string.Equals(a.Club,club.Club,StringComparison.OrdinalIgnoreCase)).ToArray();
                    var changes=EquipmentAlerts.Collect(database,stations,now);
                    foreach(var user in policy.Recipients!){
                        if(budget==0)break;ct.ThrowIfCancellationRequested();
                        if(!ReferenceEquals(Find(club.Id),club)||!Employees(club).Any(e=>e.UserId==user&&Allowed(e,"hardware")))continue;
                        var pending=EquipmentAlerts.Reserve(database,club.Id,club.BotId,user,policy,changes,now);
                        if(pending.Length==0)continue;
                        budget--;
                        if(!ReferenceEquals(Find(club.Id),club))continue;
                        try{if(accounts.FindTelegram(user)==null)continue;await Call(protector.Unprotect(club.TokenCipher),"sendMessage",new{chat_id=user,text=EquipmentAlerts.Message(club.Club,pending)},ct);events.Audit("telegram equipment digest delivered club="+club.Id);}
                        catch(Exception) when(!ct.IsCancellationRequested){events.Audit("telegram equipment digest failed club="+club.Id);}
                    }
                }
            }catch(Exception) when(!ct.IsCancellationRequested){events.Audit("telegram equipment digest cycle failed");}
        }
    }
    public async Task DeliverHealthAlerts(Store store,HardwareStore hardware,Database database,EventStore events,CancellationToken ct){
        using var timer=new PeriodicTimer(TimeSpan.FromMinutes(1));
        while(await timer.WaitForNextTickAsync(ct)){
            try{
                Saved[] clubs;lock(gate)clubs=records.Where(s=>s.HealthAlerts?.Enabled==true).ToArray();
                if(clubs.Length==0)continue;
                var all=hardware.WithHealth(store.Views());int budget=10;var now=DateTimeOffset.UtcNow;
                foreach(var club in clubs){
                    if(budget==0)break;
                    var policy=club.HealthAlerts!;if(!HealthAlerts.Valid(policy))continue;
                    var critical=all.Where(a=>string.Equals(a.Club,club.Club,StringComparison.OrdinalIgnoreCase)&&HealthAlerts.Critical(policy,a.Health,a.ServiceOnline,now)).OrderBy(a=>a.Health!.Score).ThenBy(a=>a.Name,StringComparer.OrdinalIgnoreCase).ToArray();
                    if(critical.Length==0)continue;
                    var message="F5 · "+HealthAlerts.Clean(club.Club)+"\nКритическое состояние: "+critical.Length+" ПК\nПорог: ниже "+policy.Threshold+"%, полнота диагностики от "+policy.MinimumCoverage+"%\n"+string.Join("\n",critical.Take(12).Select(a=>HealthAlerts.Clean(a.Name)+": "+a.Health!.Score+"% (данные "+a.Health.Coverage+"%)"))+(critical.Length>12?"\nИ ещё "+(critical.Length-12)+" ПК":"")+"\nПодробности: F5 Control → Оборудование. Оценка ориентировочная; ремонт не запускался.";
                    foreach(var user in policy.Recipients!){
                        if(budget==0)break;
                        ct.ThrowIfCancellationRequested();
                        var latest=Find(club.Id);if(!ReferenceEquals(latest,club)||!Employees(club).Any(e=>e.UserId==user&&Allowed(e,"hardware")))continue;
                        if(!HealthAlerts.Reserve(database,club.Id,club.BotId,user,policy.Recipients!,policy,now))continue;
                        budget--;
                        // Recheck after the reservation; revocation/change must prevent subsequent sends.
                        if(!ReferenceEquals(Find(club.Id),club))continue;
                        try{if(accounts.FindTelegram(user)==null)continue;await Call(protector.Unprotect(club.TokenCipher),"sendMessage",new{chat_id=user,text=message},ct);events.Audit("telegram health digest delivered club="+club.Id);}
                        catch(Exception) when(!ct.IsCancellationRequested){events.Audit("telegram health digest failed club="+club.Id);}
                    }
                }
            }catch(Exception) when(!ct.IsCancellationRequested){events.Audit("telegram health digest cycle failed");}
        }
    }
    public async Task<bool> Remove(string id,CancellationToken ct){await writes.WaitAsync(ct);try{var s=Find(id);if(s==null)return false;Save(records.Where(x=>x.Id!=id).ToArray());return true;}finally{writes.Release();}}
    internal static long? Validate(string? init,string token,DateTimeOffset now,TimeSpan? maxAge=null){
        if(string.IsNullOrEmpty(init)||init.Length>16384)return null;
        try{
            var q=QueryHelpers.ParseQuery(init);if(q.Any(x=>x.Value.Count!=1)||!q.TryGetValue("hash",out var h)||h.ToString().Length!=64||!q.TryGetValue("auth_date",out var date)||!long.TryParse(date.ToString(),out var seconds)||!q.TryGetValue("user",out var user))return null;
            var age=now-DateTimeOffset.FromUnixTimeSeconds(seconds);if(age>(maxAge??TimeSpan.FromHours(1))||age<TimeSpan.FromMinutes(-1))return null;
            var check=string.Join("\n",q.Where(x=>x.Key!="hash").OrderBy(x=>x.Key,StringComparer.Ordinal).Select(x=>x.Key+"="+x.Value.ToString()));
            var secret=HMACSHA256.HashData(Encoding.UTF8.GetBytes("WebAppData"),Encoding.UTF8.GetBytes(token));var actual=HMACSHA256.HashData(secret,Encoding.UTF8.GetBytes(check));
            if(!CryptographicOperations.FixedTimeEquals(actual,Convert.FromHexString(h.ToString())))return null;
            using var doc=JsonDocument.Parse(user.ToString());return doc.RootElement.GetProperty("id").GetInt64();
        }catch{return null;}
    }
    public static bool SelfTest(){
        const string token="123456:TEST_TOKEN_EXAMPLE_1234567890";
        const string init="auth_date=1800000000&query_id=AAExample&user=%7B%22id%22%3A123456789%2C%22first_name%22%3A%22Test%22%7D&hash=3196ccaa40d972b5c35db7447d8a6fb29c3de139c3fd058999d6d031e3e64cca";
        var now=DateTimeOffset.FromUnixTimeSeconds(1800000000);
        var power=new PowerControl.View(true,true,true,"off",false,[],true,"on",["amt-reset"]);
        var summary=PowerStatusText("VIP-07",power);
        return summary.Contains("Intel AMT: включён",StringComparison.Ordinal)&&summary.Contains("Windows: нет связи",StringComparison.Ordinal)&&
            !summary.Contains("amt-reset",StringComparison.Ordinal)&&HealthAlerts.SelfTest() && MaintenanceJobs.SupportsFullscreen("0.9.2") && !MaintenanceJobs.SupportsFullscreen("0.9.1") && !MaintenanceJobs.Privileged("agent-fullscreen") && ValidEmployees([Administrator(123)]) && AllPermissions.All(p=>Allowed(Administrator(123),p)) && !Allowed(Administrator(123),"unknown") && ProcessLeaseId("club",123,"a")!=ProcessLeaseId("club",124,"a") && !ValidEmployees([Administrator(123),Administrator(123)]) && Validate(init,token,now)==123456789 && Validate(init,token+"x",now)==null && Validate(init.Replace("123456789","987654321"),token,now)==null && Validate(init+"&auth_date=1800000000",token,now)==null && Validate(init,token,now.AddHours(2))==null && Validate(init,token,now.AddMinutes(6),TimeSpan.FromMinutes(5))==null;
    }
    internal async Task<IResult> BindLocalAccount(string clubId,string id,LocalBinding req,EventStore events,CancellationToken ct){
        if(!req.Confirm||req.TelegramId is <=0 or >4503599627370495)return Results.BadRequest(new{error="Подтвердите проверенный Telegram ID."});
        await writes.WaitAsync(ct);
        try{
            var club=Find(clubId);
            if(club==null||!Employees(club).Any(e=>e.UserId==req.TelegramId))return Results.BadRequest(new{error="Сначала добавьте Telegram ID в приглашения клуба."});
            if(!accounts.BindInvitedTelegram(id,req.TelegramId))return Results.Conflict(new{error="Аккаунт заблокирован, не найден или Telegram ID уже привязан."});
            events.Audit("telegram account bound locally actor="+id);
            return Results.NoContent();
        }finally{writes.Release();}
    }
    // Exact, club-scoped station lookup. Duplicate names are deliberately ambiguous.
    internal static AgentView? PowerStation(IEnumerable<AgentView> stations,string club,string name){
        if(string.IsNullOrWhiteSpace(name)||name.Length>128||name.Any(char.IsControl))return null;
        var matches=stations.Where(x=>string.Equals(x.Club,club,StringComparison.OrdinalIgnoreCase)&&
            string.Equals(x.Name,name,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return matches.Length==1?matches[0]:null;
    }
    internal static string PowerStatusText(string name,PowerControl.View view){
        var atx=view.AtxState switch{"on"=>"включён","off"=>"выключен","busy"=>"занят","not-configured"=>"не настроен",_=>"неизвестно"};
        var amt=view.AmtState switch{"on"=>"включён","sleep"=>"сон","hibernate"=>"гибернация","off-hard" or "off-soft"=>"выключен","busy"=>"опрос занят","not-configured"=>"не настроен",_=>"неизвестно"};
        var wol=view.WolReady?"маршрут настроен (не подтверждает включение)":view.WolConfigured?"нет локального маршрута":"не настроен";
        var safe=new string(name.Where(c=>!char.IsControl(c)).Take(128).ToArray());
        return $"F5 · {safe}\nWindows: {(view.WindowsOnline?"на связи":"нет связи")}\nWoL: {wol}\nATX: {atx}\nIntel AMT: {amt}\nНет связи с Windows не доказывает выключение. Только чтение; команды питания в локальной веб-панели.";
    }
    // Read-only chat commands, no public server or webhook. Account and invitation checks remain mandatory.
    public async Task PollLocalBot(Store store,PowerControl powerControl,CancellationToken ct){
        long bot=0,offset=0;var nextPower=DateTimeOffset.MinValue;
        while(!ct.IsCancellationRequested){
            Saved? club;lock(gate)club=records.Length==1&&string.IsNullOrEmpty(records[0].BaseUrl)?records[0]:null;
            if(club==null){await Task.Delay(3000,ct);continue;}
            if(bot!=club.BotId){bot=club.BotId;offset=0;}
            try{
                var token=protector.Unprotect(club.TokenCipher);
                var updates=await Call(token,"getUpdates",new{offset,timeout=10,limit=20,allowed_updates=new[]{"message"}},ct);
                foreach(var update in updates.EnumerateArray()){
                    offset=Math.Max(offset,update.GetProperty("update_id").GetInt64()+1);
                    if(!update.TryGetProperty("message",out var message)||!message.TryGetProperty("chat",out var chat)||chat.GetProperty("type").GetString()!="private"||
                       !message.TryGetProperty("from",out var from)||!message.TryGetProperty("text",out var text))continue;
                    var user=from.GetProperty("id").GetInt64();
                    if(chat.GetProperty("id").GetInt64()!=user||!message.TryGetProperty("date",out var date)||DateTimeOffset.UtcNow.ToUnixTimeSeconds()-date.GetInt64()>300)continue;
                    var current=Find(club.Id);
                    if(current==null||!ReferenceEquals(current,club)||!Employees(current).Any(e=>e.UserId==user))continue;
                    var raw=text.GetString()??"";
                    if(raw.Length>160)continue;
                    var parts=raw.Split(' ',2,StringSplitOptions.TrimEntries);var command=parts[0].ToLowerInvariant();
                    if(command is not ("/start" or "/help" or "/status" or "/power"))continue;
                    var account=accounts.FindTelegram(user);
                    string reply;
                    if(account==null)reply="F5: попросите администратора клуба привязать ваш Telegram ID к активному аккаунту в локальной панели.";
                    else if(command=="/status"){
                        var stations=store.Views().Where(x=>string.Equals(x.Club,club.Club,StringComparison.OrdinalIgnoreCase)).ToArray();
                        reply=$"F5 · {club.Club}\nПК онлайн: {stations.Count(x=>x.Online)} / {stations.Length}\nСлужбы онлайн: {stations.Count(x=>x.ServiceOnline)}";
                    }else if(command=="/power"){
                        if(!Employees(current).Any(e=>e.UserId==user&&Allowed(e,"power-control")))continue;
                        var name=parts.Length==2?parts[1]:"";
                        if(name.Length==0)reply="F5: /power <точное имя ПК>. Только просмотр состояния.";
                        else if(DateTimeOffset.UtcNow<nextPower)reply="F5: опрос питания ограничен. Повторите через 10 секунд.";
                        else if(PowerStation(store.Views(),club.Club,name) is not {} station)reply="F5: ПК не найден однозначно в текущем клубе.";
                        else{
                            nextPower=DateTimeOffset.UtcNow.AddSeconds(10);
                            var view=await powerControl.Read(station,ct);
                            if(!ReferenceEquals(Find(club.Id),club)||accounts.FindTelegram(user)==null||
                                !Employees(club).Any(e=>e.UserId==user&&Allowed(e,"power-control"))||
                                PowerStation(store.Views(),club.Club,name)?.Id!=station.Id)continue;
                            reply=PowerStatusText(station.Name,view);
                        }
                    }else reply="F5: уведомления клуба и команды /status, /power <имя ПК>, /help. Управление ПК доступно в локальной веб-панели.";
                    if(ReferenceEquals(Find(club.Id),club)&&Employees(club).Any(e=>e.UserId==user)&& (account==null||accounts.FindTelegram(user)!=null))
                        await Call(token,"sendMessage",new{chat_id=user,text=reply},ct);
                }
            }catch(Exception) when(!ct.IsCancellationRequested){await Task.Delay(5000,ct);}
        }
    }
    internal async Task<IResult> UnlinkAccount(string id,AdminSessions sessions,CancellationToken ct){
        await writes.WaitAsync(ct);
        try{
            var account=accounts.FindActive(id);
            if(account?.TelegramId is not long oldId)return Results.NotFound();
            lock(gate)if(records.Any(s=>Employees(s).Any(e=>e.UserId==oldId)))return Results.Conflict(new{error="Сначала удалите старый Telegram ID из списка приглашений."});
            if(!accounts.UnlinkTelegram(id,oldId))return Results.Conflict();
            sessions.RevokeAccount(id);
            return Results.NoContent();
        }finally{writes.Release();}
    }
    (Saved Club,long User)? Invited(HttpContext ctx,string id,TimeSpan? maxAge=null){
        var s=Find(id);if(s==null)return null;
        try{
            var user=Validate(ctx.Request.Headers["X-Telegram-Init-Data"].ToString(),protector.Unprotect(s.TokenCipher),DateTimeOffset.UtcNow,maxAge);
            return user is long u&&Employees(s).Any(e=>e.UserId==u)?(s,u):null;
        }catch{return null;}
    }
    (string Club,long User,Employee Employee)? Auth(HttpContext ctx,string id){
        if(Invited(ctx,id) is not {} a||accounts.FindTelegram(a.User) is not {} account)return null;
        return (a.Club.Club,a.User,Administrator(a.User,account.Name));
    }
    async Task<IResult> AccountAction(HttpContext ctx,string id,AdminAccounts.Credentials req,bool register,EventStore events){
        if(!AdminSessions.SameOrigin(ctx)||Invited(ctx,id,TimeSpan.FromMinutes(5))==null)return Results.Unauthorized();
        if(!accounts.AllowAttempt(ctx))return Results.StatusCode(429);
        await writes.WaitAsync(ctx.RequestAborted);
        try{
            // Revalidate after taking the same lock as invitation updates and unlink.
            if(Invited(ctx,id,TimeSpan.FromMinutes(5)) is not {} a)return Results.Unauthorized();
            var account=register?accounts.Create(req,a.User):accounts.Link(req,a.User);
            if(account==null)return Results.BadRequest(new{error="Не удалось создать или привязать аккаунт. Проверьте данные и уникальность привязки."});
            events.Audit("telegram account "+(register?"registered":"linked")+" telegram="+a.User+" actor="+account.Id);
            return Results.Ok(new{account.Id,account.Login,account.Name,role="admin"});
        }finally{writes.Release();}
    }
    public static async Task AccountsSelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-admin-test-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try{
            const string token="123456:TEST_TOKEN_EXAMPLE_1234567890",clubId="test-club";
            var accounts=new AdminAccounts(root);
            var provider=new EphemeralDataProtectionProvider();
            var tg=new TelegramClub(root,provider,accounts);
            var events=new EventStore(new Database(root));
            var sessions=new AdminSessions("test-only-server-key-not-used-in-auth",accounts);
            var saved=new Saved(clubId,"Test club",tg.protector.Protect(token),"https://example.invalid",[101,102,103],123456,"test_bot");
            tg.Save([saved]);
            static void Check(bool value,string label){if(!value)throw new InvalidOperationException("Telegram accounts: "+label);}
            DefaultHttpContext Context(long user,DateTimeOffset? at=null){
                var date=(at??DateTimeOffset.UtcNow).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
                var userJson=JsonSerializer.Serialize(new{id=user});
                var data="auth_date="+date+"\nuser="+userJson;
                var secret=HMACSHA256.HashData(Encoding.UTF8.GetBytes("WebAppData"),Encoding.UTF8.GetBytes(token));
                var hash=Convert.ToHexString(HMACSHA256.HashData(secret,Encoding.UTF8.GetBytes(data))).ToLowerInvariant();
                var ctx=new DefaultHttpContext();
                ctx.Request.Headers["X-Telegram-Init-Data"]="auth_date="+date+"&user="+Uri.EscapeDataString(userJson)+"&hash="+hash;
                return ctx;
            }
            static int Status(IResult result)=>(result as IStatusCodeHttpResult)?.StatusCode??0;
            var first=new AdminAccounts.Credentials("first","First-password-123","Первый");
            var second=new AdminAccounts.Credentials("second","Second-password-123","Второй");
            Check(tg.Auth(Context(101),clubId)==null,"invitation alone cannot authorize");
            Check(Status(await tg.AccountAction(Context(999),clubId,first,true,events))==401,"outsider cannot register");
            Check(Status(await tg.AccountAction(Context(101,DateTimeOffset.UtcNow.AddMinutes(-10)),clubId,first,true,events))==401,"expired registration data");
            var forged=Context(101);forged.Request.Headers["X-Telegram-Init-Data"]=forged.Request.Headers["X-Telegram-Init-Data"].ToString().Replace("101","999");
            Check(Status(await tg.AccountAction(forged,clubId,first,true,events))==401,"forged registration");
            Check(Status(await tg.AccountAction(Context(101),clubId,first,true,events))==200,"register");
            Check(tg.Auth(Context(101),clubId) is {} a&&a.Employee.Role=="admin"&&AllPermissions.All(p=>Allowed(a.Employee,p)),"full rights");
            Check(Status(await tg.AccountAction(Context(101),clubId,second,true,events))==400,"duplicate Telegram ID");
            var web=accounts.Create(second);Check(web!=null,"create existing web account");
            Check(Status(await tg.AccountAction(Context(102),clubId,second,false,events))==200,"link existing account");
            Check(Status(await tg.AccountAction(Context(103),clubId,second,false,events))==400,"cannot overwrite existing link");
            Check(tg.Auth(Context(102),clubId)!=null,"linked login");
            Check(accounts.SetEnabled(web!.Id,false)&&tg.Auth(Context(102),clubId)==null,"block Telegram login");
            Check(accounts.SetEnabled(web.Id,true)&&tg.Auth(Context(102),clubId)!=null,"restore Telegram login");
            Check(Status(await tg.UnlinkAccount(web.Id,sessions,default))==409,"must revoke invitation before unlink");
            await tg.SetEmployees(clubId,[Administrator(101),Administrator(103)],default);
            Check(tg.Auth(Context(102),clubId)==null,"invitation revoked");
            Check(Status(await tg.UnlinkAccount(web.Id,sessions,default))==204,"unlink");
            Check(Status(await tg.AccountAction(Context(102),clubId,second,false,events))==401,"old ID denied");
            Check(Status(await tg.AccountAction(Context(103),clubId,second,false,events))==200,"new ID linked");
            var restored=new AdminAccounts(root);
            Check(restored.FindTelegram(102)==null&&restored.FindTelegram(103)?.Id==web.Id,"persisted binding");
            Check(new TelegramClub(root,provider,restored).Auth(Context(103),clubId)!=null,"restart authorization");
            Console.WriteLine("PASS: Telegram admin registration, linking, blocking, revocation and restart");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(root,true);}
    }
    public static void Map(RouteGroupBuilder admin,WebApplication app,TelegramClub tg,Store store,SoftwareStore software,VendorCatalog vendors,HardwareStore hardware,EventStore events,Releases releases,LiveProcesses live,NetworkTrafficStore traffic,RouterTrafficLimits trafficLimits,GuestTickets tickets,GuestLanRooms gameRooms,PowerControl powerControl){
        admin.MapGet("/telegram",()=>tg.List());
        admin.MapPost("/telegram",async Task<IResult>(Setup req,HttpContext ctx)=>{try{return Results.Ok(await tg.Configure(req with{Club=store.RequireClub(req.Club)},ctx.RequestAborted));}catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}catch{return Results.BadRequest(new{error="Не удалось сохранить конфигурацию Telegram."});}});
        admin.MapPost("/telegram/{id}/accounts/{accountId}/bind",async Task<IResult>(string id,string accountId,LocalBinding req,HttpContext ctx)=>{if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();return await tg.BindLocalAccount(id,accountId,req,events,ctx.RequestAborted);});
        admin.MapPost("/telegram/{id}/employees",async Task<IResult>(string id,EmployeeUpdate req,HttpContext ctx)=>{try{var result=await tg.SetEmployees(id,req.Employees,ctx.RequestAborted);if(result==null)return Results.NotFound();events.Audit("telegram employee permissions changed club="+id);return Results.Ok(result);}catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}});
        admin.MapPost("/telegram/{id}/guest-alerts",async Task<IResult>(string id,GuestAlertPolicy req,HttpContext ctx)=>{try{var result=await tg.SetGuestAlerts(id,req,ctx.RequestAborted);if(result==null)return Results.NotFound();events.Audit("telegram guest ticket alert policy changed club="+id);return Results.Ok(result);}catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}});
        admin.MapPost("/telegram/{id}/equipment-alerts",async Task<IResult>(string id,EquipmentAlertPolicy req,HttpContext ctx)=>{try{var result=await tg.SetEquipmentAlerts(id,req,ctx.RequestAborted);if(result==null)return Results.NotFound();events.Audit("telegram equipment alert policy changed club="+id);return Results.Ok(result);}catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}});
        admin.MapPost("/telegram/{id}/health-alerts",async Task<IResult>(string id,HealthAlertPolicy req,HttpContext ctx)=>{try{var result=await tg.SetHealthAlerts(id,req,ctx.RequestAborted);if(result==null)return Results.NotFound();events.Audit("telegram health alert policy changed club="+id);return Results.Ok(result);}catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}});
        admin.MapDelete("/telegram/{id}",async Task<IResult>(string id,HttpContext ctx)=>await tg.Remove(id,ctx.RequestAborted)?Results.NoContent():Results.NotFound());
        var mini=app.MapGroup("/api/v1/telegram/{clubId}");
        mini.MapPost("/account/register",(HttpContext ctx,string clubId,AdminAccounts.Credentials req)=>tg.AccountAction(ctx,clubId,req,true,events));
        mini.MapPost("/account/link",(HttpContext ctx,string clubId,AdminAccounts.Credentials req)=>tg.AccountAction(ctx,clubId,req,false,events));
        bool Own(string id,string club)=>string.Equals(store.ClubOf(id),club,StringComparison.OrdinalIgnoreCase);
        mini.MapGet("/game-rooms",(HttpContext ctx,string clubId)=>tg.Auth(ctx,clubId) is {} a?Results.Ok(gameRooms.List(a.Club)):Results.Unauthorized());
        mini.MapPost("/game-rooms/invite",(HttpContext ctx,string clubId,GuestLanInviteRequest req)=>tg.Auth(ctx,clubId) is {} a?gameRooms.Invite(req,a.Club):Results.Unauthorized());
        mini.MapGet("/guest-tickets",(HttpContext ctx,string clubId,string? status)=>{
            if(tg.Auth(ctx,clubId) is not {} a)return Results.Unauthorized();
            if(!Allowed(a.Employee,"guest-tickets"))return Results.StatusCode(403);
            return tickets.List(store,status,a.Club);
        });
        mini.MapPost("/guest-tickets/{id}/status",(HttpContext ctx,string clubId,string id,GuestTickets.Change req)=>{
            if(tg.Auth(ctx,clubId) is not {} a)return Results.Unauthorized();
            if(!Allowed(a.Employee,"guest-tickets"))return Results.StatusCode(403);
            var ids=store.Views().Where(x=>string.Equals(x.Club,a.Club,StringComparison.OrdinalIgnoreCase)).Select(x=>x.Id).ToHashSet(StringComparer.Ordinal);
            var name=GuestTickets.CleanName(a.Employee.Name);if(name.Length==0)name="Сотрудник Telegram";
            var account=tg.accounts.FindTelegram(a.User);if(account==null)return Results.Unauthorized();
            return tickets.Update(id,req,new GuestTickets.Actor(account.Id,name),ids);
        });
        mini.MapGet("/fleet",(HttpContext ctx,string clubId)=>tg.Auth(ctx,clubId) is {} a?Results.Ok(new{club=a.Club,employee=new{a.Employee.Name,a.Employee.Role,a.Employee.Permissions},agents=(Allowed(a.Employee,"hardware")?hardware.WithHealth(store.Views().Where(x=>string.Equals(x.Club,a.Club,StringComparison.OrdinalIgnoreCase)).ToArray()):store.Views().Where(x=>string.Equals(x.Club,a.Club,StringComparison.OrdinalIgnoreCase)).ToArray()).Select(x=>new{x.Id,x.Name,x.Online,x.ServiceOnline,x.AutomationReady,x.LastSeen,x.ServiceLastSeen,version=x.Snapshot?.AgentVersion,x.ServiceVersion,x.FirmwareRestartReady,x.FixesReady,x.ApexNetworkReady,x.ZapretStageReady,x.WarpFallbackReady,x.WindowsHealthReady,x.WindowsServicingReady,x.StorageHealthReady,x.BootHealthReady,x.Health,x.Equipment,jobs=x.Jobs.Where(j=>Allowed(a.Employee,j.Kind)||Allowed(a.Employee,"events")).TakeLast(8)})}):Results.Unauthorized());
        mini.MapGet("/pc/{id}/{section}",(HttpContext ctx,string clubId,string id,string section,int? limit)=>{if(tg.Auth(ctx,clubId) is not {} a)return Results.Unauthorized();if(!Own(id,a.Club))return Results.NotFound();if(!Allowed(a.Employee,section))return Results.StatusCode(403);return section switch{"software"=>Results.Ok(software.Read(id,vendors.View(),store.RgbSnapshot(id))),"hardware"=>store.Views().FirstOrDefault(x=>x.Id==id&&string.Equals(x.Club,a.Club,StringComparison.OrdinalIgnoreCase)) is {} pc?Results.Ok(hardware.ReadStation(pc)):Results.NotFound(),"events"=>Results.Ok(events.View(id,limit??200)),"network-traffic"=>store.Views().FirstOrDefault(x=>x.Id==id&&string.Equals(x.Club,a.Club,StringComparison.OrdinalIgnoreCase)) is {} netPc?Results.Ok(traffic.Read(netPc,true)):Results.NotFound(),_=>Results.NotFound()};});
        mini.MapGet("/pc/{id}/network-limit",(HttpContext ctx,string clubId,string id)=>{if(tg.Auth(ctx,clubId) is not {} a)return Task.FromResult<IResult>(Results.Unauthorized());if(!Own(id,a.Club))return Task.FromResult<IResult>(Results.NotFound());if(!Allowed(a.Employee,"network-traffic")||!Allowed(a.Employee,"network-limit"))return Task.FromResult<IResult>(Results.StatusCode(403));return ReadLimit();async Task<IResult> ReadLimit()=>Results.Ok(await trafficLimits.Read(id,ctx.RequestAborted));});
        mini.MapGet("/pc/{id}/power-control",async Task<IResult>(HttpContext ctx,string clubId,string id)=>{
            if(tg.Auth(ctx,clubId) is not {} a)return Results.Unauthorized();if(!Own(id,a.Club))return Results.NotFound();if(!Allowed(a.Employee,"power-control"))return Results.StatusCode(403);
            var station=store.Views().FirstOrDefault(x=>x.Id==id);return station==null?Results.NotFound():Results.Ok(await powerControl.Read(station,ctx.RequestAborted));
        });
        mini.MapPost("/pc/{id}/power-control",async Task<IResult>(HttpContext ctx,string clubId,string id,PowerControl.Request req)=>{
            if(tg.Auth(ctx,clubId) is not {} a)return Results.Unauthorized();if(!Own(id,a.Club))return Results.NotFound();if(!Allowed(a.Employee,"power-control"))return Results.StatusCode(403);
            return await powerControl.Execute(id,req,"telegram",a.User.ToString(System.Globalization.CultureInfo.InvariantCulture),ctx.RequestAborted);
        });
        mini.MapPost("/pc/{id}/network-limit",async Task<IResult>(HttpContext ctx,string clubId,string id,TrafficLimitRequest req)=>{if(tg.Auth(ctx,clubId) is not {} a)return Results.Unauthorized();if(!Own(id,a.Club))return Results.NotFound();if(!Allowed(a.Employee,"network-traffic")||!Allowed(a.Employee,"network-limit"))return Results.StatusCode(403);var result=await trafficLimits.Change(id,traffic.Target(id,store.Views()),req,ctx.RequestAborted);events.Audit("telegram traffic limit requested pc="+id+" mbps="+req.Mbps);return result;});
        mini.MapPost("/pc/{id}/process-view",(HttpContext ctx,string clubId,string id,LeaseRequest req)=>{
            if(tg.Auth(ctx,clubId) is not {} a)return Results.Unauthorized();if(!Own(id,a.Club))return Results.NotFound();if(!Allowed(a.Employee,"process-view"))return Results.StatusCode(403);if(!Guid.TryParseExact(req.LeaseId,"N",out _))return Results.BadRequest();
            try{return Results.Ok(live.Renew(id,ProcessLeaseId(clubId,a.User,req.LeaseId)));}catch(InvalidDataException e){return Results.Conflict(new{error=e.Message});}
        });
        mini.MapPost("/pc/{id}/process-view/stop",(HttpContext ctx,string clubId,string id,LeaseRequest req)=>{
            if(tg.Auth(ctx,clubId) is not {} a)return Results.Unauthorized();if(!Own(id,a.Club))return Results.NotFound();if(!Guid.TryParseExact(req.LeaseId,"N",out _))return Results.BadRequest();live.Stop(id,ProcessLeaseId(clubId,a.User,req.LeaseId));return Results.NoContent();
        });
        mini.MapPost("/pc/{id}/process-view/close",(HttpContext ctx,string clubId,string id,ProcessAction req)=>{
            if(tg.Auth(ctx,clubId) is not {} a)return Results.Unauthorized();if(!Own(id,a.Club))return Results.NotFound();if(!Allowed(a.Employee,"process-view")||!Allowed(a.Employee,"process-close"))return Results.StatusCode(403);if(!req.Confirmed||!Guid.TryParseExact(req.LeaseId,"N",out _))return Results.BadRequest();
            try{live.Close(id,new CloseRequest(ProcessLeaseId(clubId,a.User,req.LeaseId),req.Pid,req.StartedUtcTicks));events.Audit("telegram process close user="+a.User+" pc="+id);return Results.NoContent();}catch(InvalidDataException e){return Results.Conflict(new{error=e.Message});}
        });
        mini.MapPost("/jobs",(HttpContext ctx,string clubId,ActionRequest req)=>{if(tg.Auth(ctx,clubId) is not {} a)return Results.Unauthorized();if(!Allowed(a.Employee,req.Kind))return Results.StatusCode(403);if(!req.Confirmed||req.AgentIds is null||req.AgentIds.Length is <1 or >100||req.AgentIds.Any(x=>!Own(x,a.Club))||!(MaintenanceJobs.Valid(req.Kind,req.Color)||(LauncherReview.Valid(req.Kind)&&req.Color==null)))return Results.BadRequest(new{error="Требуется подтверждение и ПК вашего клуба."});
            if(MaintenanceJobs.Servicing(req.Kind)&&(!req.ConfirmServicing||req.AgentIds.Length!=1))return Results.BadRequest(new{error="Требуется подтверждение обслуживания одного свободного ПК."});
            if((MaintenanceJobs.Servicing(req.Kind)||MaintenanceJobs.Restart(req.Kind)||MaintenanceJobs.NetworkFix(req.Kind))&&req.AgentIds.Any(id=>releases.Target(id)?.State=="applying"))return Results.Conflict(new{error="На выбранном ПК применяется релиз F5."});
            if(req.Kind=="restart-firmware"&&req.AgentIds.Length!=1)return Results.BadRequest(new{error="Выберите один ПК для UEFI."});
            var result=LauncherReview.Valid(req.Kind)?req.AgentIds.Distinct().Select(id=>{var j=store.Queue(id,req.Kind);return (object)new{id,status=j?.State??"not-found",jobId=j?.State=="queued"?j.Id:null};}).ToArray():store.Batch(new BatchJob(req.AgentIds,req.Kind,req.Color,MaintenanceJobs.Restart(req.Kind),(req.Kind=="update-steam"||MaintenanceJobs.PackageStage(req.Kind)),MaintenanceJobs.NetworkFix(req.Kind),req.ConfirmServicing),"telegram",a.User.ToString(System.Globalization.CultureInfo.InvariantCulture));
            events.Audit("telegram "+a.User+" "+req.Kind+" count="+req.AgentIds.Distinct().Count());
            if(req.Notify){var tracked=Allowed(a.Employee,"job-notifications")&&tg.Track(clubId,a.User,req.Kind,result);ctx.Response.Headers["X-F5-Notification"]=tracked?"queued":"not-queued";if(!tracked)events.Audit("telegram notification not queued club="+clubId);}
            return Results.Ok(result);
        });
    }
}
