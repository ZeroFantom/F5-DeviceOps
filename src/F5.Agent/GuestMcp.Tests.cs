using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.ServiceProcess;
using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class GuestMcp {
    // Самотест разрешений, инструментов и точного совпадения аргументов.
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
        foreach(var malformed in new[]{"null","[]","42","\"text\""}){
            using var invalid=JsonDocument.Parse(malformed);
            var rejection=await m.Dispatch(invalid.RootElement,null,false,()=>false,ct,true);
            Assert(rejection.GetProperty("error").GetProperty("code").GetInt32()==-32600);
        }
        await m.Dispatch(Request("initialize"),null,false,()=>true,ct,true);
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
        Console.WriteLine("PASS: guest MCP tool allowlist, consent, validation and denied restart");
    }
}
