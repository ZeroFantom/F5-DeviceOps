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
    readonly Func<SwitcherProfile?> readProfile;
    readonly Action<SwitcherProfile>? writeProfile;
    readonly SemaphoreSlim batchGate=new(1,1);
    readonly Dictionary<string,long> lastAttempt=new(StringComparer.OrdinalIgnoreCase);
    public record Request(string RequestId,string[] AgentIds,bool Confirm);
    public record Configuration(string Token,bool Confirm){public override string ToString()=>"VPN token configuration";}
    public record Result(string Id,string Status,string? JobId,string Detail);
    public LangameVpnSwitch(string dataDir,IDataProtectionProvider protection):this(()=>LoadProfile(dataDir,protection),new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false},profile=>SaveProfile(dataDir,protection,profile)){}
    internal LangameVpnSwitch(Func<SwitcherProfile?> readProfile,HttpMessageHandler handler,Action<SwitcherProfile>? writeProfile=null){this.readProfile=readProfile;this.writeProfile=writeProfile;http=new(handler){Timeout=TimeSpan.FromSeconds(10)};}
    internal LangameVpnSwitch(Func<string?> readToken,HttpMessageHandler handler,Action<string>? writeToken=null):this(()=>Legacy(readToken()),handler,writeToken==null?null:profile=>writeToken(profile.Token)){}
    public void Dispose(){http.Dispose();batchGate.Dispose();}
    internal static bool ValidToken(string? token)=>token is {Length:>=16 and <=512} && TokenPattern.IsMatch(token);
    internal static string? Target(string? name){var canonical=name?.ToUpperInvariant();return canonical!=null&&TargetPattern.IsMatch(canonical)?canonical:null;}
    internal static bool Valid(Request? req)=>req is {Confirm:true,AgentIds:{Length:>=1 and <=MaxTargets}}&&Guid.TryParseExact(req.RequestId,"N",out _)&&req.AgentIds.All(id=>Guid.TryParseExact(id,"N",out _))&&req.AgentIds.Distinct(StringComparer.OrdinalIgnoreCase).Count()==req.AgentIds.Length;
    static string SecretPath(string dataDir)=>Path.Combine(dataDir,"langame-vpn-token.json");
    static void CheckOrdinary(string path){if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Недопустимый путь настройки VPN.");}
    static SwitcherProfile? LoadProfile(string dataDir,IDataProtectionProvider protection){
        try{
            var path=SecretPath(dataDir);if(!File.Exists(path))return null;
            CheckOrdinary(dataDir);CheckOrdinary(path);
            if(new FileInfo(path).Length>32768)return null;
            var encrypted=InstallerProtocol.Read<string>(path);
            var plain=protection.CreateProtector(Purpose).Unprotect(encrypted);
            // Old manual-only installation remains readable.
            if(ValidToken(plain))return Legacy(plain);
            var profile=JsonSerializer.Deserialize<SwitcherProfile>(plain);
            return ValidProfile(profile)?profile:null;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or JsonException or InvalidDataException){return null;}
    }
    static string? LoadToken(string dataDir,IDataProtectionProvider protection)=>LoadProfile(dataDir,protection)?.Token;
    internal static void SaveToken(string dataDir,IDataProtectionProvider protection,string token)=>SaveProfile(dataDir,protection,Legacy(token)??throw new InvalidDataException("Недопустимый формат ключа VPN."));
    static void SaveProfile(string dataDir,IDataProtectionProvider protection,SwitcherProfile profile){
        if(!ValidProfile(profile))throw new InvalidDataException("Недопустимая настройка VPN.");
        CheckOrdinary(dataDir);var path=SecretPath(dataDir);if(File.Exists(path))CheckOrdinary(path);
        InstallerProtocol.Write(path,protection.CreateProtector(Purpose).Protect(JsonSerializer.Serialize(profile)));
    }
    internal async Task<IResult> Configure(Configuration req,CancellationToken cancel){
        if(!req.Confirm||!ValidToken(req.Token)||writeProfile==null)return Results.BadRequest(new{error="Введите корректный ключ и подтвердите сохранение."});
        if(!await batchGate.WaitAsync(0,cancel))return Results.Conflict(new{error="Дождитесь окончания отправки VPN-команды."});
        try{
            var profile=readProfile() is {} previous?previous with{Token=req.Token}:Legacy(req.Token)!;
            writeProfile(profile);
            if(!SameProfile(readProfile(),profile))return Results.StatusCode(500);
            return Results.Ok(Status(true));
        }catch(Exception){return Results.StatusCode(500);}
        finally{batchGate.Release();}
    }
    internal bool Configured()=>ValidProfile(readProfile());
    internal Task<Result> Send(string id,string target,string token,CancellationToken cancel)=>Send(id,target,Legacy(token),cancel);
    static async Task<bool> ResponseAcceptable(HttpResponseMessage response,CancellationToken cancel){
        // No raw response data is sent to clients or persisted. An explicit error,
        // unexpected body or oversized/aborted body is ambiguous, not success.
        const int max=16*1024;
        if(response.Content.Headers.ContentLength>max)return false;
        using var stream=await response.Content.ReadAsStreamAsync(cancel);
        using var body=new MemoryStream();
        var buffer=new byte[4096];
        while(true){
            int n=await stream.ReadAsync(buffer.AsMemory(),cancel);
            if(n==0)break;
            if(body.Length+n>max)return false;
            body.Write(buffer,0,n);
        }
        var bytes=body.ToArray();
        if(bytes.Length==0)return true;
        var trimmed=System.Text.Encoding.UTF8.GetString(bytes).Trim();
        if(trimmed.Length==0||trimmed.Equals("ok",StringComparison.OrdinalIgnoreCase)||trimmed.Equals("success",StringComparison.OrdinalIgnoreCase))return true;
        try{
            using var json=JsonDocument.Parse(bytes);
            var root=json.RootElement;
            if(root.ValueKind is JsonValueKind.False or JsonValueKind.Null)return false;
            if(root.ValueKind==JsonValueKind.Object){
                foreach(var field in root.EnumerateObject()){
                    var key=field.Name.ToLowerInvariant();var value=field.Value;
                    if((key is "ok" or "success")&&value.ValueKind==JsonValueKind.False)return false;
                    if(key=="error"&&value.ValueKind is not (JsonValueKind.Null or JsonValueKind.False)&&
                       !(value.ValueKind==JsonValueKind.String&&string.IsNullOrWhiteSpace(value.GetString())))return false;
                    if(key=="status"&&value.ValueKind==JsonValueKind.String&&value.GetString()?.ToLowerInvariant() is "error" or "failed" or "failure" or "denied")return false;
                }
            }
            return root.ValueKind is JsonValueKind.Object or JsonValueKind.Array or JsonValueKind.True;
        }catch(JsonException){return false;}
    }
    internal async Task<Result> Send(string id,string target,SwitcherProfile? profile,CancellationToken cancel){
        if(!ValidProfile(profile)||Match(profile!,target)?.Name!=target)return new(id,"not-ready",null,"Некорректная станция или настройка VPN.");
        using var request=new HttpRequestMessage(HttpMethod.Post,Destination){Content=JsonContent.Create(new Dictionary<string,object>{{"text","VPN"+target},{profile!.MediaField,new[]{""}}})};
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",profile.Token);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try{
            using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
            int code=(int)response.StatusCode;
            if(response.IsSuccessStatusCode){
                if(!await ResponseAcceptable(response,timeout.Token))return new(id,"uncertain",null,$"API LANChat вернул HTTP {code}, но содержимое ответа не подтверждает принятие команды. Не повторяйте до проверки VPN.");
                return new(id,"sent",null,"API LANChat вернул успешный HTTP-ответ. Фактическое состояние VPN не подтверждено.");
            }
            if(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)return new(id,"declined",null,$"API LANChat отклонил ключ или доступ (HTTP {code}). Проверьте локальную настройку.");
            if(response.StatusCode==HttpStatusCode.TooManyRequests)return new(id,"busy",null,"API LANChat ограничил частоту (HTTP 429). Не повторяйте автоматически; проверьте состояние VPN.");
            if(response.StatusCode==HttpStatusCode.RequestTimeout||code>=500)return new(id,"uncertain",null,$"API LANChat вернул HTTP {code}. Не повторяйте переключение до проверки VPN.");
            if(code>=300&&code<400)return new(id,"declined",null,$"API LANChat вернул перенаправление (HTTP {code}); оно заблокировано.");
            return new(id,"declined",null,$"API LANChat отклонил запрос (HTTP {code}). Проверьте настройку и состояние VPN перед повтором.");
        }catch(Exception e) when(e is HttpRequestException or OperationCanceledException or IOException){
            return new(id,"uncertain",null,"Ответ API не получен или истекло время ожидания. Не повторяйте переключение до проверки VPN.");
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
                "uncertain" or "busy" or "declined"=>row.Detail+" При необходимости обратитесь к администратору.",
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
        if(!await batchGate.WaitAsync(0,cancel))return Results.Conflict(new{error="Переключение VPN уже выполняется."});
        try{
            var profile=readProfile();
            if(!ValidProfile(profile))return Results.Conflict(new{error="Настройте переключатель VPN в Администрировании."});
            if(guestActive!=null&&(!guestActive()||req.AgentIds.Length!=1))return Results.StatusCode(403);
            if(!operations.Start(req.RequestId,"langame-vpn-toggle"))return Results.Conflict(new{error="Этот запрос уже обработан или выполняется. Проверьте состояние VPN перед повтором."});
            var results=new List<Result>();
            try{
                foreach(var id in req.AgentIds){
                    if(cancel.IsCancellationRequested){results.Add(new(id,"skipped",null,"Запрос прерван до отправки."));continue;}
                    var stations=store.Views();var pc=stations.FirstOrDefault(x=>x.Id.Equals(id,StringComparison.OrdinalIgnoreCase));
                    if(pc==null){results.Add(new(id,"not-found",null,"ПК не зарегистрирован."));continue;}
                    if(Match(profile!,pc.Name) is not {} target||stations.Count(x=>string.Equals(x.Name,pc.Name,StringComparison.OrdinalIgnoreCase))!=1){results.Add(new(id,"declined",null,"Имя ПК не входит в список переключателя или неоднозначно."));continue;}
                    var name=target.Name;
                    if(guestActive!=null&&(!GuestTarget(target)||pc.ServerHost||!pc.Online||!guestActive())){
                        results.Add(new(id,"declined",null,"Гостевая станция недоступна."));continue;
                    }
                    if(store.PcBusy(pc.Id)){results.Add(new(id,"busy",null,"ПК выполняет другое задание."));continue;}
                    var now=Environment.TickCount64;
                    if(lastAttempt.TryGetValue(name,out var previous)&&now-previous<15000){results.Add(new(id,"busy",null,"Недавнее переключение. Сначала проверьте состояние VPN."));continue;}
                    // A logged-out/revoked guest cannot start an external send after validation.
                    if(!store.UniqueStation(id,pc.Name)||guestActive!=null&&!guestActive()){
                        results.Add(new(id,"declined",null,"Регистрация станции или доступ изменились."));continue;
                    }
                    lastAttempt[name]=now;
                    var result=await Send(id,name,profile,cancel);results.Add(result);
                    try{events.Audit($"langame-vpn-toggle pc={pc.Id} result={result.Status} actor={actor}");}catch{ /* do not resend when audit persistence fails */ }
                    if(!cancel.IsCancellationRequested)await Task.Delay(350,CancellationToken.None);
                }
                return Results.Ok(results);
            }finally{operations.End(req.RequestId,results.Count==req.AgentIds.Length&&results.All(r=>r.Status=="sent"));}
        }finally{batchGate.Release();}
    }
}
