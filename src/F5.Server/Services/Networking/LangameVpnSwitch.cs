using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using F5.Shared;

// The original switcher sends one non-idempotent message. The receiving bot's
// success and VPN state are not part of this API; never retry or invent ON/OFF.
internal sealed partial class LangameVpnSwitch : IDisposable {
    static readonly Uri Destination=new("https://msgtp.langame.ru/api/channels/send");
    const string Purpose="F5.DeviceOps.LangameVpnSwitch.v1";
    static readonly Regex TokenPattern=new(@"\A[A-Za-z0-9._~+/-]+={0,4}\z",RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    static readonly Regex TargetPattern=new(@"\A(?:PC(?:0[1-9]|[1-4][0-9]|50)|ADMINPC)\z",RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    readonly HttpClient http;
    readonly Func<string?> readToken;
    readonly Action<string>? writeToken;
    readonly SemaphoreSlim batchGate=new(1,1);
    readonly Dictionary<string,long> lastAttempt=new(StringComparer.Ordinal);
    public record Request(string RequestId,string[] AgentIds,bool Confirm);
    public record Configuration(string Token,bool Confirm);
    public record Result(string Id,string Status,string? JobId,string Detail);
    public LangameVpnSwitch(string dataDir,IDataProtectionProvider protection):this(()=>LoadToken(dataDir,protection),new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false},token=>SaveToken(dataDir,protection,token)){}
    internal LangameVpnSwitch(Func<string?> readToken,HttpMessageHandler handler,Action<string>? writeToken=null){this.readToken=readToken;this.writeToken=writeToken;http=new(handler){Timeout=TimeSpan.FromSeconds(10)};}
    public void Dispose(){http.Dispose();batchGate.Dispose();}
    internal static bool ValidToken(string? token)=>token is {Length:>=16 and <=512} && TokenPattern.IsMatch(token);
    internal static string? Target(string? name){var canonical=name?.ToUpperInvariant();return canonical!=null&&TargetPattern.IsMatch(canonical)?canonical:null;}
    internal static bool Valid(Request? req)=>req is {Confirm:true,AgentIds:{Length:>=1 and <=51}}&&Guid.TryParseExact(req.RequestId,"N",out _)&&req.AgentIds.All(id=>Guid.TryParseExact(id,"N",out _))&&req.AgentIds.Distinct(StringComparer.OrdinalIgnoreCase).Count()==req.AgentIds.Length;
    static string SecretPath(string dataDir)=>Path.Combine(dataDir,"langame-vpn-token.json");
    static void CheckOrdinary(string path){if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Недопустимый путь настройки VPN.");}
    static string? LoadToken(string dataDir,IDataProtectionProvider protection){
        try{
            var path=SecretPath(dataDir);if(!File.Exists(path))return null;
            CheckOrdinary(dataDir);CheckOrdinary(path);
            if(new FileInfo(path).Length>4096)return null;
            var encrypted=InstallerProtocol.Read<string>(path);
            var plain=protection.CreateProtector(Purpose).Unprotect(encrypted);
            return ValidToken(plain)?plain:null;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or JsonException or InvalidDataException){return null;}
    }
    internal static void SaveToken(string dataDir,IDataProtectionProvider protection,string token){
        if(!ValidToken(token))throw new InvalidDataException("Недопустимый формат ключа VPN.");
        CheckOrdinary(dataDir);var path=SecretPath(dataDir);if(File.Exists(path))CheckOrdinary(path);
        InstallerProtocol.Write(path,protection.CreateProtector(Purpose).Protect(token));
    }
    internal async Task<IResult> Configure(Configuration req,CancellationToken cancel){
        if(!req.Confirm||!ValidToken(req.Token)||writeToken==null)return Results.BadRequest(new{error="Введите корректный ключ и подтвердите сохранение."});
        if(!await batchGate.WaitAsync(0,cancel))return Results.Conflict(new{error="Дождитесь окончания отправки VPN-команды."});
        try{
            writeToken(req.Token);
            if(readToken()!=req.Token)return Results.StatusCode(500);
            return Results.Ok(new{configured=true,canChange=true});
        }catch(Exception){return Results.StatusCode(500);} // never echo credentials or storage paths
        finally{batchGate.Release();}
    }
    internal bool Configured()=>ValidToken(readToken());
    internal async Task<Result> Send(string id,string target,string token,CancellationToken cancel){
        if(Target(target)!=target||!ValidToken(token))return new(id,"not-ready",null,"Некорректная станция или настройка VPN.");
        using var request=new HttpRequestMessage(HttpMethod.Post,Destination){Content=JsonContent.Create(new{text="VPN"+target,mediaIds=new[]{""}})};
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
        try{
            using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancel);
            if(response.IsSuccessStatusCode)return new(id,"sent",null,"API LANChat вернул успешный HTTP-ответ. Фактическое состояние VPN не подтверждено.");
            if(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)return new(id,"declined",null,"API отклонил ключ или доступ. Проверьте локальную настройку.");
            if((int)response.StatusCode>=500)return new(id,"uncertain",null,"Сервер API вернул ошибку. Не повторяйте переключение до проверки VPN.");
            return new(id,"declined",null,"API не подтвердил отправку. Проверьте состояние VPN перед повтором.");
        }catch(Exception e) when(e is HttpRequestException or OperationCanceledException or IOException){
            return new(id,"uncertain",null,"Ответ API не получен. Не повторяйте переключение до проверки VPN.");
        }
    }
    internal static bool ValidGuest(GuestConnectionRequest request)=>request.Target=="langame-vpn"&&request.JobId==null&&request.Confirm&&Guid.TryParseExact(request.RequestId,"N",out _);
    // The guest supplies no station name or recipient. Both authorization and the
    // current station binding are checked immediately before the single send.
    internal async Task<IResult> ToggleGuest(string id,GuestConnectionRequest request,Store store,OperationTracker operations,EventStore events,Func<bool> active,CancellationToken cancel){
        if(!ValidGuest(request))return Results.BadRequest();
        if(!active())return Results.StatusCode(403);
        var outcome=await Toggle(new(request.RequestId!,[id],true),store,operations,events,"guest-profile",cancel,active);
        if(outcome is IValueHttpResult {Value:List<Result> rows}&&rows.Count==1){
            var row=rows[0];var message=row.Status switch{
                "sent"=>"Команда VPN передана. Проверьте подключение: состояние VPN не подтверждено.",
                "uncertain"=>"Ответ VPN не получен или не подтверждён. Не повторяйте переключение до проверки подключения.",
                _=>"VPN не переключён или отправка не подтверждена. Проверьте подключение и обратитесь к администратору."
            };
            return Results.Ok(new GuestConnectionStatus(request.RequestId!,row.Status,message));
        }
        // Never expose administrative settings, token errors or other stations to the guest.
        return Results.StatusCode((outcome as IStatusCodeHttpResult)?.StatusCode??409);
    }
    /// <summary>Однократная отправка для зарегистрированных уникальных имён; журнал не является очередью повторов.</summary>
    internal async Task<IResult> Toggle(Request req,Store store,OperationTracker operations,EventStore events,string actor,CancellationToken cancel,Func<bool>? guestActive=null){
        if(!Valid(req))return Results.BadRequest(new{error="Подтвердите переключение и выберите уникальные станции."});
        var token=readToken();if(!ValidToken(token))return Results.Conflict(new{error="Настройте ключ переключателя VPN локально на сервере."});
        if(!await batchGate.WaitAsync(0,cancel))return Results.Conflict(new{error="Переключение VPN уже выполняется."});
        try{
            if(guestActive!=null&&(!guestActive()||req.AgentIds.Length!=1))return Results.StatusCode(403);
            if(!operations.Start(req.RequestId,"langame-vpn-toggle"))return Results.Conflict(new{error="Этот запрос уже обработан или выполняется. Проверьте состояние VPN перед повтором."});
            var results=new List<Result>();
            try{
                foreach(var id in req.AgentIds){
                    if(cancel.IsCancellationRequested){results.Add(new(id,"skipped",null,"Запрос прерван до отправки."));continue;}
                    var stations=store.Views();var pc=stations.FirstOrDefault(x=>x.Id.Equals(id,StringComparison.OrdinalIgnoreCase));
                    if(pc==null){results.Add(new(id,"not-found",null,"ПК не зарегистрирован."));continue;}
                    if(Target(pc.Name) is not {} name||stations.Count(x=>Target(x.Name)==name)!=1){results.Add(new(id,"declined",null,"Имя ПК не входит в список переключателя или неоднозначно."));continue;}
                    if(guestActive!=null&&(name=="ADMINPC"||pc.ServerHost||!pc.Online||!guestActive())){
                        results.Add(new(id,"declined",null,"Гостевая станция недоступна."));continue;
                    }
                    if(store.PcBusy(pc.Id)){results.Add(new(id,"busy",null,"ПК выполняет другое задание."));continue;}
                    var now=Environment.TickCount64;
                    if(lastAttempt.TryGetValue(name,out var previous)&&now-previous<15000){results.Add(new(id,"busy",null,"Недавнее переключение. Сначала проверьте состояние VPN."));continue;}
                    // A logged-out/revoked guest cannot start an external send after validation.
                    if(guestActive!=null&&(!guestActive()||!store.UniqueStation(id,pc.Name))){
                        results.Add(new(id,"declined",null,"Гостевой доступ изменился."));continue;
                    }
                    lastAttempt[name]=now;
                    var result=await Send(id,name,token!,cancel);results.Add(result);
                    try{events.Audit($"langame-vpn-toggle pc={pc.Id} result={result.Status} actor={actor}");}catch{ /* do not resend when audit persistence fails */ }
                    if(!cancel.IsCancellationRequested)await Task.Delay(350,CancellationToken.None);
                }
                return Results.Ok(results);
            }finally{operations.End(req.RequestId,results.Count==req.AgentIds.Length&&results.All(r=>r.Status=="sent"));}
        }finally{batchGate.Release();}
    }
}
