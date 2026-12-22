using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

// A one-shot permission report. No LANGAME credential grants a local F5 session.
internal static class LangameAccess {
    internal sealed record Credentials(string Login,string Password);
    internal sealed record Route(string Method,string Path,string Name,bool Context,string[] Conditions);
    internal sealed record Report(string[] Roles,Route[] Routes);
    sealed class Denied(string message):Exception(message);
    static readonly HttpClient Client=new(new SocketsHttpHandler{
        AllowAutoRedirect=false,UseCookies=false,PooledConnectionLifetime=TimeSpan.FromMinutes(5)
    }){MaxResponseContentBufferSize=4*1024*1024};
    const string Origin="https://cc.f5center.com";
    internal static async Task<IResult> Check(HttpContext context,Credentials input){
        context.Response.Headers.CacheControl="no-store";
        if(!AdminSessions.SameOrigin(context))return Results.Unauthorized();
        if(string.IsNullOrWhiteSpace(input.Login)||input.Login.Length>256||string.IsNullOrEmpty(input.Password)||input.Password.Length>1024)
            return Results.BadRequest(new{error="Укажите логин и пароль LANGAME."});
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        limit.CancelAfter(TimeSpan.FromSeconds(25));
        try{return Results.Ok(await Read(Client,input,limit.Token));}
        catch(Denied e){return Results.Json(new{error=e.Message},statusCode:403);}
        catch(OperationCanceledException){return Results.Json(new{error="Время ожидания LANGAME истекло."},statusCode:504);}
        catch(Exception e) when(e is HttpRequestException or JsonException or FormatException or InvalidOperationException){
            return Results.Json(new{error="Проверьте доступность cc.f5center.com. Не удалось прочитать ответ LANGAME."},statusCode:502);
        }
    }
    static string? Text(JsonElement obj,string key)=>obj.ValueKind==JsonValueKind.Object&&obj.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
    static string[] Strings(JsonElement value){
        if(value.ValueKind==JsonValueKind.String)return [value.GetString()!];
        return value.ValueKind==JsonValueKind.Array?value.EnumerateArray().Where(x=>x.ValueKind==JsonValueKind.String).Select(x=>x.GetString()!).ToArray():[];
    }
    // Claims are display hints only. Access is read from the authenticated endpoint.
    static string[] Roles(string token){
        var parts=token.Split('.');
        if(parts.Length!=3)return [];
        try{
            using var doc=JsonDocument.Parse(WebEncoders.Base64UrlDecode(parts[1]));
            return doc.RootElement.EnumerateObject().Where(p=>p.Name is "role" or "roles")
                .SelectMany(p=>Strings(p.Value)).Where(x=>x.Length is >0 and <=100&&!x.Any(char.IsControl)).Distinct().Take(32).ToArray();
        }catch(Exception e) when(e is FormatException or JsonException or InvalidOperationException or ArgumentException){return [];}
    }
    static async Task<JsonElement> Item(HttpClient client,HttpRequestMessage request,CancellationToken ct){
        using var response=await client.SendAsync(request,ct);
        if(response.StatusCode==HttpStatusCode.TooManyRequests)throw new Denied("Достигнут лимит LANGAME. Повторите вход через минуту.");
        if(!response.IsSuccessStatusCode&&response.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.BadRequest))
            response.EnsureSuccessStatusCode();
        using var doc=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        var root=doc.RootElement;
        if(root.TryGetProperty("data",out var data)&&Text(data,"denial_reason")=="api_login_disabled")
            throw new Denied("Нет права «Получать токен для API». Войдите другой учётной записью LANGAME.");
        if(!root.TryGetProperty("error_code",out var code))throw new JsonException();
        if(code.GetInt32()==105)throw new Denied("Неверный логин или пароль LANGAME.");
        if(!response.IsSuccessStatusCode||code.GetInt32()!=0)
            throw new Denied($"LANGAME отклонил запрос (код {code.GetInt32()}). Проверьте права или войдите другой учётной записью.");
        if(!root.TryGetProperty("item",out var item)||item.ValueKind!=JsonValueKind.Object)throw new JsonException();
        return item.Clone();
    }
    static string Condition(JsonElement c){
        var parts=new List<string>();
        foreach(var key in new[]{"type","category","permission","resolver","codes"})
            if(c.ValueKind==JsonValueKind.Object&&c.TryGetProperty(key,out var v))parts.AddRange(Strings(v));
        return parts.Count==0?"Проверка условий LANGAME":string.Join(" · ",parts);
    }
    static async Task<Report> Read(HttpClient client,Credentials input,CancellationToken ct){
        using var login=new HttpRequestMessage(HttpMethod.Post,Origin+"/auth/admin/login/api"){
            Content=JsonContent.Create(new{login=input.Login.Trim(),password=input.Password})};
        var token=Text(await Item(client,login,ct),"token");
        if(string.IsNullOrWhiteSpace(token)||token.Length>32768||token.Any(char.IsControl))throw new JsonException();
        using var access=new HttpRequestMessage(HttpMethod.Get,Origin+"/auth/admin/access?full=1");
        access.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
        var item=await Item(client,access,ct);
        if(!item.TryGetProperty("routes",out var routes)||routes.ValueKind!=JsonValueKind.Array)throw new JsonException();
        var result=new List<Route>();
        foreach(var route in routes.EnumerateArray()){
            var path=route.ValueKind==JsonValueKind.String?route.GetString():Text(route,"path");
            if(string.IsNullOrWhiteSpace(path)||!path.StartsWith('/')||path.Contains('?')||path.Any(char.IsControl))continue;
            var detailed=route.ValueKind==JsonValueKind.Object;
            var methods=detailed&&route.TryGetProperty("methods",out var verbs)?Strings(verbs):[];
            var conditions=detailed&&route.TryGetProperty("conditions",out var checks)&&checks.ValueKind==JsonValueKind.Array?
                checks.EnumerateArray().Select(Condition).ToArray():[];
            var context=!detailed||!route.TryGetProperty("requires_context_check",out var required)||required.ValueKind!=JsonValueKind.False;
            foreach(var method in methods.DefaultIfEmpty("—").Distinct())
                result.Add(new(method.ToUpperInvariant(),path,Text(route,"route_name")??"",context,conditions));
        }
        return new(Roles(token),result.OrderBy(r=>r.Path).ThenBy(r=>r.Method).ToArray());
    }
    sealed class Fixture:HttpMessageHandler {
        internal bool Deny;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct){
            var payload=WebEncoders.Base64UrlEncode("{\"roles\":[\"ROLE_OPERATOR\"]}"u8.ToArray());
            var token="test."+payload+".test";
            object body;
            if(req.RequestUri!.AbsoluteUri==Origin+"/auth/admin/login/api"&&req.Method==HttpMethod.Post)
                body=Deny?new{error_code=5,data=new{denial_reason="api_login_disabled"}}:new{error_code=0,item=new{token,refresh_token="private"}};
            else if(req.RequestUri.AbsoluteUri==Origin+"/auth/admin/access?full=1"&&req.Method==HttpMethod.Get&&req.Headers.Authorization?.ToString()=="Bearer "+token)
                body=new{error_code=0,item=new{routes=new[]{new{path="/clients",methods=new[]{"GET","POST"},conditions=new[]{new{type="club"}},requires_context_check=true}}}};
            else throw new Exception("Unexpected LANGAME request");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=JsonContent.Create(body)});
        }
    }
    internal static async Task SelfTest(){
        var handler=new Fixture();
        using var client=new HttpClient(handler);
        var input=new Credentials("fixture","dummy");
        var report=await Read(client,input,default);
        if(report.Roles is not ["ROLE_OPERATOR"]||report.Routes is not [{Method:"GET",Conditions:["club"],Context:true},{Method:"POST"}]||
            JsonSerializer.Serialize(report).Contains("private"))throw new Exception("LANGAME report");
        handler.Deny=true;
        try{await Read(client,input,default);throw new Exception("LANGAME refusal expected");}
        catch(Denied e) when(e.Message.Contains("Получать токен")){}
        Console.WriteLine("PASS: LANGAME login, route conditions and API denial (offline)");
    }
}
