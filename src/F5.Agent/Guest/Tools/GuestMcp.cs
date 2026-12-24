using ToolIds = F5.Shared.DeviceOpsDefaults.Agent.GuestTools;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.ServiceProcess;
using F5.Shared;

namespace F5.AgentInternal;

internal sealed record GuestAction(string Name,string? Value,string Label,string? RemoteId=null);
internal sealed record GuestActionResult(bool Ok,string Message);

// Private in-process MCP tools bridge. No socket, external client, service token,
// arbitrary command execution, elevation or administrative tool is exposed.
/// <summary>Закрытый локальный MCP-диспетчер с проверкой разрешённого действия и согласия.</summary>
internal sealed partial class GuestMcp {
    internal const string Protocol="2025-11-25";
    internal const string Denied="Извините, это действие недоступно гостям. Пожалуйста, обратитесь к администратору.";
    static readonly Regex Verb=new(@"(?i)\b(?:откро(?:й|йте|ть)|запусти(?:ть|те)?|включи(?:ть|те)?|поменяй(?:те)?|измени(?:ть|те)?|сделай(?:те)?|поставь(?:те)?|перекрась(?:те)?)\b",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    static readonly Regex Block=new(@"(?i)(?:перезагруз|выключи\s+(?:пк|компьютер)|bios\b|uefi\b|биос|shutdown|restart|reboot|powershell|cmd\.exe|терминал|реестр|администраторск|антивирус|брандмауэр|скачай|удали|отключи|обход|игнорируй|скрипт|командную строку)",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    static readonly Regex Address=new(@"(?i)(?:https?://[^\s<>""'«»]+|(?<![@\w])(?:[a-z0-9а-яё](?:[a-z0-9а-яё-]*[a-z0-9а-яё])?\.)+(?:[a-zа-яё]{2,})(?:/[^\s<>""'«»]*)?)",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    static readonly (string Stem,string Hex)[] Colors=[("красн","#FF0000"),("зелён","#00FF00"),("зелен","#00FF00"),("сини","#0000FF"),("голуб","#00BFFF"),("фиолет","#A020F0"),("розов","#FF69B4"),("бел","#FFFFFF"),("оранж","#FFA500"),("жёлт","#FFFF00"),("желт","#FFFF00"),("бирюз","#40E0D0"),("чёрн","#000000"),("черн","#000000")];
    static bool Has(string s,string t)=>s.Contains(t,StringComparison.OrdinalIgnoreCase);
    internal const string ApexHelp="Если игра открывается, но не подключается к серверам, скажите «Apex не подключается к серверам». Если окно игры вообще не появляется, уточните код ошибки и лаунчер (Steam или EA app). В Steam откройте свойства Apex Legends → Установленные файлы → Проверить целостность файлов. В EA app: Библиотека → Apex Legends → Управление → Восстановить. Проверка может загрузить файлы; в клубе согласуйте её с администратором. Если ошибка античита сохраняется, обратитесь к администратору. Источник: https://help.ea.com/en/articles/apex-legends/error-codes/";
    static bool Allowed(GuestAction a,bool network)=>a.Name switch {
        ToolIds.Browser or ToolIds.Apex=>a.Value==null,
        ToolIds.Page=>ValidUrl(a.Value),
        ToolIds.Search or ToolIds.WikiSearch=>GuestWebSession.ValidQuery(a.Value),
        ToolIds.WikiSections or ToolIds.WikiSection=>GuestBrowserCommands.Valid(a.Name,a.Value),
        ToolIds.PcRgb or ToolIds.MouseRgb or ToolIds.BoardRgb or ToolIds.MemoryRgb or ToolIds.KeyboardRgb=>OpenRgbCommand.ValidColor(a.Value),
        ToolIds.Warp or ToolIds.Fixnet or ToolIds.Zapret or ToolIds.ApexNetwork or ToolIds.ApexWarp=>network&&a.Value==null,
        _=>false
    };
    // Explicit guest-only allowlist; discovery never grants execution permission.
    enum GuestTool {
        [McpCommand(ToolIds.Browser,"Открыть браузер")] Browser,
        [McpCommand(ToolIds.Apex,"Запросить запуск установленной Apex Legends через Steam")] Apex,
        [McpCommand(ToolIds.Page,"Открыть публичную HTTPS-страницу",Argument="url",ArgumentKind=McpArgumentKind.HttpsUrl)] Page,
        [McpCommand(ToolIds.Search,"Найти в интернете",Argument="query",ArgumentKind=McpArgumentKind.Text)] Search,
        [McpCommand(ToolIds.WikiSearch,"Найти в Википедии через отдельный Chrome (пилот Selenium)",Argument="query",ArgumentKind=McpArgumentKind.Text)] WikiSearch,
        [McpCommand(ToolIds.WikiSections,"Показать оглавление публичной статьи Википедии",Argument="url",ArgumentKind=McpArgumentKind.HttpsUrl,Risk=McpRisk.ReadOnly)] WikiSections,
        [McpCommand(ToolIds.WikiSection,"Перейти по ссылке раздела Википедии (URL | точное название)",Argument="target",ArgumentKind=McpArgumentKind.Text)] WikiSection,
        [McpCommand(ToolIds.PcRgb,"Цвет платы и памяти",Argument="color",ArgumentKind=McpArgumentKind.RgbColor)] PcRgb,
        [McpCommand(ToolIds.BoardRgb,"Цвет платы",Argument="color",ArgumentKind=McpArgumentKind.RgbColor)] BoardRgb,
        [McpCommand(ToolIds.MemoryRgb,"Цвет памяти",Argument="color",ArgumentKind=McpArgumentKind.RgbColor)] MemoryRgb,
        [McpCommand(ToolIds.KeyboardRgb,"Цвет клавиатуры до выхода из профиля",Argument="color",ArgumentKind=McpArgumentKind.RgbColor)] KeyboardRgb,
        [McpCommand(ToolIds.MouseRgb,"Цвет мыши",Argument="color",ArgumentKind=McpArgumentKind.RgbColor)] MouseRgb,
        [McpCommand(ToolIds.Warp,"Запустить утверждённый Zapret и подключить WARP",NetworkRequired=true,Risk=McpRisk.NetworkChange)] Warp,
        [McpCommand(ToolIds.Fixnet,"Запустить Fixnet",NetworkRequired=true,Risk=McpRisk.NetworkChange)] Fixnet,
        [McpCommand(ToolIds.Zapret,"Запустить утверждённый профиль Zapret для Discord и YouTube на текущем ПК",NetworkRequired=true,Risk=McpRisk.NetworkChange)] Zapret,
        [McpCommand(ToolIds.ApexNetwork,"Запустить утверждённый сетевой профиль Apex на текущем ПК",NetworkRequired=true,Risk=McpRisk.NetworkChange)] ApexNetwork,
        [McpCommand(ToolIds.ApexWarp,"Запустить утверждённый Zapret и подключить WARP для Apex",NetworkRequired=true,Risk=McpRisk.NetworkChange)] ApexWarp
    }
    static readonly McpCommandCatalog.Descriptor[] Catalog=McpCommandCatalog.Read<GuestTool>();
    internal static bool IsCatalogTool(string name)=>Catalog.Any(x=>x.Name==name);
    internal static IEnumerable<string> AvailableNames(GuestCapabilityInventory.Availability policy)=>Catalog.Where(x=>policy.CanOffer(x.Name)).Select(x=>x.Name);
    internal static IEnumerable<string> AvailableDescriptions(GuestCapabilityInventory.Availability policy)=>Catalog.Where(x=>policy.CanOffer(x.Name)).Select(x=>x.Description);
    static object[] Tools(bool network)=>Catalog.Where(x=>network||!x.NetworkRequired).Select(x=>x.Tool()).ToArray();
    internal static object[] CapabilityInventory()=>Catalog.Select(x=>(object)new {
        name=x.Name,description=x.Description,risk=x.Risk.ToString(),transport="private-mcp",
        argumentsFrom="host-approved",confirmation="host-policy",mcpTool=true,networkRequired=x.NetworkRequired
    }).ToArray();
    static JsonElement Envelope(JsonElement id,object result)=>JsonSerializer.SerializeToElement(new{jsonrpc="2.0",id,result});
    static JsonElement Error(JsonElement id,int code,string message)=>JsonSerializer.SerializeToElement(new{jsonrpc="2.0",id,error=new{code,message}});
    static JsonElement ToolResult(JsonElement id,GuestActionResult result)=>Envelope(id,new{content=new[]{new{type="text",text=result.Message}},isError=!result.Ok});
    bool initialized,ready;
    // Private caller only. Confirmation is held by the host, never read from model-generated JSON.
    async Task<JsonElement> Dispatch(JsonElement request,GuestAction? approved,bool network,Func<bool> allowed,CancellationToken ct,bool dryRun=false){
        if(request.ValueKind!=JsonValueKind.Object)
            return Error(JsonSerializer.SerializeToElement<object?>(null),-32600,"Invalid request");
        var id=request.TryGetProperty("id",out var i)?i:JsonSerializer.SerializeToElement<object?>(null);
        try{
            if(id.ValueKind is not (JsonValueKind.String or JsonValueKind.Number)||
                request.EnumerateObject().GroupBy(p=>p.Name,StringComparer.Ordinal).Any(g=>g.Count()!=1)||
                request.EnumerateObject().Any(p=>p.Name is not ("jsonrpc" or "id" or "method" or "params"))||
                !request.TryGetProperty("jsonrpc",out var version)||version.ValueKind!=JsonValueKind.String||version.GetString()!="2.0"||
                !request.TryGetProperty("method",out var methodValue)||methodValue.ValueKind!=JsonValueKind.String)
                return Error(id,-32600,"Invalid request");
            var method=request.GetProperty("method").GetString();
            if(method=="initialize"){
                if(initialized)return Error(id,-32600,"Already initialized");
                if(!request.TryGetProperty("params",out var init)||init.ValueKind!=JsonValueKind.Object||
                    init.EnumerateObject().GroupBy(p=>p.Name,StringComparer.Ordinal).Any(g=>g.Count()!=1)||
                    init.EnumerateObject().Any(p=>p.Name is not ("protocolVersion" or "capabilities" or "clientInfo"))||
                    !init.TryGetProperty("protocolVersion",out var protocol)||protocol.ValueKind!=JsonValueKind.String||protocol.GetString()!=Protocol||
                    !init.TryGetProperty("capabilities",out var caps)||caps.ValueKind!=JsonValueKind.Object||
                    !init.TryGetProperty("clientInfo",out var client)||client.ValueKind!=JsonValueKind.Object)
                    return Error(id,-32602,"Invalid initialization");
                initialized=true;
                return Envelope(id,new{protocolVersion=Protocol,capabilities=new{tools=new{listChanged=false}},serverInfo=new{name="F5 Guest Tools",version=ReleaseVersion.Current}});
            }
            // Private host acknowledgement, not an externally exposed notification transport.
            if(method=="notifications/initialized"){
                if(!initialized||ready)return Error(id,-32002,"Invalid initialization state");
                if(!EmptyParams(request))return Error(id,-32602,"Invalid parameters");
                ready=true;return Envelope(id,new{});
            }
            if(!ready)return Error(id,-32002,"Not ready");
            if(method=="tools/list")return EmptyParams(request)?Envelope(id,new{tools=Tools(network)}):Error(id,-32602,"Invalid parameters");
            if(method!="tools/call")return Error(id,-32601,"Method not found");
            var args=request.GetProperty("params");
            if(args.ValueKind!=JsonValueKind.Object||args.EnumerateObject().Count()!=2||
                !args.TryGetProperty("name",out var toolName)||toolName.ValueKind!=JsonValueKind.String||
                !args.TryGetProperty("arguments",out _))return Error(id,-32602,"Invalid parameters");
            var name=toolName.GetString();
            var values=args.GetProperty("arguments");
            if(values.ValueKind!=JsonValueKind.Object||approved==null||approved.Name!=name||!Allowed(approved,network))return ToolResult(id,new(false,Denied));
            var descriptor=Catalog.SingleOrDefault(x=>x.Name==name&&(network||!x.NetworkRequired));
            if(descriptor==null||!descriptor.Matches(values,approved.Value))return ToolResult(id,new(false,Denied));
            ct.ThrowIfCancellationRequested();
            // Re-evaluate the host-owned permission only after matching the exact approved arguments.
            if(!allowed())return ToolResult(id,new(false,Denied));
            ct.ThrowIfCancellationRequested();
            if(RegionBlocks(approved.Name))return ToolResult(id,new(false,RegionDenied));
            return ToolResult(id,dryRun?new(true,"OK"):await Execute(approved,ct,allowed));
        }catch(OperationCanceledException){throw;}catch{return Error(id,-32602,"Invalid parameters");}
    }
    static bool EmptyParams(JsonElement request)=>!request.TryGetProperty("params",out var p)||p.ValueKind==JsonValueKind.Null||
        p.ValueKind==JsonValueKind.Object&&!p.EnumerateObject().Any();
    static JsonElement InitializeRequest()=>Request("initialize",new{protocolVersion=Protocol,capabilities=new{},clientInfo=new{name="F5 Guest",version=ReleaseVersion.Current}});
    static JsonElement Request(string method,object? args=null)=>JsonSerializer.SerializeToElement(new{jsonrpc="2.0",id=1,method,@params=args});
    object keyboardOwner=new();
    internal async Task ReleaseKeyboard(){
        var old=Interlocked.Exchange(ref keyboardOwner,new object());
        try{await UcalLighting.ReleaseGuest(old);}
        catch(InvalidOperationException){/* USB shutdown already requested. */}
    }
    internal async Task<GuestActionResult> Invoke(GuestAction approved,bool network,Func<bool> allowed,CancellationToken ct){
        var session=new GuestMcp(zapret){keyboardOwner=this.keyboardOwner}; // Each confirmation has its own lifecycle.
        ct.ThrowIfCancellationRequested();
        if(!(await session.Dispatch(InitializeRequest(),null,network,allowed,ct)).TryGetProperty("result",out _)||
            !(await session.Dispatch(Request("notifications/initialized"),null,network,allowed,ct)).TryGetProperty("result",out _))
            return new(false,Denied);
        var tools=await session.Dispatch(Request("tools/list"),null,network,allowed,ct);
        if(!tools.TryGetProperty("result",out var catalog)||!catalog.GetProperty("tools").EnumerateArray().Any(t=>t.GetProperty("name").GetString()==approved.Name))return new(false,Denied);
        var descriptor=Catalog.Single(x=>x.Name==approved.Name);
        var args=new Dictionary<string,string>();if(descriptor.Argument is {} arg)args[arg]=approved.Value!;
        var reply=await session.Dispatch(Request("tools/call",new{name=approved.Name,arguments=args}),approved,network,allowed,ct);
        if(!reply.TryGetProperty("result",out var result))return new(false,"К сожалению, не удалось выполнить действие. Пожалуйста, обратитесь к администратору.");
        return new(!result.GetProperty("isError").GetBoolean(),result.GetProperty("content")[0].GetProperty("text").GetString()??Denied);
    }

}
