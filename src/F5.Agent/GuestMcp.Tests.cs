using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.ServiceProcess;
using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class GuestMcp {
    enum DuplicateMetadata {
        [McpCommand("same","First")] First,
        [McpCommand("same","Second")] Second
    }
    enum MissingMetadata { Missing }
    enum InvalidArgumentMetadata {
        [McpCommand("bad","Missing kind",Argument="value")] Bad
    }
    // Самотест разрешений, инструментов и точного совпадения аргументов.
    internal static async Task SelfTest(){
        void Assert(bool test){if(!test)throw new InvalidOperationException("Guest MCP policy test failed");}
        void RejectMetadata<T>() where T:struct,Enum {
            try { McpCommandCatalog.Read<T>(); }
            catch(InvalidOperationException) { return; }
            throw new Exception("Invalid MCP metadata accepted");
        }
        RejectMetadata<DuplicateMetadata>();RejectMetadata<MissingMetadata>();RejectMetadata<InvalidArgumentMetadata>();
        Assert(Catalog.Length==17&&Catalog.Count(x=>x.NetworkRequired)==5);
        Assert(Catalog.Count(x=>x.Risk==McpRisk.NetworkChange)==5);
        Assert(Catalog.Single(x=>x.Name=="open_page").ArgumentKind==McpArgumentKind.HttpsUrl);
        foreach(var (phrase,name) in new[]{("платы","rgb_board"),("памяти","rgb_memory"),("мыши","rgb_mouse"),
            ("клавиатуры","rgb_keyboard"),("платы и памяти","rgb_pc"),("ПК","rgb_pc")}){
            Assert(Catalog.Single(x=>x.Name==name).ArgumentKind==McpArgumentKind.RgbColor);
            Assert(Interpret($"Измени подсветку {phrase} на #Aa1133").Action is {Value:"#AA1133"} rgbAction&&rgbAction.Name==name);
            Assert(!Allowed(new(name,"#bad",""),false)&&!Allowed(new(name,null,""),false));
        }
        Assert(Interpret("Измени подсветку мыши и клавиатуры на синий").Action==null);
        Assert(Interpret("Измени подсветку платы на #111111 и #222222").Action==null);
        Assert(!Allowed(new("rgb-keyboard-persist","#001122",""),true));
        foreach(var query in new[]{"пароль от Steam","555-23-23","user@example.org","мой логин","код подтверждения"}){
            foreach(var prefix in new[]{"Найди в интернете ","Поищи в Википедии ","Найди гайд по "}){
                var intent=Interpret(prefix+query);
                Assert(intent.Action==null&&intent.Message!=null);
            }
            Assert(!Allowed(new("browser_search",query,""),false)&&!Allowed(new("browser_wiki_search",query,""),true));
        }
        Assert(Interpret("Открой сайт Steam").Action?.Name=="open_page");
        Assert(Interpret("Открой браузер").Action?.Name=="open_browser");
        Assert(Interpret("Открой YouTube").Action?.Value=="https://www.youtube.com/");
        Assert(Interpret("Найди в интернете настройки CS2").Action?.Value=="настройки CS2");
        Assert(Interpret("Найди в Википедии историю шахмат").Action?.Name=="browser_wiki_search");
        Assert(GuestBrowserCommands.WikiPage("https://ru.wikipedia.org/wiki/Chess")&&!GuestBrowserCommands.WikiPage("https://ru.wikipedia.org.evil.example/wiki/Chess")&&!GuestBrowserCommands.WikiPage("https://ru.wikipedia.org:8080/wiki/Chess"));
        const string article="https://ru.wikipedia.org/wiki/Chess";
        Assert(GuestBrowserCommands.WikiArticle(article)&&!GuestBrowserCommands.WikiArticle(article+"?action=edit")&&!GuestBrowserCommands.WikiArticle("https://ru.wikipedia.org/wiki/Special%3ALogin")&&!GuestBrowserCommands.WikiArticle(article+"#x"));
        Assert(GuestBrowserCommands.TrySection(article+" | History",out var u,out var heading)&&u==article&&heading=="History");
        Assert(!GuestBrowserCommands.TrySection(article+" | A | B",out _,out _));
        Assert(GuestBrowserCommands.SectionTarget(article,article+"#History","History")&&!GuestBrowserCommands.SectionTarget(article,article+"?a=b#History","History")&&!GuestBrowserCommands.SectionTarget(article,"https://ru.wikipedia.org/wiki/Other#History","History"));
        Assert(Interpret("Покажи разделы статьи "+article).Action?.Name=="browser_wiki_sections");
        Assert(Interpret("Открой раздел "+article+" | History").Action?.Name=="browser_wiki_section");
        GuestBrowserPilot.SelfTest();
        GuestAppPilot.SelfTest();AssistantNavigation.SelfTest();GuestExperience.AdminChatSelfTest();
        Assert(GuestBrowserCommands.Url("browser_search","a & b")=="https://www.google.com/search?q=a%20%26%20b");
        Assert(!GuestBrowserCommands.ValidSearch(new string('x',161))&&!GuestBrowserCommands.ValidSearch("a\nb"));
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
        Assert(!ZapretLease.Fresh(-1,0)&&!ZapretLease.Fresh(100,99)&&ZapretLease.Fresh(100,45100)&&!ZapretLease.Fresh(100,45101));
        string[] guarded=["warp_connect","apex_warp","apex_network_fix","zapret_start"];
        Assert(!m.RegionBlocks("fixnet_launch")&&guarded.All(m.RegionBlocks));
        foreach(var name in guarded){
            var denied=await m.Invoke(new(name,null,"fixture"),true,()=>true,ct);
            Assert(!denied.Ok&&denied.Message==RegionDenied);
        }
        m.UpdateRegion(new(null,ZapretAllowed:true));
        var pendingSession=new GuestMcp(m.zapret);
        Assert(!guarded.Any(pendingSession.RegionBlocks));
        m.UpdateRegion(new(null));
        Assert(guarded.All(pendingSession.RegionBlocks));
        m.UpdateRegion(new(null,ZapretAllowed:true));m.UpdateRegion(null);
        Assert(guarded.All(pendingSession.RegionBlocks));
        m.UpdateRegion(new(null,ZapretAllowed:true));
        Console.WriteLine("PASS: Zapret regional lease, all four combined and standalone tools, expiry and live revocation");
        foreach(var malformed in new[]{"null","[]","42","\"text\""}){
            using var invalid=JsonDocument.Parse(malformed);
            var rejection=await m.Dispatch(invalid.RootElement,null,false,()=>false,ct,true);
            Assert(rejection.GetProperty("error").GetProperty("code").GetInt32()==-32600);
        }
        int premature=0;bool Check(){premature++;return true;}
        Assert((await m.Dispatch(Request("notifications/initialized"),null,false,Check,ct,true)).GetProperty("error").GetProperty("code").GetInt32()==-32002);
        Assert((await m.Dispatch(Request("initialize"),null,false,Check,ct,true)).GetProperty("error").GetProperty("code").GetInt32()==-32602);
        Assert((await m.Dispatch(InitializeRequest(),null,false,Check,ct,true)).GetProperty("result").GetProperty("serverInfo").GetProperty("version").GetString()==ReleaseVersion.Current);
        Assert((await m.Dispatch(InitializeRequest(),null,false,Check,ct,true)).GetProperty("error").GetProperty("code").GetInt32()==-32600);
        Assert((await m.Dispatch(Request("tools/list"),null,false,Check,ct,true)).GetProperty("error").GetProperty("code").GetInt32()==-32002);
        Assert((await m.Dispatch(Request("notifications/initialized",42),null,false,Check,ct,true)).GetProperty("error").GetProperty("code").GetInt32()==-32602);
        Assert((await m.Dispatch(Request("notifications/initialized"),null,false,Check,ct,true)).TryGetProperty("result",out _));
        Assert((await m.Dispatch(Request("tools/list",new{cursor="unknown"}),null,false,Check,ct,true)).GetProperty("error").GetProperty("code").GetInt32()==-32602);
        Assert(premature==0);
        var rgb=new GuestAction("rgb_pc","#FF0000","");
        var call=Request("tools/call",new{name="rgb_pc",arguments=new{color="#FF0000"}});
        Assert((await m.Dispatch(call,rgb,false,()=>true,ct,true)).GetProperty("result").GetProperty("isError").GetBoolean()==false);
        Assert((await m.Dispatch(call,null,false,()=>true,ct,true)).GetProperty("result").GetProperty("isError").GetBoolean());
        Assert((await m.Dispatch(call,rgb,false,()=>false,ct,true)).GetProperty("result").GetProperty("isError").GetBoolean());
        Assert((await m.Dispatch(Request("tools/call",new{name="rgb_pc",arguments=new{color="#00FF00"}}),rgb,false,()=>true,ct,true)).GetProperty("result").GetProperty("isError").GetBoolean());
        var permissionChecks=0;
        var extra=Request("tools/call",new{name="rgb_pc",arguments=new{color="#FF0000"},confirm=true});
        Assert((await m.Dispatch(extra,rgb,false,()=>{permissionChecks++;return true;},ct,true)).GetProperty("error").GetProperty("code").GetInt32()==-32602);
        foreach(var malformed in new[]{
            "{\"jsonrpc\":\"2.0\",\"method\":\"tools/call\",\"params\":{\"name\":\"rgb_pc\",\"arguments\":{\"color\":\"#FF0000\"}}}",
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\",\"method\":\"tools/call\",\"params\":{\"name\":\"rgb_pc\",\"arguments\":{\"color\":\"#FF0000\"}}}"
        }){
            using var invalid=JsonDocument.Parse(malformed);
            Assert((await m.Dispatch(invalid.RootElement,rgb,false,()=>{permissionChecks++;return true;},ct,true)).GetProperty("error").GetProperty("code").GetInt32()==-32600);
        }
        Assert(permissionChecks==0);
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();
        try{await m.Dispatch(call,rgb,false,()=>{permissionChecks++;return true;},cancelled.Token,true);throw new Exception("Cancelled action accepted");}catch(OperationCanceledException){}
        Assert(permissionChecks==0);
        Assert(!Tools(false).Select(t=>JsonSerializer.Serialize(t)).Any(s=>s.Contains("warp_connect")));
        var fixtures=new (string Name,string? Arg,string? Value,bool Network)[]{
            ("open_browser",null,null,false),("apex_launch",null,null,false),
            ("open_page","url","https://example.com/",false),("browser_search","query","CS2 settings",false),("browser_wiki_search","query","Chess",false),("browser_wiki_sections","url","https://ru.wikipedia.org/wiki/Chess",false),("browser_wiki_section","target","https://ru.wikipedia.org/wiki/Chess | History",false),("rgb_pc","color","#FF0000",false),("rgb_mouse","color","#00FF00",false),
            ("rgb_board","color","#CAD444",false),("rgb_memory","color","#A47819",false),("rgb_keyboard","color","#232323",false),
            ("warp_connect",null,null,true),("fixnet_launch",null,null,true),("zapret_start",null,null,true),
            ("apex_network_fix",null,null,true),("apex_warp",null,null,true)
        };
        foreach(bool network in new[]{false,true}){
            var listed=(await m.Dispatch(Request("tools/list"),null,network,()=>false,ct,true)).GetProperty("result").GetProperty("tools");
            var expected=fixtures.Where(x=>network||!x.Network).ToArray();
            Assert(listed.GetArrayLength()==expected.Length);
            Assert(listed.EnumerateArray().Select(x=>x.GetProperty("name").GetString()).ToHashSet().SetEquals(expected.Select(x=>x.Name)));
            foreach(var f in fixtures){
                var action=new GuestAction(f.Name,f.Value,"fixture");
                var values=new Dictionary<string,string>();if(f.Arg!=null)values.Add(f.Arg,f.Value!);
                var request=Request("tools/call",new{name=f.Name,arguments=values});
                int permission=0;bool Consent(){permission++;return true;}
                var response=await m.Dispatch(request,action,network,Consent,ct,true);
                var permitted=network||!f.Network;
                Assert(response.GetProperty("result").GetProperty("isError").GetBoolean()!=permitted&&permission==(permitted?1:0));
                if(!permitted)continue;
                var schema=listed.EnumerateArray().Single(x=>x.GetProperty("name").GetString()==f.Name).GetProperty("inputSchema");
                Assert(!schema.GetProperty("additionalProperties").GetBoolean()&&schema.GetProperty("type").GetString()=="object");
                Assert(schema.GetProperty("required").GetArrayLength()==(f.Arg==null?0:1));
                Assert(schema.GetProperty("properties").EnumerateObject().Count()==(f.Arg==null?0:1));
                if(f.Arg!=null)Assert(schema.GetProperty("required")[0].GetString()==f.Arg&&schema.GetProperty("properties").GetProperty(f.Arg).GetProperty("type").GetString()=="string");
                if(f.Arg=="url")Assert(schema.GetProperty("properties").GetProperty("url").GetProperty("format").GetString()=="uri");
                if(f.Arg=="color")Assert(schema.GetProperty("properties").GetProperty("color").GetProperty("pattern").GetString()=="^#[0-9A-Fa-f]{6}$");
                Assert(listed.EnumerateArray().Single(x=>x.GetProperty("name").GetString()==f.Name).GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean()==(f.Name=="browser_wiki_sections"));
                Assert((await m.Dispatch(request,action,network,()=>false,ct,true)).GetProperty("result").GetProperty("isError").GetBoolean());
                values["unexpected"]="fixture";
                Assert((await m.Dispatch(Request("tools/call",new{name=f.Name,arguments=values}),action,network,()=>true,ct,true)).GetProperty("result").GetProperty("isError").GetBoolean());
            }
        }
        var fresh=new GuestMcp();
        Assert((await fresh.Dispatch(call,rgb,false,()=>true,ct,true)).GetProperty("error").GetProperty("code").GetInt32()==-32002);
        Console.WriteLine($"PASS: private MCP lifecycle, all {Catalog.Length} tool schemas, role gate, exact consent and denied restart");
    }
}
