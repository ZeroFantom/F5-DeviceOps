using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
namespace F5.Shared;
/// <summary>Этапы проверки, подготовки шейдеров и запуска игры, распознаваемые локальной службой.</summary>
public enum GameStage
{
    /// <summary>Проверка установки игры и состояния кеша шейдеров.</summary>
    Checking=1,
    /// <summary>Подготовка кеша шейдеров перед запуском игры.</summary>
    Preparing=2,
    /// <summary>Пригодный кеш уже найден, повторный прогрев не требуется.</summary>
    Cached=3,
    /// <summary>Запуск игры после проверки или подготовки кеша.</summary>
    Launching=4
}

// The service constructs the displayed text itself. No engine output, paths or
// command arguments cross the local pipe. An unavailable I/O counter is not zero.
/// <summary>Этап запуска игры с временем подготовки и доступными счётчиками ввода-вывода.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GameProgress(GameStage Stage,int Seconds=0,long? ReadBytes=null,long? WrittenBytes=null){
    static bool Counter(long? value)=>value is null or >=0 and <=1_000_000_000_000_000L;
    /// <summary>Проверяет диапазоны значений и разрешает счётчики только для этапа подготовки.</summary>
    public bool Valid()=>Stage switch{
        GameStage.Preparing=>Seconds is >=0 and <=3600&&Counter(ReadBytes)&&Counter(WrittenBytes),
        GameStage.Checking or GameStage.Cached or GameStage.Launching=>Seconds==0&&ReadBytes==null&&WrittenBytes==null,
        _=>false
    };
    /// <summary>Формирует описание этапа для обычного или расширенного запуска без вывода путей и аргументов.</summary>
    public string Format(bool enhanced=false){
        if(!Valid())throw new InvalidDataException("Invalid game progress");
        return Stage switch{
            GameStage.Checking=>"VODKA · Проверка файлов",
            GameStage.Cached=>"VODKA · Кэш шейдеров уже подготовлен",
            GameStage.Launching=>enhanced?"VODKA · GTA 6 · Расширенный запуск":"VODKA · Запуск GTA 6",
            _=>FormattableString.Invariant($"VODKA · Подготовка шейдеров · {Seconds/60:00}:{Seconds%60:00}")+
                (ReadBytes is {} bytes?" · прочитано "+(bytes/1_000_000_000m).ToString("0.0",CultureInfo.InvariantCulture).Replace('.',',')+" ГБ":"")
        };
    }
}
/// <summary>Сведения о ходе запуска игры, привязанные к заданию станции.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GameProgressReport(string Id,GameProgress Value,bool Cached=false){
    /// <summary>Проверяет идентификатор задания и допустимость признака готового кэша для текущего этапа.</summary>
    public bool Valid()=>Guid.TryParseExact(Id,"N",out _)&&Value?.Valid()==true&&(!Cached||Value.Stage==GameStage.Launching);
}
/// <summary>Сообщение о неудачном старте исполнителя FlaUI с недостаточными правами.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkerStartReport(string Id,int ExitCode){
    /// <summary>Проверяет идентификатор задания и ожидаемый код завершения исполнителя.</summary>
    public bool Valid()=>ExitCode==21&&Guid.TryParseExact(Id,"N",out _);
}
/// <summary>Один локальный запрос на соединение; маршрут ограничен разрешённым перечнем.</summary>
public record LocalAgentRequest(string Id,string Token,string Method,string Path,string? Body,string? GuestToken=null,bool? WorkerAvailable=null,string? WorkerDeclined=null,bool AppsSupported=false,AppReceipt? AppResult=null,string? AppsStatus=null,GameProgressReport? GameStatus=null,WorkerStartReport? WorkerStart=null,bool HubSupported=false);
/// <summary>Предложение на подготовку клиента G HUB с контрольной суммой пакета для текущего задания.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record HubClientOffer(string Id,string Sha256){
    // Intermediate heartbeats must never acknowledge completion of an offer.
    /// <summary>Промежуточные стадии проверки и загрузки клиента G HUB.</summary>
    public const string Checking="hub-checking",Downloading="hub-downloading";
    /// <summary>Проверяет соответствие предложения выданному заданию G HUB и допустимость последующей настройки мыши.</summary>
    public bool Matches(Job? job)=>Guid.TryParseExact(Id,"N",out _)&&CentralAssets.HashValid(Sha256)&&
        job is {Kind:CommandId.UpdateGhub,State:"delivered",Origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin,Color:null,CancelRequested:false,ConfirmNvidiaBundle:false,ConfirmNvidiaAppTerms:false}&&
        job.Id==Id&&(job.MouseAfterGHub==null||MouseContinuation.Authorized(job));
    /// <summary>Распознаёт итоговый код обработки предложения клиента G HUB.</summary>
    public static bool Result(string? code)=>InstallerProtocol.GHubResult(code)||code is "hub-session" or "hub-busy" or "hub-installer" or "hub-preparation";
}
/// <summary>Ответ локального посредника: HTTP-подобный код и необязательное JSON-тело.</summary>
/// <param name="Status">Код результата посредника или сервера.</param>
/// <param name="Body">Тело ответа; не предназначено для необработанного журналирования.</param>
/// <param name="ServerOrigin">Проверенный адрес сервера после смены привязки.</param>
/// <param name="WorkerJob">Данные задания фонового исполнителя.</param>
/// <param name="AppJob">Задание интерактивного приложения.</param>
/// <param name="Hub">Предложение обновить G HUB с идентификатором задания и контрольной суммой пакета.</param>
public record LocalAgentReply(int Status,string? Body,string? ServerOrigin=null,string? WorkerJob=null,string? AppJob=null,HubClientOffer? Hub=null);
/// <summary>Контракт локального IPC: little-endian длина и UTF-8 JSON, не более 2 МиБ на обычный кадр, 10 МиБ для переноса рабочего стола.</summary>
public static class LocalTransport {
    /// <summary>Имя локального канала Agent/Service версии 1.</summary>
    public const string PipeName="F5.DeviceOps.Agent.v1";
    const int MaxFrame=2*1024*1024;
    const int DesktopFrame=10*1024*1024;
    const string DesktopImagesWorkPath="desktop/work?shortcuts=1&backgrounds=1";
    /// <summary>Путь опроса заданий рабочего стола с поддержкой фонов, точной раскладки и папок.</summary>
    const string DesktopFoldersWorkPath=DesktopImagesWorkPath+"&exact=1&folders=1";
    /// <summary>Объявляет поддержку слайдшоу, чтобы старый агент не применил только первый кадр.</summary>
    const string DesktopSlidesWorkPath=DesktopFoldersWorkPath+"&slides=1";
    /// <summary>Объявляет поддержку явного выбора выравнивания при точном переносе; старые маршруты остаются допустимыми.</summary>
    public const string DesktopWorkPath=DesktopSlidesWorkPath+"&placement=1";
    /// <summary>Фиксированный запрос состояния гостевой политики во время локального прогрева; не обычный heartbeat.</summary>
    public const string GuestWarmupPath="guest-warmup/status";
    /// <summary>Локальный канал двух сетевых запросов для активной консоли до входа.</summary>
    public const string GuestInternetPath="guest-internet";
    static readonly JsonSerializerOptions InternetJson=new(JsonSerializerDefaults.Web){
        AllowDuplicateProperties=false,
        PropertyNameCaseInsensitive=false,
        UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    /// <summary>Допускает только выбор одной цели или чтение статуса по ID без произвольных полей.</summary>
    public static GuestConnectionRequest? InternetRequest(LocalAgentRequest r){
        if(r.Path!=GuestInternetPath||r.Method!="POST"||r.Body is not {Length:>0 and <=192}||
           r.GuestToken!=null||r.WorkerAvailable!=null||r.WorkerDeclined!=null||r.AppsSupported||
           r.AppResult!=null||r.AppsStatus!=null||r.GameStatus!=null||r.WorkerStart!=null||r.HubSupported)return null;
        try{
            var input=JsonSerializer.Deserialize<GuestConnectionRequest>(r.Body,InternetJson);
            if(input is not {RequestId:null,Confirm:false})return null;
            return (input.JobId==null?GuestConnection.ConsoleTarget(input.Target):
                input.Target==null&&Guid.TryParseExact(input.JobId,"N",out _))?input:null;
        }catch(JsonException){return null;}
    }
    static bool WarmupRequest(LocalAgentRequest r){
        if(r.Method!="POST"||r.Body is not {Length:>0 and <=128}||r.WorkerAvailable!=null||r.WorkerDeclined!=null||r.AppsSupported||r.AppResult!=null||r.AppsStatus!=null||r.GameStatus!=null||r.WorkerStart!=null||r.HubSupported)return false;
        try{return JsonSerializer.Deserialize<GuestWarmupRequest>(r.Body,new JsonSerializerOptions(JsonSerializerDefaults.Web)) is {} request&&Guid.TryParseExact(request.Attempt,"N",out _);}
        catch(JsonException){return false;}
    }
    /// <summary>Максимальный размер результата задания рабочего стола в байтах.</summary>
    public const int DesktopResultLimit=8*1024*1024;
    static readonly JsonSerializerOptions Wire=new(){Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
    static int Limit<T>()=>typeof(T)==typeof(LocalAgentRequest)||typeof(T)==typeof(LocalAgentReply)?DesktopFrame:MaxFrame;
    /// <summary>Заголовок с идентификатором действующего гостевого сеанса.</summary>
    public const string GuestSessionHeader="X-F5-Guest-Session";
    /// <summary>Определяет по первому сегменту пути, требуется ли отдельная авторизация гостя.</summary>
    public static bool RequiresGuestSession(string? path)=>path?.Split('/',2)[0].ToLowerInvariant() is
        "guest-club" or "guest-faceit" or "guest-network" or "guest-pool" or "game-rooms" or "guest-browser-request" or "guest-ticket" or "guest-ideas" or "guest-bonus-estimate" or "guest-knowledge" or "guest-scenario-library" or "guest-graph-library" or "guest-friends" or "gaming-profile";
    /// <summary>Проверяет формат токена гостевого сеанса до передачи запроса локальной службе.</summary>
    public static bool ValidGuestToken(string? token)=>token is {Length:64}&&token.All(Uri.IsHexDigit);
    /// <summary>Принимает смену адреса только при сохранённом TLS pin; не меняет доверие и токены.</summary>
    public static Uri? RecoveredOrigin(string current,string? pin,string? proposed){
        if(pin==null||!LocalTls.ValidPin(pin)||BootstrapPairing.Origin(current) is not {} old||
            proposed is not {Length:>0 and <=512}||BootstrapPairing.Origin(proposed) is not {} next||next==old)return null;
        return next;
    }
    /// <summary>Проверяет структуру обычного запроса Agent без проверки подлинности токена сервером.</summary>
    /// <param name="r">Недоверенный запрос, в том числе null.</param>
    /// <returns>Истина только при соответствии формату и перечню маршрутов. Не подтверждает авторизацию.</returns>
    public static bool Valid(LocalAgentRequest? r)=>r!=null&&r.Path!=null&&Guid.TryParseExact(r.Id,"N",out _)&&r.Token is {Length:64}&&r.Token.All(Uri.IsHexDigit)&&
        (!r.HubSupported||r.Method=="POST"&&r.Path=="heartbeat"&&r.WorkerAvailable!=null)&&
        (r.WorkerStart==null||r.Method=="POST"&&r.Path=="heartbeat"&&r.WorkerAvailable==true&&r.WorkerDeclined==null&&r.WorkerStart.Valid())&&
        (r.GameStatus==null||r.Method=="POST"&&r.Path=="heartbeat"&&r.WorkerAvailable!=null&&r.AppResult==null&&r.GameStatus.Valid())&&
        (r.GuestToken==null||(RequiresGuestSession(r.Path)||r.Path==GuestWarmupPath)&&ValidGuestToken(r.GuestToken))&&(r.Path==GuestInternetPath?InternetRequest(r)!=null:r.Path==GuestWarmupPath?WarmupRequest(r):r.Method switch {
        "GET"=>(r.Path is "gaming-profile/gta6/status" or "guest-club" or "download-rules" or "software" or "guest-knowledge" or "desktop/work" or "desktop/work?shortcuts=1" or DesktopImagesWorkPath or DesktopFoldersWorkPath or DesktopSlidesWorkPath or DesktopWorkPath or "guest-ticket" or "game-rooms" or "game-rooms/invitations" or "game-rooms/lobby" or "guest-friends" or "guest-scenario-library" or "guest-graph-library"||ChatPath(r.Path))&&r.Body==null,
        "WAIT"=>r.Path=="wake"&&long.TryParse(r.Body,out _),
        "POST"=>r.Body!=null&&r.Body.Length<=(r.Path=="desktop/result"?DesktopResultLimit:512*1024)&&(r.Path is "download-alert" or "device-use/record" or "guest-club" or "guest-faceit" or "guest-network" or "guest-pool/submit" or "guest-pool/read" or "guest-pool/cancel" or "pool-worker/poll" or "pool-worker/result" or "pool-worker/minecraft" or "game-rooms/minecraft-host" or "heartbeat" or "events" or "process-view" or "guest-notice/ack" or "guest-browser-request/claim" or "guest-browser-request/decision" or "guest-ticket" or "guest-account/register" or "guest-account/login" or "guest-account/renew" or "guest-account/logout" or "guest-ideas" or "guest-bonus-estimate" or "game-rooms/open" or "game-rooms/launch" or "game-rooms/extend" or "game-rooms/close" or "game-rooms/invite" or "game-rooms/invite-peers" or "game-rooms/invite-friend" or "guest-friends/request" or "guest-friends/decision" or "game-rooms/join" or "game-rooms/attendance" or "gaming-profile/issue" or "gaming-profile/redeem" or "ai-download/claim" or "ai-download/finish" or "admin-pin/local-operation" or "admin-pin/verify" or "admin-pin/logout" or "admin-pin/software" or "admin-pin/peripheral-report" or "recording/play" or "desktop/result" or "desktop/archive/upload" or "desktop/archive/read" or "transfer/list" or "transfer/offer" or "transfer/accept" or "transfer/cancel" or "transfer/upload" or "transfer/read" or "transfer/receipt" || ResultPath(r.Path)||GamePermitPath(r.Path)|| InvitationPath(r.Path)||ChatPath(r.Path)),
        _=>false});
    static bool GamePermitPath(string path)=>path.Split('/') is ["jobs",var job,"game-update-permit"]&&Guid.TryParseExact(job,"N",out _);
    static bool ChatPath(string path){var parts=path.Split('/');return parts.Length==3&&parts[0]=="game-rooms"&&parts[1]=="chat"&&Guid.TryParseExact(parts[2],"N",out _);}
    static bool InvitationPath(string path){var parts=path.Split('/');return parts.Length==3&&parts[0]=="game-rooms"&&parts[1]=="invitations"&&Guid.TryParseExact(parts[2],"N",out _);}
    static bool ResultPath(string path){var parts=path.Split('/');return parts.Length==3&&parts[0]=="jobs"&&Guid.TryParseExact(parts[1],"N",out _)&&parts[2]=="result";}
    /// <summary>Записывает ограниченный по размеру кадр с поддержкой отмены.</summary>
    /// <typeparam name="T">Тип передаваемого сообщения.</typeparam>
    /// <param name="stream">Открытый поток IPC, принадлежащий вызывающему коду.</param>
    /// <param name="value">Сообщение для JSON-сериализации.</param>
    /// <param name="ct">Токен отмены записи.</param>
    /// <returns>Задача завершения записи и сброса кадра.</returns>
    /// <exception cref="InvalidDataException">Размер кадра превышает предел.</exception>
    /// <exception cref="OperationCanceledException">Запись отменена.</exception>
    public static async Task Write<T>(Stream stream,T value,CancellationToken ct){var bytes=JsonSerializer.SerializeToUtf8Bytes(value,Wire);if(bytes.Length>Limit<T>())throw new InvalidDataException("Local IPC frame too large");var size=new byte[4];BinaryPrimitives.WriteInt32LittleEndian(size,bytes.Length);await stream.WriteAsync(size,ct);await stream.WriteAsync(bytes,ct);await stream.FlushAsync(ct);}
    /// <summary>Читает полный кадр; отвергает недопустимую длину, JSON null и повреждённый JSON.</summary>
    /// <typeparam name="T">Ожидаемый тип сообщения.</typeparam>
    /// <param name="stream">Открытый поток с одним кадром.</param>
    /// <param name="ct">Токен отмены чтения.</param>
    /// <returns>Десериализованное сообщение; его прикладные права проверяются отдельно.</returns>
    /// <exception cref="InvalidDataException">Некорректная длина, JSON null или повреждённый JSON.</exception>
    /// <exception cref="EndOfStreamException">Кадр оборван до получения всех байтов.</exception>
    /// <exception cref="OperationCanceledException">Чтение отменено.</exception>
    public static async Task<T> Read<T>(Stream stream,CancellationToken ct){var size=new byte[4];await stream.ReadExactlyAsync(size,ct);var n=BinaryPrimitives.ReadInt32LittleEndian(size);if(n<=0||n>Limit<T>())throw new InvalidDataException("Invalid local IPC frame");var bytes=new byte[n];await stream.ReadExactlyAsync(bytes,ct);try{return JsonSerializer.Deserialize<T>(bytes)??throw new InvalidDataException("Invalid local IPC message");}catch(JsonException){throw new InvalidDataException("Invalid local IPC JSON");}}

    /// <summary>Проверяет отказ на повреждённых кадрах и маршрутах без подключения к реальной службе.</summary>
    public static async Task SelfTestAsync(){
        var warmup=new LocalAgentRequest(Guid.NewGuid().ToString("N"),new string('a',64),"POST",GuestWarmupPath,JsonSerializer.Serialize(new GuestWarmupRequest(Guid.NewGuid().ToString("N")),new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        if(!Valid(warmup)||Valid(warmup with{Method="GET"})||Valid(warmup with{Body="{}"})||!Valid(warmup with{GuestToken=new string('b',64)})||Valid(warmup with{GuestToken="bad"})||Valid(warmup with{WorkerAvailable=false})||Valid(warmup with{AppsSupported=true})||Valid(warmup with{Body="{\"attempt\":\"bad\"}"}))throw new InvalidDataException("Guest warmup IPC scope");

        var id=Guid.NewGuid().ToString("N");var token=new string('A',64);
        var good=new LocalAgentRequest(id,token,"GET","software",null);
        var internet=good with{Path=GuestInternetPath,Method="POST",Body="""{"target":"zapret"}"""};
        if(!Valid(internet)||!Valid(internet with{Body="""{"target":"zapret-warp"}"""})||
           !Valid(internet with{Body=JsonSerializer.Serialize(new{jobId=id})})||
           Valid(internet with{GuestToken=token})||Valid(internet with{Method="GET"})||
           Valid(internet with{AppsSupported=true})||Valid(internet with{WorkerAvailable=true})||
           Valid(internet with{Body="""{"target":"warp"}"""})||Valid(internet with{Body="""{"target":"langame-vpn"}"""})||
           Valid(internet with{Body="""{"target":"zapret","station":"other"}"""})||
           Valid(internet with{Body="""{"target":"zapret","target":"zapret-warp"}"""})||
           Valid(internet with{Body=JsonSerializer.Serialize(new{jobId=id,target="zapret"})}))
            throw new InvalidDataException("Console network IPC scope");
        var issue=new WorkerStartReport(Guid.NewGuid().ToString("N"),21);
        var worker=good with{Method="POST",Path="heartbeat",Body="{}",WorkerAvailable=true,WorkerStart=issue};
        if(!Valid(worker)||Valid(worker with{WorkerStart=issue with{Id="invalid"}})||Valid(worker with{WorkerStart=issue with{ExitCode=2}})||
           Valid(worker with{WorkerAvailable=false})||Valid(worker with{WorkerDeclined=issue.Id})||Valid(worker with{Path="events"})||
           Valid(good with{WorkerStart=issue,WorkerAvailable=true}))
            throw new InvalidOperationException("Worker startup IPC scope");
        using var workerFrame=new MemoryStream();await Write(workerFrame,worker,CancellationToken.None);workerFrame.Position=0;
        if(await Read<LocalAgentRequest>(workerFrame,CancellationToken.None)!=worker)throw new InvalidOperationException("Worker startup IPC roundtrip");
        var warm=new GameProgress(GameStage.Preparing,133,15_200_000_000,3_000_000_000);
        var report=new GameProgressReport(Guid.NewGuid().ToString("N"),warm);
        var update=good with{Method="POST",Path="heartbeat",Body="{}",WorkerAvailable=false,GameStatus=report};
        if(!Valid(update)||Valid(good with{GameStatus=report})||Valid(update with{Path="events"})||
           Valid(update with{WorkerAvailable=null})||Valid(update with{AppResult=new(report.Id,"game-first")})||
           Valid(update with{GameStatus=report with{Id="invalid"}})||Valid(update with{GameStatus=report with{Value=null!}})||
           Valid(update with{GameStatus=report with{Cached=true}})||OpenRgbMachine.IsSwitch(new("","","RGB","msi",null,GameStatus:report))||
           new GameProgress(GameStage.Launching).Format(true)!="VODKA · GTA 6 · Расширенный запуск"||
           warm.Format()!="VODKA · Подготовка шейдеров · 02:13 · прочитано 15,2 ГБ"||
           new GameProgress(GameStage.Preparing,3600).Format()!="VODKA · Подготовка шейдеров · 60:00")
            throw new InvalidOperationException("Game progress IPC scope or formatting");
        foreach(var invalid in new[]{warm with{Stage=(GameStage)99},warm with{Seconds=-1},warm with{Seconds=3601},
            warm with{ReadBytes=-1},warm with{ReadBytes=long.MaxValue},warm with{WrittenBytes=-1},
            warm with{WrittenBytes=long.MaxValue},warm with{Stage=GameStage.Launching}})
            if(Valid(update with{GameStatus=report with{Value=invalid}}))throw new InvalidOperationException("Invalid game counters accepted");
        using var gameFrame=new MemoryStream();await Write(gameFrame,update,CancellationToken.None);gameFrame.Position=0;
        if(await Read<LocalAgentRequest>(gameFrame,CancellationToken.None)!=update)throw new InvalidOperationException("Game progress IPC roundtrip");
        var withText="""{"Stage":2,"Seconds":3,"Text":"untrusted"}"""u8.ToArray();
        using(var unexpected=Frame(withText.Length,withText)){
            try{await Read<GameProgress>(unexpected,CancellationToken.None);throw new InvalidOperationException("Free-form game status accepted");}
            catch(InvalidDataException){}
        }
        var play=good with{Path="recording/play",Method="POST",Body="{}"};
        if(!Valid(play)||Valid(play with{Method="GET",Body=null})||Valid(play with{GuestToken=token})||
           Valid(play with{Path="recording"})||Valid(play with{Path="recording/../admin"}))
            throw new InvalidOperationException("Unexpected recording IPC scope");
        if(!Valid(good)||Valid(null)||Valid(good with{Method="POST",Path=null!,Body="{}"})||Valid(good with{Path="../admin/agents"})||Valid(good with{Token=null!})||Valid(good with{Method="LOCAL"}))throw new InvalidOperationException("IPC request validation failed");
        if(!Valid(good with{Method="POST",Path="gaming-profile/issue",Body="{}"})||!Valid(good with{Method="POST",Path="gaming-profile/redeem",Body="{}"})||Valid(good with{Path="gaming-profile/redeem"}))throw new InvalidOperationException("Gaming profile IPC request validation failed");
        var scoped=good with{Path="guest-friends",GuestToken=token};
        foreach(var endpoint in new[]{"guest-club","guest-faceit","guest-network"}){
            if(!RequiresGuestSession(endpoint)||!Valid(scoped with{Path=endpoint,Method="POST",Body="{}"})||
                Valid(scoped with{Path=endpoint})!=(endpoint=="guest-club"))throw new InvalidOperationException("Guest club IPC scope");
        }
        if(!Valid(scoped)||Valid(scoped with{GuestToken="invalid"})||Valid(good with{GuestToken=token})||
           !RequiresGuestSession("game-rooms/lobby")||RequiresGuestSession("guest-account/renew")||RequiresGuestSession("heartbeat"))
            throw new InvalidOperationException("Guest IPC scope");
        using var scopedFrame=new MemoryStream();await Write(scopedFrame,scoped,CancellationToken.None);scopedFrame.Position=0;
        if(await Read<LocalAgentRequest>(scopedFrame,CancellationToken.None)!=scoped)throw new InvalidOperationException("Guest IPC token roundtrip");
        var pin=new string('B',64);
        if(RecoveredOrigin("https://old.example/",pin,"https://new.example:5275/")?.Host!="new.example"||
            RecoveredOrigin("https://old.example/",null,"https://new.example/")!=null||
            RecoveredOrigin("https://old.example/",pin,"http://new.example/")!=null||
            RecoveredOrigin("https://old.example/",pin,"https://new.example/path")!=null||
            RecoveredOrigin("https://old.example/",pin,"https://old.example/")!=null)
            throw new InvalidOperationException("IPC recovery origin validation failed");
        using var originFrame=new MemoryStream();
        var originReply=new LocalAgentReply(200,"{}","https://new.example/");
        await Write(originFrame,originReply,CancellationToken.None);originFrame.Position=0;
        if(await Read<LocalAgentReply>(originFrame,CancellationToken.None)!=originReply)
            throw new InvalidOperationException("IPC recovery origin roundtrip failed");
        using var roundtrip=new MemoryStream();await Write(roundtrip,good,CancellationToken.None);roundtrip.Position=0;
        if(await Read<LocalAgentRequest>(roundtrip,CancellationToken.None)!=good)throw new InvalidOperationException("IPC roundtrip failed");
        static MemoryStream Frame(int length,byte[] payload){var header=new byte[4];BinaryPrimitives.WriteInt32LittleEndian(header,length);var stream=new MemoryStream();stream.Write(header);stream.Write(payload);stream.Position=0;return stream;}
        foreach(var frame in new[]{Frame(0,[]),Frame(-1,[]),Frame(DesktopFrame+1,[]),Frame(1,[(byte)'{']),Frame(4,"null"u8.ToArray())}){using(frame){try{await Read<LocalAgentRequest>(frame,CancellationToken.None);throw new InvalidOperationException("Invalid IPC frame accepted");}catch(InvalidDataException){}}}
        using var truncated=Frame(8,[1,2]);try{await Read<LocalAgentRequest>(truncated,CancellationToken.None);throw new InvalidOperationException("Truncated IPC frame accepted");}catch(EndOfStreamException){}
    }
}

/// <summary>Запрос локального обслуживающего задания; вид проверяется отдельно.</summary>
/// <param name="Kind">Фиксированный идентификатор операции.</param>
/// <param name="RequestId">Идентификатор запроса для сопоставления с локальным подтверждением.</param>
public record LocalJobRequest(string Kind,string? RequestId=null);
/// <summary>Подтверждение локальной операции с идентификаторами запроса и административного сеанса.</summary>
public record LocalApproval(string Kind,string RequestId,string Session);
