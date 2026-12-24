using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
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
    public record ProxySettings(string Mode,string? Address=null,string? User=null,string? Password=null);
    public record Setup(string Club,string Token,string? BaseUrl,long[] UserIds,bool RemoveWebhook=false,ProxySettings? Proxy=null);
    public record Employee(long UserId,string Name,string Role,string[] Permissions);
    const string PanelButton="🖥 Панель клуба",StatusButton="📊 Состояние ПК",HelpButton="ℹ Помощь",NoticesButton="🔔 Уведомления",TicketsButton="📋 Обращения";
    static object CommandMenu()=>new{commands=new[]{
        new{command="start",description="Открыть главное меню"},
        new{command="panel",description="Интерактивная панель клуба"},
        new{command="status",description="Краткая сводка состояния ПК"},
        new{command="notifications",description="Мои уведомления и проверка доставки"},
        new{command="tickets",description="Открытые обращения и подтверждение действий"},
        new{command="wake",description="Запрос включения ПК через Wake-on-LAN"},
        new{command="help",description="Помощь и кнопки управления"}}};
    static object ReplyMenu()=>new{keyboard=new[]{new[]{new{text=PanelButton}},new[]{new{text=StatusButton},new{text=NoticesButton}},new[]{new{text=TicketsButton},new{text=HelpButton}}},resize_keyboard=true,is_persistent=true,one_time_keyboard=false};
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
    static string ChatCommand(string? text,string botUsername){
        var input=(text??"").Trim();
        if(input==PanelButton)return "/panel";
        if(input==StatusButton)return "/status";
        if(input==HelpButton)return "/help";
        if(input==NoticesButton)return "/notifications";
        if(input==TicketsButton)return "/tickets";
        var first=input.Split(' ',2)[0].ToLowerInvariant();
        var at=first.IndexOf('@');
        if(at>=0){
            if(!first[(at+1)..].Equals(botUsername,StringComparison.OrdinalIgnoreCase))return "";
            first=first[..at];
        }
        return first is "/start" or "/help" or "/status" or "/panel" or "/power" or "/notifications" or "/tickets" or "/ticket_confirm" or "/wake" or "/wake_confirm" or "/rgb" or "/network"?first:"";
    }
    static (string Station,string Kind,string? Color)? RemoteAction(string command,string? text){
        var args=(text??"").Trim().Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(args.Length<3||args[1].Length>80||args[1].Any(char.IsControl))return null;
        if(command=="/rgb"&&args.Length==4){
            var kind=args[2].ToLowerInvariant() switch{
                "pc" or "board"=>MaintenanceJobs.MsiBoard,
                "ram" or "dram"=>MaintenanceJobs.MsiRam,
                "mouse"=>CommandId.RgbMouse,"keyboard"=>CommandId.RgbKeyboardPersist,_=>""
            };
            if(MaintenanceJobs.Valid(kind,args[3]))return (args[1],kind,args[3]);
        }
        if(command=="/network"&&args.Length==4&&args[3]=="confirm"){
            var kind=args[2].ToLowerInvariant() switch{"zapret"=>CommandId.FixApexNetwork,"restart"=>CommandId.FixApexNetworkRestart,"warp"=>CommandId.FixApexWarp,_=>""};
            if(MaintenanceJobs.NetworkFix(kind))return (args[1],kind,null);
        }
        return null;
    }
    internal static void MenuSelfTest(){
        if(RemoteAction("/rgb","/rgb PC01 mouse #aa1234")?.Kind!=CommandId.RgbMouse||
            RemoteAction("/rgb","/rgb PC01 keyboard #123456")?.Kind!=CommandId.RgbKeyboardPersist||
            RemoteAction("/rgb","/rgb PC01 board #123456")?.Kind!=MaintenanceJobs.MsiBoard||
            RemoteAction("/rgb","/rgb PC01 ram #123456")?.Kind!=MaintenanceJobs.MsiRam||
            RemoteAction("/rgb","/rgb PC01 keyboard bad")!=null||
            RemoteAction("/rgb","/rgb PC01 pc bad")!=null||RemoteAction("/network","/network PC01 warp")!=null||
            RemoteAction("/network","/network PC01 warp confirm")?.Kind!=CommandId.FixApexWarp||
            RemoteAction("/network","/network PC01 other confirm")!=null)throw new InvalidOperationException("Telegram station commands");
        foreach(var pair in new[]{(PanelButton,"/panel"),(StatusButton,"/status"),(HelpButton,"/help"),(NoticesButton,"/notifications"),(TicketsButton,"/tickets"),("/ticket_confirm ABC","/ticket_confirm"),("/wake PC-1","/wake"),("/wake_confirm ABC","/wake_confirm"),("/wake@other_bot PC-1",""),("/ticket_confirm@other_bot ABC",""),("/notifications@F5_Test_Bot","/notifications"),("/notifications@other_bot",""),("/start","/start"),("/panel@F5_Test_Bot","/panel"),("/status@other_bot",""),("/power VIP-07","/power"),("/power@other_bot VIP-07",""),("restart",""),("Панель клуба","")}){
            if(ChatCommand(pair.Item1,"f5_test_bot")!=pair.Item2)throw new InvalidOperationException("Telegram menu command routing");
        }
        using var keyboard=JsonDocument.Parse(JsonSerializer.Serialize(ReplyMenu(),Json));
        var root=keyboard.RootElement;
        if(!root.GetProperty("is_persistent").GetBoolean()||root.GetProperty("keyboard").EnumerateArray().SelectMany(r=>r.EnumerateArray()).Count()!=5)
            throw new InvalidOperationException("Telegram persistent keyboard contract");
        using var commands=JsonDocument.Parse(JsonSerializer.Serialize(CommandMenu(),Json));
        if(commands.RootElement.GetProperty("commands").GetArrayLength()!=7)throw new InvalidOperationException("Telegram command menu contract");
        if(NotificationState(0)!="выключены"||NotificationState(1)!="не назначены вам"||NotificationState(2)!="включены для вас")throw new InvalidOperationException("Telegram notification status contract");
        TelegramTicketConfirmation.SelfTest();TelegramWakeConfirmation.SelfTest();
        Console.WriteLine("PASS: Telegram persistent keyboard and command menu routing");
    }
    static string NotificationState(int code)=>code switch{0=>"выключены",1=>"не назначены вам",2=>"включены для вас",_=>"неизвестно"};
    static TelegramWidgets.NotificationSummary PersonalNotices(Saved s,long user)=>new(
        TelegramWidgets.NotificationCode(s.HealthAlerts?.Enabled==true,s.HealthAlerts?.Recipients?.Contains(user)==true),
        TelegramWidgets.NotificationCode(s.EquipmentAlerts?.Enabled==true,s.EquipmentAlerts?.Recipients?.Contains(user)==true),
        TelegramWidgets.NotificationCode(s.GuestAlerts?.Enabled==true,s.GuestAlerts?.Recipients?.Contains(user)==true));
    static string NotificationStatus(Saved s,long user){
        var notices=PersonalNotices(s,user);
        return "F5 · Мои уведомления\nСостояние оборудования: "+NotificationState(notices.Health)+"\nКомплектация: "+NotificationState(notices.Equipment)+"\nОбращения гостей: "+NotificationState(notices.Guest)+"\nРезультаты операций: при запросе уведомления для поддерживаемого задания.\nЭто сообщение проверяет ответ бота, но не фоновую доставку событий. Настройки меняются в локальной веб-панели F5.";
    }
    public record EmployeeUpdate(Employee[] Employees);
    public record LocalBinding(long TelegramId,bool Confirm);
    static readonly string[] AllPermissions=["software","hardware","events","network-traffic","network-limit","process-view","process-close","job-notifications","guest-tickets","wake-pc",CommandId.DeviceTest,"inventory",CommandId.AgentFullscreen,CommandId.RestartPc,CommandId.RestartFirmware,CommandId.RgbPc,CommandId.RgbMouse,CommandId.RgbKeyboardPersist,CommandId.RgbOpenrgbPc,CommandId.RgbMsiBoard,CommandId.RgbMsiDram,CommandId.RgbMsiBoth,CommandId.RgbSetupGhub,CommandId.BrowserNormal,CommandId.BrowserPrivate,CommandId.BrowserNoPrivate,CommandId.FixBrowserPrivacy,CommandId.FixApexDiagnose,CommandId.FixWindowsDiagnose,CommandId.FixBootDiagnose,CommandId.FixStorageHealth,CommandId.FixWindowsChkdskRead,CommandId.FixWindowsSfcVerify,CommandId.FixWindowsDismCheck,CommandId.FixWindowsDismScan,CommandId.FixWindowsDismRestore,CommandId.FixWindowsSfcRepair,CommandId.FixApexNetwork,CommandId.FixApexNetworkRestart,CommandId.FixApexWarp,CommandId.FixNetworkStageZapret,CommandId.UpdateSoftwareScan,CommandId.UpdateNvidiaCheck,CommandId.UpdateNvidiaDriver,CommandId.UpdateNvidiaApp,CommandId.UpdateGhub,CommandId.UpdateSteam,"launcher-review-steam","launcher-review-epic","launcher-review-riot","launcher-review-battlenet","launcher-review-tlauncher","software-review-msi","software-review-warp","software-review-fixnet"];
    static Employee Administrator(long id,string name="")=>new(id,name,"admin",AllPermissions);
    static Employee[] Employees(Saved s)=>(s.Employees??s.UserIds.Select(id=>Administrator(id)).ToArray()).Select(e=>Administrator(e.UserId,e.Name)).ToArray();
    static bool Allowed(Employee e,string permission)=>e.Role=="admin"&&AllPermissions.Contains(permission,StringComparer.Ordinal);
    static bool ValidEmployees(Employee[]? rows)=>rows!=null&&rows.Length<=100&&rows.All(e=>e!=null&&e.UserId>0&&e.UserId<=4503599627370495&&e.Name!=null&&e.Name.Length<=80)&&rows.Select(e=>e.UserId).Distinct().Count()==rows.Length;
    sealed record Saved(string Id,string Club,string TokenCipher,string BaseUrl,long[] UserIds,long BotId,string Username,Employee[]? Employees=null,HealthAlertPolicy? HealthAlerts=null,EquipmentAlertPolicy? EquipmentAlerts=null,GuestAlertPolicy? GuestAlerts=null,string[]? SetupWarnings=null,string? MiniAppOrigin=null,string? ProxyCipher=null);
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
                    var ok=jobs.Count(j=>j?.State=="completed");var failed=jobs.Count(j=>j?.State is "failed" or "declined" or "expired" or "cancelled");
                    // No raw installer output, token, or sensitive PC data is sent to chat.
                    var latest=Find(n.ClubId);var current=latest==null?null:Employees(latest).FirstOrDefault(e=>e.UserId==n.User);
                    if(latest!=null&&latest.BotId==n.BotId&&current!=null&&accounts.FindTelegram(n.User)!=null&&Allowed(current,"job-notifications")&&Allowed(current,n.Kind)){
                        await SendAlert(latest,"jobs",n.User,$"F5 · {latest.Club}\n{n.Kind}\nУспешно: {ok} / {jobs.Length}\nОшибка или истечение: {failed}\nНе подтверждено: {jobs.Length-ok-failed}",ct);
                        events.Audit("telegram job notification delivered club="+n.ClubId);
                    }
                }catch(Exception) when(!ct.IsCancellationRequested){events.Audit("telegram job notification failed club="+n.ClubId);}finally{if(!requeued)Interlocked.Decrement(ref noticeCount);}
            }
        }
    }
    static string ProcessLeaseId(string club,long user,string lease)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("telegram:"+club+":"+user+":"+lease)))[..32].ToLowerInvariant();
    readonly string file; readonly IDataProtector protector; readonly AdminAccounts accounts; readonly SemaphoreSlim writes=new(1,1);
    readonly object gate=new(); readonly HttpClient http=new(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){Timeout=TimeSpan.FromSeconds(25)};
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    Saved[] records;
    public TelegramClub(string dataDir,IDataProtectionProvider provider,AdminAccounts accounts){this.accounts=accounts;file=Path.Combine(dataDir,"telegram-clubs.json");protector=provider.CreateProtector("F5.Telegram.Bots.v1");records=File.Exists(file)?JsonSerializer.Deserialize<Saved[]>(File.ReadAllText(file),Json)??[]:[];}
    sealed record PollStatus(long BotId,DateTimeOffset At,string State,string? Detail=null);
    volatile PollStatus? pollStatus,deliveryStatus;
    readonly System.Collections.Concurrent.ConcurrentDictionary<string,PollStatus> alertDelivery=new();
    // Fixed categories only; no recipient IDs, payloads, or raw exceptions in diagnostic state.
    void RecordAlert(Saved s,string category,string state,string detail){
        if(ReferenceEquals(Find(s.Id),s))alertDelivery[category]=new(s.BotId,DateTimeOffset.UtcNow,state,detail);
    }
    async Task SendAlert(Saved s,string category,long user,string message,CancellationToken ct){
        string token;
        try{token=protector.Unprotect(s.TokenCipher);}catch{RecordAlert(s,category,"error","Не удалось расшифровать токен.");throw;}
        try{
            await Call(token,"sendMessage",new{chat_id=user,text=message},ct);
            RecordAlert(s,category,"online","Telegram API подтвердил отправку сообщения.");
        }catch(InvalidDataException e){RecordAlert(s,category,"error",e.Message);throw;}
        catch(Exception) when(!ct.IsCancellationRequested){RecordAlert(s,category,"error","Доставка не подтверждена.");throw;}
    }
    readonly SemaphoreSlim diagnosticGate=new(1,1);
    DateTimeOffset nextDiagnostic;
    sealed record DiagnosticStep(string Key,string State,string Detail);
    sealed record DiagnosticReport(DateTimeOffset At,DiagnosticStep[] Steps);
    static object? Status(PollStatus? p,long botId)=>p!=null&&p.BotId==botId?new{p.At,p.State,p.Detail}:null;
    object View(Saved s)=>new {proxyConfigured=!string.IsNullOrEmpty(s.ProxyCipher),s.Id,s.Club,userIds=Employees(s).Select(e=>e.UserId).ToArray(),employees=Employees(s),s.BotId,s.Username,healthAlerts=s.HealthAlerts??new HealthAlertPolicy(Recipients:[]),equipmentAlerts=s.EquipmentAlerts??new EquipmentAlertPolicy(Recipients:[]),guestAlerts=s.GuestAlerts??new GuestAlertPolicy(Recipients:[]),setupWarnings=s.SetupWarnings??[],connection=Status(pollStatus,s.BotId),delivery=Status(deliveryStatus,s.BotId)};
    public object[] List(){lock(gate)return records.Select(View).ToArray();}
    Saved? Find(string id){lock(gate)return records.FirstOrDefault(x=>x.Id==id);}
    void Save(Saved[] next){lock(gate){var temp=file+".tmp";File.WriteAllText(temp,JsonSerializer.Serialize(next,Json));File.Move(temp,file,true);records=next;}}
    // Never echo Telegram descriptions, request URIs or exceptions: they may contain credentials.
    static string ApiFailure(string method,int status,string? description=null){
        var hint=status switch{
            400=>description?.Contains("webhook",StringComparison.OrdinalIgnoreCase)==true?"Проверьте режим webhook / getUpdates.":
                description?.Contains("chat not found",StringComparison.OrdinalIgnoreCase)==true?"Получатель должен открыть личный чат с ботом и отправить /start.":
                description?.Contains("message is too long",StringComparison.OrdinalIgnoreCase)==true?"Сообщение превышает допустимую длину.":
                "Telegram отклонил параметры метода.",
            401 or 404=>"Проверьте токен BotFather.",
            403=>"Бот не имеет доступа к чату или операции.",
            409=>"Другой процесс использует этого бота или активен webhook.",
            429=>"Telegram ограничил частоту запросов. Повторите позднее.",
            >=500=>"Временная ошибка Telegram или прокси.",
            _=>"Telegram не подтвердил операцию."
        };
        return $"Telegram · {method} · HTTP {status}. {hint}";
    }
    static int RetrySeconds(JsonElement data){
        if(data.ValueKind==JsonValueKind.Object&&data.TryGetProperty("parameters",out var p)&&p.ValueKind==JsonValueKind.Object&&p.TryGetProperty("retry_after",out var retry)&&retry.TryGetInt32(out var seconds))
            return Math.Clamp(seconds,1,3600);
        return 30;
    }
    static InvalidDataException Rejected(string method,int code,string? description,JsonElement data){
        var e=new InvalidDataException(ApiFailure(method,code,description));
        if(code==429)e.Data["RetrySeconds"]=RetrySeconds(data);
        return e;
    }
    static int RetryDelay(Exception e,int fallback)=>e.Data["RetrySeconds"] is int seconds?seconds:fallback;
    // Only the Telegram transport uses these settings. The destination remains HTTPS.
    ProxySettings? SavedProxy(Saved? s){
        if(string.IsNullOrEmpty(s?.ProxyCipher))return null;
        try{return JsonSerializer.Deserialize<ProxySettings>(protector.Unprotect(s.ProxyCipher),Json);}
        catch{throw new InvalidDataException("Не удалось прочитать сохранённые настройки прокси Telegram.");}
    }
    static ProxySettings ValidateProxy(ProxySettings settings){
        var mode=settings.Mode?.Trim().ToLowerInvariant();
        if(mode is "system" or "direct")return new(mode);
        if(mode is not ("http" or "https" or "socks4" or "socks4a" or "socks5"))
            throw new InvalidDataException("Выберите поддерживаемый тип прокси Telegram.");
        if(settings.Address is not {Length:>0 and <=512}||!Uri.TryCreate(settings.Address.Trim(),UriKind.Absolute,out var uri)||
           uri.Scheme!=mode||string.IsNullOrWhiteSpace(uri.Host)||uri.Port<=0||uri.UserInfo.Length!=0||
           (uri.AbsolutePath!="/"&&uri.AbsolutePath!="")||uri.Query.Length!=0||uri.Fragment.Length!=0)
            throw new InvalidDataException("Укажите адрес прокси с портом без логина, пароля, пути или параметров.");
        if(settings.User?.Length>256||settings.Password?.Length>256||(!string.IsNullOrEmpty(settings.Password)&&string.IsNullOrEmpty(settings.User)))
            throw new InvalidDataException("Проверьте реквизиты прокси Telegram.");
        if((mode=="socks4"||mode=="socks4a")&&!string.IsNullOrEmpty(settings.Password))
            throw new InvalidDataException("SOCKS4/4a не поддерживает пароль; используйте SOCKS5.");
        return new(mode,uri.GetLeftPart(UriPartial.Authority),settings.User,settings.Password);
    }
    static HttpClient? CreateProxyClient(ProxySettings? settings){
        if(settings==null||settings.Mode=="system")return null;
        var p=ValidateProxy(settings);
        var handler=new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false,UseProxy=p.Mode!="direct"};
        if(p.Mode!="direct"){
            var proxy=new System.Net.WebProxy(new Uri(p.Address!)){BypassProxyOnLocal=false};
            if(!string.IsNullOrEmpty(p.User))proxy.Credentials=new System.Net.NetworkCredential(p.User,p.Password??"");
            handler.Proxy=proxy;
        }
        return new HttpClient(handler){Timeout=TimeSpan.FromSeconds(25)};
    }
    async Task<JsonElement> Call(string token,string method,object body,CancellationToken ct,HttpClient? selectedClient=null){
        try{
            Saved? current;lock(gate)current=records.Length==1?records[0]:null;
            using var temporary=selectedClient==null?CreateProxyClient(SavedProxy(current)):null;
            var client=selectedClient??temporary??http;
            var url="https://api.telegram.org/bot"+token+"/"+method;
            using var r=method=="getMe"?await client.GetAsync(url,ct):await client.PostAsJsonAsync(url,body,ct);
            JsonElement data;
            try{data=await r.Content.ReadFromJsonAsync<JsonElement>(Json,ct);}
            catch(JsonException){throw new InvalidDataException(r.IsSuccessStatusCode?$"Telegram · {method}: ответ не является JSON. Проверьте HTTPS-прокси.":ApiFailure(method,(int)r.StatusCode));}
            var ok=data.ValueKind==JsonValueKind.Object&&data.TryGetProperty("ok",out var flag)&&flag.ValueKind==JsonValueKind.True;
            if(!r.IsSuccessStatusCode||!ok){
                var code=data.ValueKind==JsonValueKind.Object&&data.TryGetProperty("error_code",out var e)&&e.TryGetInt32(out var n)&&n is >=400 and <=599?n:(int)r.StatusCode;
                var description=data.ValueKind==JsonValueKind.Object&&data.TryGetProperty("description",out var d)&&d.ValueKind==JsonValueKind.String?d.GetString():null;
                throw Rejected(method,code,description,data);
            }
            if(!data.TryGetProperty("result",out var result))throw new InvalidDataException($"Telegram · {method}: отсутствует результат.");
            return result;
        }catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(OperationCanceledException){throw new InvalidDataException($"Telegram · {method}: превышено время ожидания. Проверьте доступ к api.telegram.org:443.");}
        catch(InvalidDataException){throw;}
        catch(HttpRequestException e){throw new InvalidDataException($"Telegram · {method}: {e.HttpRequestError switch {HttpRequestError.NameResolutionError=>"ошибка DNS",HttpRequestError.SecureConnectionError=>"ошибка TLS",HttpRequestError.ProxyTunnelError=>"ошибка прокси",HttpRequestError.ConnectionError=>"нет TCP-соединения",_=>"сетевая ошибка"}}. Проверьте исходящий HTTPS к api.telegram.org:443.");}
        catch(Exception){throw new InvalidDataException($"Telegram · {method}: не удалось обработать ответ API.");}
    }
    public async Task<object> Configure(Setup req,CancellationToken ct){
        if(string.IsNullOrWhiteSpace(req.Club)||req.Club.Length>80||req.UserIds is null||req.UserIds.Length>100||req.UserIds.Any(x=>x<=0||x>4503599627370495))throw new InvalidDataException("Нужны клуб и до 100 Telegram ID.");
        // Legacy BaseUrl requests remain readable but are not used; the club server stays local.
        await writes.WaitAsync(ct);try{
            Saved? old;lock(gate){if(records.Length>1)throw new InvalidDataException("Сохранено несколько старых подключений: сначала отключите лишние.");old=records.SingleOrDefault();if(old!=null&&!old.Club.Equals(req.Club.Trim(),StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("На сервере уже подключён бот. Отключите его перед сменой клуба.");}
            var token=string.IsNullOrWhiteSpace(req.Token)&&old!=null?protector.Unprotect(old.TokenCipher):req.Token?.Trim();
            if(token==null||!Regex.IsMatch(token,@"\A[0-9]{5,20}:[A-Za-z0-9_-]{20,100}\z"))throw new InvalidDataException("Некорректный токен BotFather.");
            var proxy=req.Proxy==null?SavedProxy(old):ValidateProxy(req.Proxy);
            using var candidate=CreateProxyClient(proxy);
            var client=candidate??http;
            var me=await Call(token,"getMe",new{},ct,client);var botId=me.GetProperty("id").GetInt64();var username=me.GetProperty("username").GetString()??"";
            lock(gate)if(records.Any(x=>x.BotId==botId&&x.Id!=old?.Id))throw new InvalidDataException("Этот бот уже привязан к другому клубу.");
            var id=old?.Id??Guid.NewGuid().ToString("N");
            var oldEmployees=old==null?Array.Empty<Employee>():Employees(old);
            var users=req.UserIds.Distinct().Select(u=>oldEmployees.FirstOrDefault(e=>e.UserId==u)??Administrator(u)).ToArray();
            // Bot configuration changes do not silently revoke or elevate existing users.
            if(old!=null)users=oldEmployees.Concat(users.Where(e=>!oldEmployees.Any(o=>o.UserId==e.UserId))).ToArray();
            if(users.Length>100)throw new InvalidDataException("Не более 100 сотрудников.");
            // Remove the former Mini App menu when switching an existing installation.
            // getMe and webhook removal are required; optional presentation calls must not block enrollment.
            var webhook=await Call(token,"getWebhookInfo",new{},ct,client);
            if(webhook.ValueKind!=JsonValueKind.Object||!webhook.TryGetProperty("url",out var webhookUrl)||webhookUrl.ValueKind!=JsonValueKind.String)
                throw new InvalidDataException("Telegram не подтвердил состояние webhook.");
            if(!string.IsNullOrEmpty(webhookUrl.GetString())){
                if(!req.RemoveWebhook)throw new InvalidDataException("Активен webhook. Требуется явное подтверждение его отключения для перехода на локальный polling.");
                await Call(token,"deleteWebhook",new{drop_pending_updates=false},ct,client);
            }
            var warnings=new List<string>();
            async Task Optional(string method,object args){try{await Call(token,method,args,ct,client);}catch(InvalidDataException e){warnings.Add(e.Message);}}
            await Optional("setChatMenuButton",new{menu_button=new{type="commands"}});
            await Optional("setMyCommands",CommandMenu());
            var saved=new Saved(id,req.Club.Trim(),protector.Protect(token),"",users.Select(e=>e.UserId).ToArray(),botId,username,users,old?.BotId==botId?old.HealthAlerts:null,old?.BotId==botId?old.EquipmentAlerts:null,old?.BotId==botId?old.GuestAlerts:null,warnings.ToArray(),ProxyCipher:proxy==null?null:protector.Protect(JsonSerializer.Serialize(proxy,Json)));
            Save([saved]);pollStatus=new(botId,DateTimeOffset.UtcNow,"starting");deliveryStatus=null;alertDelivery.Clear();return View(saved);
        }finally{writes.Release();}
    }
    internal long StaffBotId(){lock(gate)return records.Length==1?records[0].BotId:0;}
    internal async Task<StaffInvitations.Challenge?> BeginStaffInvitation(StaffInvitations invites,Func<string?> actor,StaffInvitations.Request req,CancellationToken ct){
        await writes.WaitAsync(ct);
        try{
            Saved? s;lock(gate)s=records.Length==1?records[0]:null;
            return s==null?null:invites.Begin(actor(),s.BotId,req);
        }finally{writes.Release();}
    }
    internal async Task<AdminAccounts.Account?> ConfirmStaffInvitation(StaffInvitations invites,Func<string?> actor,string id,long user,CancellationToken ct){
        await writes.WaitAsync(ct);
        try{
            Saved? s;lock(gate)s=records.Length==1?records[0]:null;
            if(s==null)return null;
            var employees=Employees(s);
            if(!employees.Any(e=>e.UserId==user)&&employees.Length>=100)return null;
            return invites.Confirm(actor(),s.BotId,id,user,(draft,verified)=>{
                if(employees.Any(e=>e.UserId==verified))return;
                var updated=employees.Append(Administrator(verified,draft.Name)).ToArray();
                Save([s with{UserIds=updated.Select(e=>e.UserId).ToArray(),Employees=updated}]);
            });
        }finally{writes.Release();}
    }
    // Setup-only methods are not exposed by the ordinary admin REST API.
    // The setup controller must validate its local session before invoking them.
    internal async Task<InitializationTelegram.Challenge?> BeginOwnerLink(InitializationTelegram setup,string? target,CancellationToken ct){
        await writes.WaitAsync(ct);try{
            Saved? s;lock(gate)s=records.Length==1?records[0]:null;
            if(s==null)return null;
            var token=protector.Unprotect(s.TokenCipher);
            var me=await Call(token,"getMe",new{},ct);
            if(me.ValueKind!=JsonValueKind.Object||!me.TryGetProperty("id",out var id)||id.ValueKind!=JsonValueKind.Number||!id.TryGetInt64(out var bot)||bot!=s.BotId)return null;
            var webhook=await Call(token,"getWebhookInfo",new{},ct);
            if(webhook.ValueKind!=JsonValueKind.Object||!webhook.TryGetProperty("url",out var url)||url.ValueKind!=JsonValueKind.String||!string.IsNullOrEmpty(url.GetString()))return null;
            return setup.Begin(s.BotId,target);
        }finally{writes.Release();}
    }
    internal InitializationTelegram.Status? OwnerLinkStatus(InitializationTelegram setup){
        Saved? s;lock(gate)s=records.Length==1?records[0]:null;
        return s==null?null:setup.Read(s.BotId);
    }
    internal async Task<bool> ConfirmOwnerLink(InitializationTelegram setup,string challengeId,long user,CancellationToken ct){
        await writes.WaitAsync(ct);try{
            Saved? s;lock(gate)s=records.Length==1?records[0]:null;
            if(s==null)return false;
            var employees=Employees(s);
            if(!employees.Any(e=>e.UserId==user)&&employees.Length>=100)return false;
            if(!setup.Confirm(s.BotId,challengeId,user))return false;
            // Do not change any other employee, bot, notification or account.
            if(!employees.Any(e=>e.UserId==user)){
                var updated=employees.Append(Administrator(user)).ToArray();
                Save([s with{UserIds=updated.Select(e=>e.UserId).ToArray(),Employees=updated}]);
            }
            return true;
        }finally{writes.Release();}
    }
    /// <summary>Проверяет подтверждённого владельца и действующего бота без второго polling consumer.</summary>
    internal async Task<InitializationTelegram.VerifiedLink?> VerifyInitializationOwner(string club,InitializationTelegram setup,CancellationToken ct){
        await writes.WaitAsync(ct);
        try{
            Saved? s;lock(gate)s=records.Length==1?records[0]:null;
            if(s==null||s.Club!=club)return null;
            var proof=setup.Verified(s.BotId);
            if(proof==null||!Employees(s).Any(e=>e.UserId==proof.UserId))return null;
            var token=protector.Unprotect(s.TokenCipher);
            var me=await Call(token,"getMe",new{},ct);
            if(me.ValueKind!=JsonValueKind.Object||!me.TryGetProperty("id",out var id)||id.ValueKind!=JsonValueKind.Number||!id.TryGetInt64(out var bot)||bot!=s.BotId)return null;
            var webhook=await Call(token,"getWebhookInfo",new{},ct);
            if(webhook.ValueKind!=JsonValueKind.Object||!webhook.TryGetProperty("url",out var url)||url.ValueKind!=JsonValueKind.String||!string.IsNullOrEmpty(url.GetString()))return null;
            var status=pollStatus;
            if(status==null||status.BotId!=bot||status.State!="online"||DateTimeOffset.UtcNow-status.At>TimeSpan.FromSeconds(60))return null;
            return ReferenceEquals(Find(s.Id),s)&&setup.Verified(bot)==proof?proof:null;
        }finally{writes.Release();}
    }
    // Read-only checks: never consume updates, delete webhook or change the bot settings.
    async Task<IResult> Diagnose(string id,CancellationToken ct){
        if(!await diagnosticGate.WaitAsync(0,ct))return Results.StatusCode(429);
        try{
            var s=Find(id);if(s==null)return Results.NotFound();
            if(DateTimeOffset.UtcNow<nextDiagnostic)return Results.StatusCode(429);
            nextDiagnostic=DateTimeOffset.UtcNow.AddSeconds(10);
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var steps=new List<DiagnosticStep>();string? token;
            try{token=protector.Unprotect(s.TokenCipher);}catch{token=null;}
            if(token==null){steps.Add(new("token","error","Не удалось расшифровать сохранённый токен. Проверьте профиль сервера."));}
            else{
                try{
                    var me=await Call(token,"getMe",new{},timeout.Token);
                    if(me.ValueKind!=JsonValueKind.Object||!me.TryGetProperty("id",out var bot)||!bot.TryGetInt64(out var botId)||botId!=s.BotId)
                        steps.Add(new("getMe","error","Telegram вернул другой или неизвестный ID бота."));
                    else steps.Add(new("getMe","ok","Токен действителен, идентификатор бота совпадает."));
                }catch(InvalidDataException e){steps.Add(new("getMe","error",e.Message));}
                catch(OperationCanceledException) when(!ct.IsCancellationRequested){steps.Add(new("getMe","error","Превышено время проверки HTTPS."));}
                if(steps.Last().State=="ok"){
                    try{
                        var webhook=await Call(token,"getWebhookInfo",new{},timeout.Token);
                        if(webhook.ValueKind!=JsonValueKind.Object||!webhook.TryGetProperty("url",out var url)||url.ValueKind!=JsonValueKind.String)
                            steps.Add(new("webhook","error","Некорректный ответ Telegram."));
                        else if(!string.IsNullOrEmpty(url.GetString()))steps.Add(new("webhook","error","Активен webhook. Локальный getUpdates не сможет получать обновления."));
                        else steps.Add(new("webhook","ok","Webhook отключён. Режим локального опроса разрешён."));
                    }catch(InvalidDataException e){steps.Add(new("webhook","error",e.Message));}
                    catch(OperationCanceledException) when(!ct.IsCancellationRequested){steps.Add(new("webhook","error","Превышено время проверки HTTPS."));}
                }
            }
            if(Find(id) is not {} current||current.BotId!=s.BotId||current.TokenCipher!=s.TokenCipher)return Results.Conflict();
            var poll=pollStatus;
            steps.Add(poll?.BotId==s.BotId&&poll.State=="online"&&DateTimeOffset.UtcNow-poll.At<TimeSpan.FromSeconds(45)
                ?new("poll","ok","Получение обновлений подтверждено.")
                :new("poll","warning",poll?.BotId==s.BotId&&poll.State=="error"?poll.Detail??"Ошибка опроса.":"Нет свежего подтверждения getUpdates."));
            var delivery=deliveryStatus;
            steps.Add(delivery?.BotId==s.BotId?new("delivery",delivery.State=="online"?"ok":"warning",delivery.Detail??"Ответ в личный чат подтверждён."):new("delivery","warning","Отправка ответа ещё не проверена. Напишите /start или /status боту."));
            foreach(var category in new[]{"health","equipment","guest","jobs"}){
                if(alertDelivery.TryGetValue(category,out var evidence)&&evidence.BotId==s.BotId)
                    steps.Add(new("alert-"+category,evidence.State=="online"?"ok":"warning",(evidence.Detail??"Доставка не подтверждена.")+" UTC: "+evidence.At.ToString("yyyy-MM-dd HH:mm:ss",System.Globalization.CultureInfo.InvariantCulture)));
                else steps.Add(new("alert-"+category,"warning","Нет подтверждённой попытки после запуска или перенастройки бота."));
            }
            return Results.Ok(new DiagnosticReport(DateTimeOffset.UtcNow,steps.ToArray()));
        }finally{diagnosticGate.Release();}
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
                            await SendAlert(club,"guest",user,GuestTicketAlerts.Message(club.Club,batch),ct);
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
                        try{if(accounts.FindTelegram(user)==null)continue;await SendAlert(club,"equipment",user,EquipmentAlerts.Message(club.Club,pending),ct);events.Audit("telegram equipment digest delivered club="+club.Id);}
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
                        try{if(accounts.FindTelegram(user)==null)continue;await SendAlert(club,"health",user,message,ct);events.Audit("telegram health digest delivered club="+club.Id);}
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
    static bool ProxySelfTest(){
        foreach(var mode in new[]{"http","https","socks4","socks4a","socks5"}){
            var proxy=ValidateProxy(new(mode,mode+"://127.0.0.1:1080","test",mode.StartsWith("socks4")?null:"fixture"));
            using var client=CreateProxyClient(proxy);
            if(client==null||proxy.Mode!=mode)return false;
        }
        using var direct=CreateProxyClient(new("direct"));
        if(direct==null||CreateProxyClient(new("system"))!=null)return false;
        foreach(var invalid in new ProxySettings[]{new("ftp","ftp://127.0.0.1:1080"),new("http","http://user:fixture@127.0.0.1:1080"),new("http","https://127.0.0.1:1080"),new("socks4","socks4://127.0.0.1:1080","test","fixture"),new("http","http://127.0.0.1:1080/path")}){
            try{ValidateProxy(invalid);return false;}catch(InvalidDataException e){if(e.Message.Contains("fixture"))return false;}
        }
        return true;
    }
    public static bool SelfTest(){
        const string token="123456:TEST_TOKEN_EXAMPLE_1234567890";
        const string init="auth_date=1800000000&query_id=AAExample&user=%7B%22id%22%3A123456789%2C%22first_name%22%3A%22Test%22%7D&hash=3196ccaa40d972b5c35db7447d8a6fb29c3de139c3fd058999d6d031e3e64cca";
        var now=DateTimeOffset.FromUnixTimeSeconds(1800000000);
        using var sample=JsonDocument.Parse("""{"parameters":{"retry_after":72}}""");
        var rejection=Rejected("getUpdates",429,token,sample.RootElement);
        return ProxySelfTest()&&RetryDelay(rejection,5)==72&&!rejection.Message.Contains(token)&&
            ApiFailure("sendMessage",400,"Bad Request: chat not found "+token).Contains("/start")&&
            !ApiFailure("sendMessage",400,token).Contains(token)&&HealthAlerts.SelfTest() && MaintenanceJobs.SupportsFullscreen("0.9.2") && !MaintenanceJobs.SupportsFullscreen("0.9.1") && !MaintenanceJobs.Privileged(CommandId.AgentFullscreen) && ValidEmployees([Administrator(123)]) && AllPermissions.All(p=>Allowed(Administrator(123),p)) && !Allowed(Administrator(123),"unknown") && ProcessLeaseId("club",123,"a")!=ProcessLeaseId("club",124,"a") && !ValidEmployees([Administrator(123),Administrator(123)]) && Validate(init,token,now)==123456789 && Validate(init,token+"x",now)==null && Validate(init.Replace("123456789","987654321"),token,now)==null && Validate(init+"&auth_date=1800000000",token,now)==null && Validate(init,token,now.AddHours(2))==null && Validate(init,token,now.AddMinutes(6),TimeSpan.FromMinutes(5))==null;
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
    // Private chat only. Commands always require a linked, active employee account.
    public async Task PollLocalBot(Store store,CancellationToken ct,InitializationTelegram? setup=null,Func<bool>? operational=null,Func<bool>? blocked=null,StaffInvitations? staff=null,PowerControl? powerControl=null,Releases? releases=null,GuestTickets? tickets=null,HardwareStore? hardware=null,StationGroups? groups=null){
        long bot=0,offset=0,menuBot=0;var nextPower=DateTimeOffset.MinValue;
        var menuRetry=DateTimeOffset.MinValue;
        var lightingCards=new Dictionary<long,(string Token,string Station,string Account,int Message,DateTimeOffset Until,string[] Group,string[] All)>();
        var panels=new Dictionary<long,int>();var ticketGrants=new TelegramTicketConfirmation();var wakeGrants=new TelegramWakeConfirmation();
        while(!ct.IsCancellationRequested){
            if(blocked?.Invoke()==true){await Task.Delay(Timeout.Infinite,ct);return;}
            Saved? club;lock(gate)club=records.Length==1?records[0]:null;
            if(club==null){await Task.Delay(3000,ct);continue;}
            if(bot!=club.BotId){bot=club.BotId;offset=0;panels.Clear();ticketGrants.Clear();wakeGrants.Clear();menuBot=0;menuRetry=DateTimeOffset.MinValue;}
            try{
                var setupOnly=operational?.Invoke()==false;
                var token=protector.Unprotect(club.TokenCipher);
                // One consumer for all Telegram updates; no inbound HTTP or webhook.
                if(!setupOnly&&(!string.IsNullOrEmpty(club.BaseUrl)||!string.IsNullOrEmpty(club.MiniAppOrigin))){
                    await writes.WaitAsync(ct);
                    try{
                        if(!ReferenceEquals(Find(club.Id),club))continue;
                        await Call(token,"setChatMenuButton",new{menu_button=new{type="commands"}},ct);
                        await Call(token,"setMyCommands",CommandMenu(),ct);
                        menuBot=club.BotId;
                        Save([club with{BaseUrl="",MiniAppOrigin=null}]);
                    }finally{writes.Release();}
                    continue;
                }
                // Refresh command discovery on existing installations, without requiring token re-entry.
                // A failed menu update must not interrupt ordinary long polling.
                if(!setupOnly&&menuBot!=club.BotId&&DateTimeOffset.UtcNow>=menuRetry){
                    using var menuTimeout=CancellationTokenSource.CreateLinkedTokenSource(ct);menuTimeout.CancelAfter(TimeSpan.FromSeconds(8));
                    try{
                        await writes.WaitAsync(menuTimeout.Token);
                        try{
                            if(!ReferenceEquals(Find(club.Id),club))continue;
                            await Call(token,"setChatMenuButton",new{menu_button=new{type="commands"}},menuTimeout.Token);
                            await Call(token,"setMyCommands",CommandMenu(),menuTimeout.Token);
                            menuBot=club.BotId;
                        }finally{writes.Release();}
                    }catch(Exception e) when(!ct.IsCancellationRequested){menuRetry=DateTimeOffset.UtcNow.AddSeconds(RetryDelay(e,60));}
                }
                var updates=await Call(token,"getUpdates",new{offset,timeout=10,limit=20,allowed_updates=setupOnly?new[]{"message"}:new[]{"message","widget_query","shared_widget_query"}},ct);
                if(ReferenceEquals(Find(club.Id),club))pollStatus=new(club.BotId,DateTimeOffset.UtcNow,"online");
                foreach(var update in updates.EnumerateArray()){
                    if(blocked?.Invoke()==true)break;
                    offset=Math.Max(offset,update.GetProperty("update_id").GetInt64()+1);
                    if(!setupOnly&&(update.TryGetProperty("widget_query",out var widget)||update.TryGetProperty("shared_widget_query",out widget))){
                        if(widget.ValueKind!=JsonValueKind.Object||!widget.TryGetProperty("id",out var queryId)||queryId.ValueKind!=JsonValueKind.String)continue;
                        var response=TelegramWidgets.Error("Нет доступа. Откройте /panel в личном чате.");
                        if(TelegramWidgets.TryQuery(widget,out var viewer,out var messageId,out var request)&&
                            ReferenceEquals(Find(club.Id),club)&&Employees(club).Any(e=>e.UserId==viewer)&&accounts.FindTelegram(viewer)!=null&&
                            panels.TryGetValue(viewer,out var activeMessage)&&activeMessage==messageId){
                            var stations=store.Views().Where(x=>string.Equals(x.Club,club.Club,StringComparison.OrdinalIgnoreCase)).ToArray();
                            if(request.StartsWith("pc:",StringComparison.Ordinal)){
                                var pc=stations.SingleOrDefault(x=>x.Id==request[3..]);
                                if(pc!=null&&accounts.FindTelegram(viewer) is {} owner){
                                    var nonce=Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
                                    var group=groups?.Read(stations.ToDictionary(x=>x.Id,x=>x.Club)).Groups.SingleOrDefault(g=>g.AgentIds.Contains(pc.Id));
                                    var all=stations.Select(x=>x.Id).ToArray();
                                    lightingCards[viewer]=(nonce,pc.Id,owner.Id,messageId,DateTimeOffset.UtcNow.AddMinutes(2),group?.AgentIds??[],all);
                                    var sample=hardware?.ReadLatest(pc.Id)?.Sample;
                                    var prep=sample?.PreparationRecheck??sample?.Preparation;
                                    var ai=pc.Snapshot?.Ai;
                                    response=JsonSerializer.Serialize(new{nonce,group=group?.Name,count=group?.AgentIds.Length,total=all.Length,ssh=prep?.SshSetupIssue??prep?.SshPolicy,ai=ai?.Preparation?.State??ai?.State});
                                }
                            }else if(request.StartsWith("run:",StringComparison.Ordinal)){
                                response=TelegramWidgets.Error("Выберите ПК заново");
                                if(request.Split(':') is ["run",var nonce,var scope,var kind,var hex]&&
                                   lightingCards.TryGetValue(viewer,out var card)&&card.Token==nonce&&card.Message==messageId&&
                                   card.Until>DateTimeOffset.UtcNow&&TelegramWidgets.LightingAction(kind,hex)){
                                    lightingCards.Remove(viewer);
                                    await writes.WaitAsync(ct);
                                    try{
                                        if(ReferenceEquals(Find(club.Id),club)&&operational?.Invoke()!=false&&blocked?.Invoke()!=true&&
                                           accounts.FindTelegram(viewer)?.Id==card.Account&&Employees(club).Any(e=>e.UserId==viewer&&(kind=="pair"?Allowed(e,CommandId.RgbMsiBoard)&&Allowed(e,CommandId.RgbMouse):Allowed(e,kind)))&&
                                           store.Views().Any(x=>x.Id==card.Station&&x.Club.Equals(club.Club,StringComparison.OrdinalIgnoreCase))&&
                                           releases?.Target(card.Station)?.State!="applying"){
                                            if(kind is "pair" or CommandId.RgbMsiBoard or CommandId.RgbMsiDram or CommandId.RgbMouse or CommandId.RgbKeyboardPersist){
                                                var targets=scope switch{"g"=>card.Group,"a"=>card.All,"p"=>[card.Station],_=>Array.Empty<string>()};
                                                var live=store.Views().Where(x=>x.Club.Equals(club.Club,StringComparison.OrdinalIgnoreCase)).Select(x=>x.Id).ToHashSet();
                                                if(targets.Length>0&&targets.All(live.Contains)){
                                                    var ready=targets.Where(id=>releases?.Target(id)?.State!="applying").ToArray();
                                                    int accepted=0;
                                                    foreach(var ids in ready.Chunk(100)){
                                                        var policy=new StationPolicyRequest(true,ids,
                                                            PcColor:kind is "pair" or MaintenanceJobs.MsiBoard?hex:null,
                                                            DramColor:kind==MaintenanceJobs.MsiRam?hex:null,
                                                            MouseColor:kind is "pair" or CommandId.RgbMouse?hex:null,
                                                            KeyboardColor:kind==CommandId.RgbKeyboardPersist?hex:null);
                                                        if(policy.Steps() is {} steps)accepted+=store.AssignPolicies(ids,steps,card.Account,telegram:true).Count(x=>x.Status=="accepted");
                                                    }
                                                    response=JsonSerializer.Serialize(new{status=$"Принято {accepted} из {targets.Length} ПК"});
                                                }
                                            }else if(scope=="p"){
                                                var batch=new BatchJob([card.Station],kind,hex==""?null:hex,ConfirmInstallation:kind==CommandId.UpdateGhub);
                                                var status=JsonSerializer.SerializeToElement(store.Batch(batch,"telegram",card.Account).Single()).GetProperty("status").GetString();
                                                response=JsonSerializer.Serialize(new{status});
                                            }
                                        }
                                    }finally{writes.Release();}
                                }
                            }else if(request=="tickets"){
                                if(!Employees(club).Any(e=>e.UserId==viewer&&Allowed(e,"guest-tickets")))response=TelegramWidgets.Error("Нет доступа");
                                else if(tickets==null)response=TelegramWidgets.Error("Данные обращений недоступны");
                                else try{response=tickets.WidgetSummary(stations.Select(x=>x.Id),DateTimeOffset.UtcNow);}catch(Exception) when(!ct.IsCancellationRequested){response=TelegramWidgets.Error("Данные обращений недоступны");}
                            }else if(request=="releases"){
                                if(releases==null)response=TelegramWidgets.Error("Данные релизов недоступны");
                                else try{response=releases.WidgetSummary(stations.Select(x=>x.Id));}catch(Exception) when(!ct.IsCancellationRequested){response=TelegramWidgets.Error("Данные релизов недоступны");}
                            }else{
                                var rows=stations.OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).Select(x=>new TelegramWidgets.Station(x.Name,x.Online,x.ServiceOnline,x.Id)).ToArray();
                                response=TelegramWidgets.Reply(request,rows,PersonalNotices(club,viewer));
                            }
                        }
                        if(!ReferenceEquals(Find(club.Id),club))continue;
                        using var answerTimeout=CancellationTokenSource.CreateLinkedTokenSource(ct);answerTimeout.CancelAfter(TimeSpan.FromSeconds(6));
                        try{await Call(token,"answerWidgetQuery",new{widget_query_id=queryId.GetString(),data=response},answerTimeout.Token);}
                        catch(Exception) when(!ct.IsCancellationRequested){/* A late or expired widget answer must not stop polling. */}
                        continue;
                    }
                    if(update.TryGetProperty("message",out var setupMessage)&&setup!=null&&ReferenceEquals(Find(club.Id),club)&&setup.Observe(club.BotId,setupMessage) is {} candidate){
                        try{
                            await Call(token,"sendMessage",new{chat_id=candidate.UserId,text="F5 · Подтвердите привязку в веб-панели сервера. Это сообщение проверяет доставку."},ct);
                            if(ReferenceEquals(Find(club.Id),club))setup.MarkDelivered(candidate);
                        }catch(InvalidDataException e){if(ReferenceEquals(Find(club.Id),club))deliveryStatus=new(club.BotId,DateTimeOffset.UtcNow,"error",e.Message);}
                        continue;
                    }
                    if(setupOnly||operational?.Invoke()==false)continue;
                    if(staff!=null&&update.TryGetProperty("message",out var staffMessage)&&ReferenceEquals(Find(club.Id),club)&&staff.Observe(club.BotId,staffMessage) is {} invitation){
                        try{
                            await Call(token,"sendMessage",new{chat_id=invitation.UserId,text="F5 · Telegram подтверждён. Дождитесь активации аккаунта старшим администратором."},ct);
                            if(ReferenceEquals(Find(club.Id),club))staff.MarkDelivered(invitation);
                        }catch(InvalidDataException e){if(ReferenceEquals(Find(club.Id),club))deliveryStatus=new(club.BotId,DateTimeOffset.UtcNow,"error",e.Message);}
                        continue;
                    }
                    if(!update.TryGetProperty("message",out var message)||!message.TryGetProperty("chat",out var chat)||chat.GetProperty("type").GetString()!="private"||
                       !message.TryGetProperty("from",out var from)||!message.TryGetProperty("text",out var text))continue;
                    var user=from.GetProperty("id").GetInt64();
                    if(chat.GetProperty("id").GetInt64()!=user||!message.TryGetProperty("date",out var date)||DateTimeOffset.UtcNow.ToUnixTimeSeconds()-date.GetInt64()>300)continue;
                    var current=Find(club.Id);
                    if(current==null||!ReferenceEquals(current,club)||!Employees(current).Any(e=>e.UserId==user))continue;
                    var command=ChatCommand(text.GetString(),club.Username);
                    if(command.Length==0)continue;
                    var account=accounts.FindTelegram(user);
                    if(command=="/panel"&&account!=null){
                        try{
                            var panel=await Call(token,"sendWidget",new{chat_id=user,html=TelegramWidgets.Html,allow_queries=true,is_shared=false,protect_content=true,caption="F5 · мониторинг клуба"},ct);
                            if(ReferenceEquals(Find(club.Id),club)&&accounts.FindTelegram(user)!=null){
                                if(panels.Count>=1000)panels.Clear();
                                panels[user]=panel.GetProperty("message_id").GetInt32();
                                deliveryStatus=new(club.BotId,DateTimeOffset.UtcNow,"online");
                            }
                        }catch(InvalidDataException e){
                            if(ReferenceEquals(Find(club.Id),club))deliveryStatus=new(club.BotId,DateTimeOffset.UtcNow,"error",e.Message);
                            if(ReferenceEquals(Find(club.Id),club)&&accounts.FindTelegram(user)!=null)
                                try{await Call(token,"sendMessage",new{chat_id=user,text="Панель недоступна. Нажмите «Состояние ПК» или обновите Telegram.",reply_markup=ReplyMenu()},ct);}catch(InvalidDataException){}
                        }
                        continue;
                    }
                    string reply;
                    if(account==null)reply="F5: попросите администратора клуба привязать ваш Telegram ID к активному аккаунту в локальной панели.";
                    else if(command is "/rgb" or "/network"){
                        var age=DateTimeOffset.UtcNow.ToUnixTimeSeconds()-date.GetInt64();
                        if(age is <0 or >60||message.TryGetProperty("forward_origin",out _))reply="F5 · Отправьте свежую команду напрямую.";
                        else if(RemoteAction(command,text.GetString()) is not {} action)
                            reply=command=="/rgb"?"F5 · /rgb PC01 board #3366FF. Зоны — board, ram, mouse, keyboard.":"F5 · /network PC01 warp confirm. Варианты: zapret, restart, warp. Команда может установить ПО и изменить подключение.";
                        else if(PowerStation(store.Views(),club.Club,action.Station) is not {} target)reply="F5 · Не найдено однозначное имя ПК клуба.";
                        else{
                            await writes.WaitAsync(ct);
                            try{
                                if(!ReferenceEquals(Find(club.Id),club)||operational?.Invoke()==false||blocked?.Invoke()==true||
                                    accounts.FindTelegram(user)?.Id!=account.Id||!Employees(club).Any(e=>e.UserId==user&&Allowed(e,action.Kind))||
                                    PowerStation(store.Views(),club.Club,action.Station)?.Id!=target.Id||releases?.Target(target.Id)?.State=="applying")
                                    reply="F5 · Проверьте права, состояние станции и обновления.";
                                else{
                                    var request=new BatchJob([target.Id],action.Kind,action.Color,ConfirmNetwork:MaintenanceJobs.NetworkFix(action.Kind));
                                    var status=JsonSerializer.SerializeToElement(store.Batch(request,"telegram",account.Id).Single()).GetProperty("status").GetString();
                                    reply="F5 · "+target.Name+" · "+(status switch{
                                        "queued"=>"В очереди. Результат появится в истории станции.",
                                        "region-blocked"=>"Запуск Zapret доступен только при подтверждённом регионе Россия.",
                                        _=>"Задание не принято · "+status
                                    });
                                }
                            }finally{writes.Release();}
                        }
                    }
                    else if(command=="/status"){
                        var stations=store.Views().Where(x=>string.Equals(x.Club,club.Club,StringComparison.OrdinalIgnoreCase)).ToArray();
                        reply=$"F5 · {club.Club}\nПК онлайн: {stations.Count(x=>x.Online)} / {stations.Length}\nСлужбы онлайн: {stations.Count(x=>x.ServiceOnline)}";
                    }else if(command=="/power"){
                        if(powerControl==null)reply="F5: просмотр питания недоступен.";
                        else{
                            var raw=text.GetString()??"";var parts=raw.Trim().Split(' ',2,StringSplitOptions.TrimEntries);var name=parts.Length==2?parts[1]:"";
                            if(name.Length==0)reply="F5: /power <точное имя ПК>. Только просмотр состояния.";
                            else if(DateTimeOffset.UtcNow<nextPower)reply="F5: опрос питания ограничен. Повторите через 10 секунд.";
                            else if(PowerStation(store.Views(),club.Club,name) is not {} station)reply="F5: ПК не найден однозначно в текущем клубе.";
                            else{
                                nextPower=DateTimeOffset.UtcNow.AddSeconds(10);var view=await powerControl.Read(station,ct);
                                if(!ReferenceEquals(Find(club.Id),club)||operational?.Invoke()==false||accounts.FindTelegram(user)==null||!Employees(club).Any(e=>e.UserId==user)||PowerStation(store.Views(),club.Club,name)?.Id!=station.Id)continue;
                                reply=PowerStatusText(station.Name,view);
                            }
                        }
                    }else if(command is "/wake" or "/wake_confirm"){
                        var scope=new TelegramTicketConfirmation.Scope(club.BotId,club.Id,user,account.Id);
                        if(powerControl==null||!Employees(club).Any(e=>e.UserId==user&&Allowed(e,"wake-pc")))reply="F5: Wake-on-LAN недоступен.";
                        else if(command=="/wake"){
                            var raw=text.GetString()??"";var parts=raw.Trim().Split(' ',2,StringSplitOptions.TrimEntries);var name=parts.Length==2?parts[1]:"";
                            var station=PowerStation(store.Views(),club.Club,name);
                            if(station==null)reply="F5: укажите однозначное имя ПК текущего клуба: /wake <имя ПК>.";
                            else if(station.Online||station.ServiceOnline)reply="F5: станция уже на связи. Включение не требуется.";
                            else if(!powerControl.WakeReady(station.Id))reply="F5: нет настроенного локального маршрута Wake-on-LAN.";
                            else{
                                var grant=wakeGrants.Issue(scope,station.Id,station.Name,DateTimeOffset.UtcNow);
                                reply=$"F5 · Запрос Wake-on-LAN: {GuestTickets.CleanName(station.Name)}. Отсутствие связи не доказывает выключение. Для отправки одного пакета в течение 2 минут отправьте /wake_confirm {grant.Code}.";
                            }
                        }else{
                            var now=DateTimeOffset.UtcNow;var age=now.ToUnixTimeSeconds()-date.GetInt64();
                            if(age<0||age>120)reply="F5: сообщение устарело. Повторите /wake.";
                            else if(wakeGrants.Take(scope,TelegramTicketConfirmation.Code(text.GetString()),now) is not {} grant)reply="F5: код неверен, истёк или уже использован.";
                            else{
                                await writes.WaitAsync(ct);
                                try{
                                    bool AllowedNow(){
                                        if(!ReferenceEquals(Find(club.Id),club)||operational?.Invoke()==false||blocked?.Invoke()==true||
                                           accounts.FindTelegram(user)?.Id!=account.Id||!Employees(club).Any(e=>e.UserId==user&&Allowed(e,"wake-pc"))||grant.Until<=DateTimeOffset.UtcNow)return false;
                                        return PowerStation(store.Views(),club.Club,grant.Name) is {} target&&target.Id==grant.StationId&&!target.Online&&!target.ServiceOnline;
                                    }
                                    if(!AllowedNow())reply="F5: состояние станции или права изменились. Запрос отменён.";
                                    else{
                                        var result=await powerControl.Execute(grant.StationId,new(grant.RequestId,"wake","Подтверждённое включение через Telegram",true),"telegram-chat",account.Id,ct,AllowedNow);
                                        reply=TelegramWakeConfirmation.Outcome(result);
                                    }
                                }finally{writes.Release();}
                            }
                        }
                    }else if(command is "/tickets" or "/ticket_confirm"){
                        var scope=new TelegramTicketConfirmation.Scope(club.BotId,club.Id,user,account.Id);
                        if(tickets==null||!Employees(club).Any(e=>e.UserId==user&&Allowed(e,"guest-tickets")))reply="F5: обращения недоступны.";
                        else if(command=="/tickets"){
                            var stations=store.Views().Where(x=>string.Equals(x.Club,club.Club,StringComparison.OrdinalIgnoreCase)).ToDictionary(x=>x.Id,x=>x.Name);
                            reply=ticketGrants.Issue(scope,tickets.ChatOpen(stations),DateTimeOffset.UtcNow);
                        }else{
                            var now=DateTimeOffset.UtcNow;
                            var age=now.ToUnixTimeSeconds()-date.GetInt64();
                            if(age<0||age>120)reply="F5: сообщение устарело. Откройте /tickets.";
                            else if(ticketGrants.Take(scope,TelegramTicketConfirmation.Code(text.GetString()),now) is not {} grant)reply="F5: код неверен, истёк или уже использован. Откройте /tickets.";
                            else{
                                await writes.WaitAsync(ct);
                                try{
                                    if(!ReferenceEquals(Find(club.Id),club)||operational?.Invoke()==false||blocked?.Invoke()==true||
                                        accounts.FindTelegram(user)?.Id!=account.Id||!Employees(club).Any(e=>e.UserId==user&&Allowed(e,"guest-tickets"))||grant.Until<=DateTimeOffset.UtcNow)continue;
                                    var ids=store.Views().Where(x=>string.Equals(x.Club,club.Club,StringComparison.OrdinalIgnoreCase)).Select(x=>x.Id).ToHashSet(StringComparer.Ordinal);
                                    var result=tickets.Update(grant.Ticket,new(grant.Expected,grant.Next,true),new GuestTickets.Actor(account.Id,GuestTickets.CleanName(account.Name)),ids);
                                    reply=result is IStatusCodeHttpResult {StatusCode:204}?"F5: статус изменён. Откройте /tickets.":"F5: обращение изменилось или недоступно. Откройте /tickets.";
                                }finally{writes.Release();}
                            }
                        }
                    }else if(command=="/notifications")reply=NotificationStatus(current,user);
                    else reply="F5 · Главное меню\nВыберите кнопку: «Панель клуба» — интерактивный виджет, «Состояние ПК» — текстовая сводка, «Уведомления» — ваши настройки и проверка ответа бота, «Помощь» — это меню. «Обращения» — список и одноразовые команды подтверждения. /power <имя ПК> — только чтение состояния питания. /wake <имя ПК> — подтверждённый Wake-on-LAN.\nПодсветка · /rgb PC01 mouse #3366FF или /rgb PC01 pc #3366FF.\nСеть · /network для справки.";
                    if(ReferenceEquals(Find(club.Id),club)&&Employees(club).Any(e=>e.UserId==user)&& (account==null||accounts.FindTelegram(user)!=null)){
                        try{
                            await Call(token,"sendMessage",new{chat_id=user,text=reply,reply_markup=account!=null?ReplyMenu():new{remove_keyboard=true}},ct);
                            if(ReferenceEquals(Find(club.Id),club))deliveryStatus=new(club.BotId,DateTimeOffset.UtcNow,"online");
                        }catch(InvalidDataException e){
                            if(ReferenceEquals(Find(club.Id),club))deliveryStatus=new(club.BotId,DateTimeOffset.UtcNow,"error",e.Message);
                            // A failed private chat does not mark the polling connection offline.
                            if(e.Data["RetrySeconds"] is int seconds){await Task.Delay(TimeSpan.FromSeconds(seconds),ct);break;}
                        }
                    }
                }
            }catch(Exception e) when(!ct.IsCancellationRequested){if(ReferenceEquals(Find(club.Id),club))pollStatus=new(club.BotId,DateTimeOffset.UtcNow,"error",e is InvalidDataException?e.Message:"Ошибка обработки обновлений Telegram.");await Task.Delay(TimeSpan.FromSeconds(RetryDelay(e,5)),ct);}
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
            var proxyFixture=new ProxySettings("socks5","socks5://127.0.0.1:1080","fixture-user","fixture-secret");
            saved=saved with{ProxyCipher=tg.protector.Protect(JsonSerializer.Serialize(proxyFixture,Json))};
            tg.Save([saved]);
            var reopenedProxy=new TelegramClub(root,provider,accounts);
            if(reopenedProxy.SavedProxy(reopenedProxy.Find(clubId))!=proxyFixture||File.ReadAllText(tg.file).Contains("fixture-secret")||JsonSerializer.Serialize(tg.View(saved)).Contains("fixture-secret"))throw new Exception("Proxy persistence or secret protection failed");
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
    public static void Map(RouteGroupBuilder admin,WebApplication app,TelegramClub tg,Store store,SoftwareStore software,VendorCatalog vendors,HardwareStore hardware,EventStore events,Releases releases,LiveProcesses live,NetworkTrafficStore traffic,RouterTrafficLimits trafficLimits,GuestTickets tickets,GuestLanRooms gameRooms,ServerInitialization? initialization=null,Func<HttpContext,bool>? canManageStaff=null){
        bool StaffAllowed(HttpContext ctx)=>initialization?.RequiresManagedStaff!=true||canManageStaff?.Invoke(ctx)==true;
        bool ManagedStaff()=>initialization?.RequiresManagedStaff==true;
        admin.MapGet("/telegram",()=>tg.List());
        admin.MapPost("/telegram/{id}/diagnose",(string id,HttpContext ctx)=>!AdminSessions.SameOrigin(ctx)?Task.FromResult(Results.Unauthorized()):tg.Diagnose(id,ctx.RequestAborted));
        admin.MapPost("/telegram",async Task<IResult>(Setup req,HttpContext ctx)=>{if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();if(!StaffAllowed(ctx))return Results.StatusCode(403);try{return Results.Ok(await tg.Configure(req with{Club=store.RequireClub(req.Club),UserIds=ManagedStaff()?[]:req.UserIds},ctx.RequestAborted));}catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}catch{return Results.BadRequest(new{error="Не удалось сохранить конфигурацию Telegram."});}});
        admin.MapPost("/telegram/{id}/accounts/{accountId}/bind",async Task<IResult>(string id,string accountId,LocalBinding req,HttpContext ctx)=>{if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();if(!StaffAllowed(ctx)||ManagedStaff())return Results.StatusCode(403);return await tg.BindLocalAccount(id,accountId,req,events,ctx.RequestAborted);});
        admin.MapPost("/telegram/{id}/employees",async Task<IResult>(string id,EmployeeUpdate req,HttpContext ctx)=>{if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();if(!StaffAllowed(ctx)||ManagedStaff())return Results.StatusCode(403);try{var result=await tg.SetEmployees(id,req.Employees,ctx.RequestAborted);if(result==null)return Results.NotFound();events.Audit("telegram employee permissions changed club="+id);return Results.Ok(result);}catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}});
        admin.MapPost("/telegram/{id}/guest-alerts",async Task<IResult>(string id,GuestAlertPolicy req,HttpContext ctx)=>{try{var result=await tg.SetGuestAlerts(id,req,ctx.RequestAborted);if(result==null)return Results.NotFound();events.Audit("telegram guest ticket alert policy changed club="+id);return Results.Ok(result);}catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}});
        admin.MapPost("/telegram/{id}/equipment-alerts",async Task<IResult>(string id,EquipmentAlertPolicy req,HttpContext ctx)=>{try{var result=await tg.SetEquipmentAlerts(id,req,ctx.RequestAborted);if(result==null)return Results.NotFound();events.Audit("telegram equipment alert policy changed club="+id);return Results.Ok(result);}catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}});
        admin.MapPost("/telegram/{id}/health-alerts",async Task<IResult>(string id,HealthAlertPolicy req,HttpContext ctx)=>{try{var result=await tg.SetHealthAlerts(id,req,ctx.RequestAborted);if(result==null)return Results.NotFound();events.Audit("telegram health alert policy changed club="+id);return Results.Ok(result);}catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}});
        admin.MapDelete("/telegram/{id}",async Task<IResult>(string id,HttpContext ctx)=>{if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();if(!StaffAllowed(ctx))return Results.StatusCode(403);return await tg.Remove(id,ctx.RequestAborted)?Results.NoContent():Results.NotFound();});
    }
}
