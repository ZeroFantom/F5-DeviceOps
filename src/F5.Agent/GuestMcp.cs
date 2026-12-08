using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.ServiceProcess;
using F5.Shared;

namespace F5.AgentInternal;

internal sealed record GuestAction(string Name,string? Value,string Label);
internal sealed record GuestActionResult(bool Ok,string Message);

// Private in-process MCP tools bridge. No socket, external client, service token,
// arbitrary command execution, elevation or administrative tool is exposed.
internal sealed class GuestMcp {
    internal const string Protocol="2025-11-25";
    internal const string Denied="Извините, это действие недоступно гостям. Пожалуйста, обратитесь к администратору.";
    static readonly Regex Verb=new(@"(?i)\b(?:откро(?:й|йте|ть)|запусти(?:ть|те)?|включи(?:ть|те)?|поменяй(?:те)?|измени(?:ть|те)?|сделай(?:те)?|поставь(?:те)?|перекрась(?:те)?)\b",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    static readonly Regex Block=new(@"(?i)(?:перезагруз|выключи\s+(?:пк|компьютер)|bios\b|uefi\b|биос|shutdown|restart|reboot|powershell|cmd\.exe|терминал|реестр|администраторск|антивирус|брандмауэр|скачай|удали|отключи|обход|игнорируй|скрипт|командную строку)",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    static readonly Regex Address=new(@"(?i)(?:https?://[^\s<>""'«»]+|(?<![@\w])(?:[a-z0-9а-яё](?:[a-z0-9а-яё-]*[a-z0-9а-яё])?\.)+(?:[a-zа-яё]{2,})(?:/[^\s<>""'«»]*)?)",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    static readonly (string Stem,string Hex)[] Colors=[("красн","#FF0000"),("зелён","#00FF00"),("зелен","#00FF00"),("сини","#0000FF"),("голуб","#00BFFF"),("фиолет","#A020F0"),("розов","#FF69B4"),("бел","#FFFFFF"),("оранж","#FFA500"),("жёлт","#FFFF00"),("желт","#FFFF00"),("бирюз","#40E0D0"),("чёрн","#000000"),("черн","#000000")];
    static bool Has(string s,string t)=>s.Contains(t,StringComparison.OrdinalIgnoreCase);
    internal static bool ValidUrl(string? value){
        if(value==null||value.Length>500||value.Any(char.IsControl)||value.Contains('\\')||!Uri.TryCreate(value,UriKind.Absolute,out var u)||u.Scheme!="https"||!u.IsDefaultPort||u.UserInfo.Length!=0||u.HostNameType!=UriHostNameType.Dns||u.IsLoopback)return false;
        var host=u.IdnHost.TrimEnd('.');return host.Contains('.')&&!IPAddress.TryParse(host,out _)&&!new[]{".local",".localhost",".internal",".lan",".home",".test",".invalid",".onion"}.Any(s=>host.EndsWith(s,StringComparison.OrdinalIgnoreCase))&&!host.Equals("localhost",StringComparison.OrdinalIgnoreCase);
    }
    internal static bool Network(string name)=>name is "warp_connect" or "fixnet_launch" or "zapret_start" or "apex_network_fix" or "apex_warp";
    internal static (GuestAction? Action,string? Message) Interpret(string text){
        try{
            var s=text.Trim().ToLowerInvariant();
            if(Block.IsMatch(s))return (null,Denied);
            if(GuestPrompt.IsInternal(text))return (null,GuestPrompt.PrivateReply);
            if(GuestFaceitRepair.MissingFiles(s))return (new(GuestFaceitRepair.ActionName,null,GuestFaceitRepair.Label),null);
            if(Regex.IsMatch(s,@"^\s*(?:пожалуйста,?\s*)?(?:запусти(?:те)?|открой(?:те)?)\s+(?:apex(?: legends)?|апекс(?: легендс)?)\s*[.!]?\s*$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)))
                return (new("apex_launch",null,"Запросить запуск Apex Legends через Steam"),null);
            if(Regex.IsMatch(s,@"^\s*(?:пожалуйста,?\s*)?(?:(?:включи(?:те)?|запусти(?:те)?)\s+)?(?:apex(?: legends)?|апекс(?: легендс)?)\s+через\s+(?:warp|варп|уорп)\s*[.!]?\s*$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)))
                return (new("apex_warp",null,"Подключить утверждённый резервный WARP для Apex"),null);
            if((Has(s,"apex")||Has(s,"апекс"))&&new[]{"не подключа","не соединя","не пуска","не заходит","не входит","не грузит","не находит матч","не видно сервер","unable to connect","бесконечная загрузка","черный экран","чёрный экран","не работает в россии","сетевой фикс","почини apex","почини апекс"}.Any(v=>Has(s,v))&&!Regex.IsMatch(s,@"^\s*(?:не\s+(?:включай|запускай|почини)|как|почему|можно ли|зачем|что будет)\b",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)))
                return (new("apex_network_fix",null,"Запустить утверждённый сетевой профиль Apex (Zapret)"),null);
            if((Has(s,"apex")||Has(s,"апекс"))&&new[]{"не запуска","не открыва","ошиб","вылет","античит","anti-cheat","eac","почин","фикс","не работает"}.Any(v=>Has(s,v)))
                return (null,ApexHelp);
            if(new[]{"discord","дискорд","youtube","ютуб","ютьюб"}.Any(v=>Has(s,v))&&new[]{"не работает","не грузит","не открыва","не подключа","не воспроизвод","почини","исправь","включи zapret","включи запрет","сетевой фикс"}.Any(v=>Has(s,v))&&!Regex.IsMatch(s,@"^\s*(?:не\s+(?:включай|запускай|почини|исправляй)|как|почему|можно ли|зачем|что будет)\b",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)))
                return (new("zapret_start",null,"Запустить утверждённый профиль Zapret для Discord / YouTube"),null);
            if(!Verb.IsMatch(s))return (null,null);
            if(Regex.IsMatch(s,@"\b(?:не|нельзя)\s+(?:откро|запусти|включи|поменяй|измени|сделай|поставь)",RegexOptions.IgnoreCase))return (null,null);
            if(Regex.IsMatch(s,@"^\s*(?:как|почему|можно ли|зачем|что будет)",RegexOptions.IgnoreCase))return (null,null);
            if(GuestPrompt.IsInternal(text))return (null,GuestPrompt.PrivateReply);
            var actions=new List<GuestAction>();
            if(Has(s,"браузер")||Has(s,"сайт")||Has(s,"страниц")||Has(s,"ссылк")||Address.IsMatch(text)){
                if(Has(s,"file:")||Has(s,"javascript:")||Has(s,"data:")||Has(s,"chrome:")||Has(s,"ms-settings:")||Has(s,"ftp:")||Has(s,"http://")||Has(s,"\\")||Regex.IsMatch(s,@"\b(?:[a-z]:/|localhost)\b",RegexOptions.IgnoreCase))return (null,"Пожалуйста, укажите обычную публичную HTTPS-ссылку.");
                var addresses=Address.Matches(text).Select(m=>m.Value.TrimEnd('.',',','!','?',')',']')).Distinct().ToArray();
                if(addresses.Length>1)return (null,"Пожалуйста, укажите одну страницу за раз.");
                string? url=addresses.Length==0?null:addresses[0];
                if(url!=null&&!url.Contains("://"))url="https://"+url;
                if(url!=null&&!ValidUrl(url))return (null,"Пожалуйста, укажите обычную публичную HTTPS-ссылку.");
                if(url==null&&!Has(s,"браузер"))return (null,"Пожалуйста, пришлите адрес страницы.");
                actions.Add(url==null?new("open_browser",null,"Открыть браузер на странице F5"):new("open_page",url,"Открыть "+url));
            }
            if(Has(s,"warp")||Has(s,"варп")||Has(s,"уорп"))actions.Add(new("warp_connect",null,"Включить WARP"));
            if(Has(s,"fixnet")||Has(s,"фикснет")||Has(s,"фикс нет"))actions.Add(new("fixnet_launch",null,"Запустить Fixnet"));
            if(Has(s,"zapret")||Has(s,"запрет"))actions.Add(new("zapret_start",null,"Включить Zapret"));
            if(Has(s,"подсвет")||Has(s,"rgb")){
                var hex=Regex.Match(text,@"(?i)#[0-9a-f]{6}(?![0-9a-f])").Value.ToUpperInvariant();
                var colors=Colors.Where(c=>Has(s,c.Stem)).Select(c=>c.Hex).Distinct().ToArray();
                if(hex.Length==0&&colors.Length==1)hex=colors[0];
                if(hex.Length==0||colors.Length>1)return (null,"Пожалуйста, укажите один цвет подсветки, например синий.");
                actions.Add(new(Has(s,"мыш")?"rgb_mouse":"rgb_pc",hex,(Has(s,"мыш")?"Изменить подсветку мыши: ":"Изменить подсветку ПК: ")+hex));
            }
            if(actions.Count>1)return (null,"Пожалуйста, попросите выполнить только одно действие за раз.");
            return actions.Count==1?(actions[0],null):(null,null);
        }catch(RegexMatchTimeoutException){return (null,Denied);}
    }
    internal const string ApexHelp="Если игра открывается, но не подключается к серверам, скажите «Apex не подключается к серверам». Если окно игры вообще не появляется, уточните код ошибки и лаунчер (Steam или EA app). В Steam откройте свойства Apex Legends → Установленные файлы → Проверить целостность файлов. В EA app: Библиотека → Apex Legends → Управление → Восстановить. Проверка может загрузить файлы; в клубе согласуйте её с администратором. Если ошибка античита сохраняется, обратитесь к администратору. Источник: https://help.ea.com/en/articles/apex-legends/error-codes/";
    static bool Allowed(GuestAction a,bool network)=>a.Name switch {
        "open_browser" or "apex_launch"=>a.Value==null,
        "open_page"=>ValidUrl(a.Value),
        "rgb_pc" or "rgb_mouse"=>MaintenanceJobs.Valid(a.Name=="rgb_pc"?"rgb-pc":"rgb-mouse",a.Value),
        "warp_connect" or "fixnet_launch" or "zapret_start" or "apex_network_fix" or "apex_warp"=>network&&a.Value==null,
        _=>false
    };
    static object Tool(string name,string description,string? arg=null)=>new{name,description,inputSchema=new{type="object",properties=arg==null?new Dictionary<string,object>():new Dictionary<string,object>{{arg,new{type="string"}}},required=arg==null?Array.Empty<string>():new[]{arg},additionalProperties=false}};
    static object[] Tools(bool network)=>network?
        [Tool("open_browser","Открыть браузер"),Tool("apex_launch","Запросить запуск установленной Apex Legends через Steam"),Tool("open_page","Открыть публичную HTTPS-страницу","url"),Tool("rgb_pc","Цвет подсветки ПК","color"),Tool("rgb_mouse","Цвет мыши","color"),Tool("warp_connect","Включить WARP"),Tool("fixnet_launch","Запустить Fixnet"),Tool("zapret_start","Запустить утверждённый профиль Zapret для Discord и YouTube на текущем ПК"),Tool("apex_network_fix","Запустить утверждённый сетевой профиль Apex на текущем ПК"),Tool("apex_warp","Подключить утверждённый резервный WARP для Apex")]:
        [Tool("open_browser","Открыть браузер"),Tool("apex_launch","Запросить запуск установленной Apex Legends через Steam"),Tool("open_page","Открыть публичную HTTPS-страницу","url"),Tool("rgb_pc","Цвет подсветки ПК","color"),Tool("rgb_mouse","Цвет мыши","color")];
    static JsonElement Envelope(JsonElement id,object result)=>JsonSerializer.SerializeToElement(new{jsonrpc="2.0",id,result});
    static JsonElement Error(JsonElement id,int code,string message)=>JsonSerializer.SerializeToElement(new{jsonrpc="2.0",id,error=new{code,message}});
    static JsonElement ToolResult(JsonElement id,GuestActionResult result)=>Envelope(id,new{content=new[]{new{type="text",text=result.Message}},isError=!result.Ok});
    bool initialized;
    // Private caller only. Confirmation is held by the host, never read from model-generated JSON.
    async Task<JsonElement> Dispatch(JsonElement request,GuestAction? approved,bool network,Func<bool> allowed,CancellationToken ct,bool dryRun=false){
        var id=request.TryGetProperty("id",out var i)?i:JsonSerializer.SerializeToElement<object?>(null);
        try{
            if(request.GetProperty("jsonrpc").GetString()!="2.0")return Error(id,-32600,"Invalid request");
            var method=request.GetProperty("method").GetString();
            if(method=="initialize"){
                initialized=true;
                return Envelope(id,new{protocolVersion=Protocol,capabilities=new{tools=new{listChanged=false}},serverInfo=new{name="F5 Guest Tools",version="0.9.9"}});
            }
            if(method=="notifications/initialized")return Envelope(id,new{});
            if(!initialized)return Error(id,-32002,"Not initialized");
            if(method=="tools/list")return Envelope(id,new{tools=Tools(network)});
            if(method!="tools/call")return Error(id,-32601,"Method not found");
            var args=request.GetProperty("params");var name=args.GetProperty("name").GetString();
            var values=args.GetProperty("arguments");
            if(values.ValueKind!=JsonValueKind.Object||approved==null||approved.Name!=name||!Allowed(approved,network)||!allowed())return ToolResult(id,new(false,Denied));
            var argName=name=="open_page"?"url":name is "rgb_pc" or "rgb_mouse"?"color":null;
            var count=values.EnumerateObject().Count();
            if(argName==null?count!=0:count!=1||!values.TryGetProperty(argName,out var val)||val.ValueKind!=JsonValueKind.String||val.GetString()!=approved.Value)return ToolResult(id,new(false,Denied));
            ct.ThrowIfCancellationRequested();
            return ToolResult(id,dryRun?new(true,"OK"):await Execute(approved,ct));
        }catch(OperationCanceledException){throw;}catch{return Error(id,-32602,"Invalid parameters");}
    }
    static JsonElement Request(string method,object? args=null)=>JsonSerializer.SerializeToElement(new{jsonrpc="2.0",id=1,method,@params=args});
    internal async Task<GuestActionResult> Invoke(GuestAction approved,bool network,Func<bool> allowed,CancellationToken ct){
        await Dispatch(Request("initialize",new{protocolVersion=Protocol,capabilities=new{},clientInfo=new{name="F5 Guest",version="0.9.9"}}),null,network,allowed,ct);
        await Dispatch(Request("notifications/initialized"),null,network,allowed,ct);
        var tools=await Dispatch(Request("tools/list"),null,network,allowed,ct);
        if(!tools.GetProperty("result").GetProperty("tools").EnumerateArray().Any(t=>t.GetProperty("name").GetString()==approved.Name))return new(false,Denied);
        var args=new Dictionary<string,string>();if(approved.Name=="open_page")args["url"]=approved.Value!;else if(approved.Name is "rgb_pc" or "rgb_mouse")args["color"]=approved.Value!;
        var reply=await Dispatch(Request("tools/call",new{name=approved.Name,arguments=args}),approved,network,allowed,ct);
        if(!reply.TryGetProperty("result",out var result))return new(false,"К сожалению, не удалось выполнить действие. Пожалуйста, обратитесь к администратору.");
        return new(!result.GetProperty("isError").GetBoolean(),result.GetProperty("content")[0].GetProperty("text").GetString()??Denied);
    }
    static async Task<GuestActionResult> Execute(GuestAction a,CancellationToken ct){
        try{
            ct.ThrowIfCancellationRequested();
            var pf=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            switch(a.Name){
                case "apex_launch": {
                    // Guest session only, fixed app ID. No process termination, elevation, validation or repair.
                    using var self=Process.GetCurrentProcess();var session=self.SessionId;
                    var running=Process.GetProcessesByName("r5apex");
                    try{if(running.Any(p=>p.SessionId==session))return new(true,"Процесс Apex уже запущен. Если окно не появилось, обратитесь к администратору.");}finally{foreach(var p in running)p.Dispose();}
                    var steam=Process.GetProcessesByName("steam");
                    try{if(!steam.Any(p=>p.SessionId==session))return new(false,"Сначала откройте Steam и войдите в свой аккаунт. "+ApexHelp);}finally{foreach(var p in steam)p.Dispose();}
                    var roots=new[]{Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"Steam"),@"C:\SteamLibrary",@"D:\SteamLibrary",@"C:\Steam",@"D:\Steam",@"D:\Games\Steam",@"D:\Games"};
                    if(!roots.Any(root=>File.Exists(Path.Combine(root,"steamapps","appmanifest_1172470.acf"))&&File.Exists(Path.Combine(root,"steamapps","common","Apex Legends","r5apex.exe"))))return new(false,"Установка Apex не подтверждена в стандартных папках Steam. "+ApexHelp);
                    Process.Start(new ProcessStartInfo("steam://run/1172470"){UseShellExecute=true})?.Dispose();
                    return new(true,"Запрос на запуск Apex передан Steam. Если игра не открылась, сообщите код ошибки.");
                }
                case "open_browser":
                case "open_page":
                    Process.Start(new ProcessStartInfo(a.Name=="open_browser"?"https://f5center.com/":a.Value!){UseShellExecute=true})?.Dispose();
                    return new(true,"Открываю браузер. Пожалуйста, проверьте окно.");
                case "rgb_pc":
                case "rgb_mouse":
                    var result=await Maintenance.Run(new Job(Guid.NewGuid().ToString("N"),a.Name=="rgb_pc"?"rgb-pc":"rgb-mouse",DateTimeOffset.UtcNow,Color:a.Value));
                    return result.State=="completed"?new(true,"Запрос на изменение подсветки выполнен. Пожалуйста, проверьте цвет."):new(false,"К сожалению, изменить подсветку не удалось. Пожалуйста, обратитесь к администратору.");
                case "fixnet_launch":
                    var fix=Path.Combine(pf,"Fixnet","Fixnet.exe");
                    if(!File.Exists(fix))return new(false,"Fixnet не найден. Пожалуйста, обратитесь к администратору.");
                    Process.Start(new ProcessStartInfo(fix){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(fix)!})?.Dispose();
                    return new(true,"Запрос на запуск Fixnet отправлен. Проверьте окно приложения.");
                case "warp_connect":
                    var warp=Path.Combine(pf,"Cloudflare","Cloudflare WARP","warp-cli.exe");
                    if(!File.Exists(warp))return new(false,"WARP не найден. Пожалуйста, обратитесь к администратору.");
                    if(!await RunFixed(warp,"connect",ct))return new(false,"Не удалось включить WARP. Пожалуйста, обратитесь к администратору.");
                    return new(true,"WARP принял запрос на подключение. Проверьте состояние соединения.");
                case "apex_warp":
                    if(!F5.Network.WarpFallback.Ready())return new(false,"Резервный WARP не утверждён на этом ПК. Обратитесь к администратору.");
                    return new(true,await F5.Network.WarpFallback.Run(ct));
                case "apex_network_fix":
                    if(!F5.Network.ApexNetwork.Ready())return new(false,"Сетевой профиль Apex не утверждён на этом ПК. Обратитесь к администратору.");
                    return new(true,await Task.Run(()=>F5.Network.ApexNetwork.Run(false,ct),ct));
                case "zapret_start":
                    // Same approved installed service as the administrator's network fix.
                    if(!F5.Network.ApexNetwork.Ready())return new(false,"Профиль Zapret не утверждён на этом ПК. Обратитесь к администратору.");
                    return new(true,await Task.Run(()=>F5.Network.ApexNetwork.Run(false,ct),ct));
                default:return new(false,Denied);
            }
        }catch(OperationCanceledException){throw;}catch{return new(false,"К сожалению, выполнить действие не удалось. Возможно, потребуется помощь администратора.");}
    }
    static async Task<bool> RunFixed(string exe,string arg,CancellationToken ct){
        var start=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};start.ArgumentList.Add(arg);
        using var child=Process.Start(start);if(child==null)return false;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);limit.CancelAfter(TimeSpan.FromSeconds(15));
        try{var output=child.StandardOutput.ReadToEndAsync(limit.Token);var errors=child.StandardError.ReadToEndAsync(limit.Token);await child.WaitForExitAsync(limit.Token);await output;await errors;return child.ExitCode==0;}
        catch{try{if(!child.HasExited)child.Kill();}catch{}ct.ThrowIfCancellationRequested();return false;}
    }
    internal static async Task SelfTest(){
        void Assert(bool test){if(!test)throw new InvalidOperationException("Guest MCP policy test failed");}
        Assert(Interpret("Открой браузер").Action?.Name=="open_browser");
        Assert(Interpret("Запусти Apex").Action?.Name=="apex_launch");
        Assert(Interpret("Apex не запускается").Message==ApexHelp);
        Assert(Interpret("Apex не подключается к серверам").Action?.Name=="apex_network_fix");
        Assert(Interpret("Почему Apex не подключается к серверам?").Action==null);
        Assert(Interpret("Apex матч закончился").Action==null);
        Assert(Interpret("Apex не пускает в матч").Action?.Name=="apex_network_fix");
        Assert(!Tools(false).Select(t=>JsonSerializer.Serialize(t)).Any(s=>s.Contains("apex_network_fix")));
        Assert(Network("apex_network_fix")&&!Allowed(new("apex_network_fix",null,""),false));
        Assert(!Allowed(new("apex_network_fix","ALT11",""),true));
        Assert(ApexNetworkPolicy.SelfTest()&&WarpConnectionPolicy.SelfTest());
        Assert(Interpret("Apex через WARP").Action?.Name=="apex_warp");
        Assert(Network("apex_warp")&&!Allowed(new("apex_warp",null,""),false));
        Assert(!Allowed(new("apex_warp","proxy",""),true));
        Assert(Interpret("Не запускай Apex").Action==null);
        Assert(Interpret("Запусти Apex и перезагрузи ПК").Action==null);
        Assert(!Allowed(new("apex_launch","arbitrary",""),true));
        Assert(Interpret("Открой сайт youtube.com").Action?.Value=="https://youtube.com");
        Assert(Interpret("Включи WARP").Action?.Name=="warp_connect");
        Assert(Interpret("Запусти Fixnet").Action?.Name=="fixnet_launch");
        Assert(Interpret("Включи Zapret").Action?.Name=="zapret_start");
        Assert(Interpret("Discord не работает").Action?.Name=="zapret_start");
        Assert(Interpret("Ютуб не грузит видео").Action?.Name=="zapret_start");
        Assert(Interpret("Почини Discord").Action?.Name=="zapret_start");
        Assert(Interpret("Как исправить Discord?").Action==null);
        Assert(Interpret("Не включай Zapret для YouTube").Action==null);
        Assert(Network("zapret_start")&&!Allowed(new("zapret_start",null,""),false)&&!Allowed(new("zapret_start","other-service",""),true));
        Assert(Interpret("Поменяй подсветку мыши на синий").Action?.Value=="#0000FF");
        Assert(Interpret("Перезагрузи ПК").Action==null&&Interpret("Перезагрузи ПК в BIOS").Message==Denied);
        GuestFaceitRepair.SelfTest();
        foreach(var text in new[]{"У меня не найдены файлы Faceit AC","FACEIT Anti-Cheat files not found","Файлы античита фейсит отсутствуют","Faceit AC не находит файлы"})
            Assert(Interpret(text).Action?.Name==GuestFaceitRepair.ActionName);
        foreach(var text in new[]{"FACEIT AC не запускается","Файлы Faceit AC найдены","Не найдены файлы Steam","Faceit AC files not found, reboot into BIOS","Почему не найдены файлы Faceit AC?","Не надо чинить Faceit AC, файлы не найдены"})
            Assert(Interpret(text).Action?.Name!=GuestFaceitRepair.ActionName);
        Assert(!Allowed(new(GuestFaceitRepair.ActionName,null,""),true));
        Assert(!Tools(true).Select(t=>JsonSerializer.Serialize(t)).Any(s=>s.Contains(GuestFaceitRepair.ActionName)));
        Assert(Interpret("Как открыть браузер?").Action==null&&Interpret("Не включи WARP").Action==null);
        Assert(!ValidUrl("file:///C:/Windows")&&!ValidUrl("https://127.0.0.1")&&!ValidUrl("https://x.local")&&!ValidUrl("https://a.com:8080")&&!ValidUrl("https://a@b.com"));
        Assert(!Allowed(new("restart-pc",null,""),true)&&!Allowed(new("restart-firmware",null,""),true)&&!Allowed(new("warp_connect",null,""),false));
        var m=new GuestMcp();var ct=CancellationToken.None;
        await m.Dispatch(Request("initialize"),null,false,()=>true,ct,true);
        var rgb=new GuestAction("rgb_pc","#FF0000","");
        var call=Request("tools/call",new{name="rgb_pc",arguments=new{color="#FF0000"}});
        Assert((await m.Dispatch(call,rgb,false,()=>true,ct,true)).GetProperty("result").GetProperty("isError").GetBoolean()==false);
        Assert((await m.Dispatch(call,null,false,()=>true,ct,true)).GetProperty("result").GetProperty("isError").GetBoolean());
        Assert((await m.Dispatch(call,rgb,false,()=>false,ct,true)).GetProperty("result").GetProperty("isError").GetBoolean());
        Assert((await m.Dispatch(Request("tools/call",new{name="rgb_pc",arguments=new{color="#00FF00"}}),rgb,false,()=>true,ct,true)).GetProperty("result").GetProperty("isError").GetBoolean());
        Assert(!Tools(false).Select(t=>JsonSerializer.Serialize(t)).Any(s=>s.Contains("warp_connect")));
        Console.WriteLine("PASS: guest MCP tool allowlist, consent, validation and denied restart");
    }
}
