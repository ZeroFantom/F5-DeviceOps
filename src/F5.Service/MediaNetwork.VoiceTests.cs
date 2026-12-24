using F5.Shared;

namespace F5.Network;

internal static partial class MediaNetwork {
    // Exercise the same parser as the service without opening a socket or running a profile.
    static void VoiceSelfTest(string web){
        const string header="--new\n--name=\"Discord Voice\" ^\n--filter-udp=19294-19344,50000-50100 ^\n--filter-l7=discord,stun ^\n";
        const string combined="--payload=discord_ip_discovery,stun ^\n--lua-desync=fixture";
        const string split="--payload=discord_ip_discovery ^\n--lua-desync=one ^\n--payload=stun ^\n--lua-desync=two";
        const string games="\n--new\n--name=\"GameFilter UDP\"\n--filter-udp=1-65535\n--payload=game";
        var plain=Arguments(web,"lua",false);
        foreach(var body in new[]{combined,split}){
            var definition=web+"\n"+header+body+games;
            if(!Arguments(definition,"lua",false).SequenceEqual(plain))throw new Exception("Voice added to a web-only profile");
            var parsed=Arguments(definition,"lua",true);
            var expected=new[]{VoiceUdp,VoiceProtocol}.Concat(body.Split(" ^\n"));
            if(!parsed.Contains("--wf-udp-out=443,19294-19344,50000-50100")||
                !parsed.Skip(Array.LastIndexOf(parsed,"--new")+1).SequenceEqual(expected)||
                parsed.Any(x=>x.Contains("game")||x.Contains("1-65535")))throw new Exception("Discord voice scope or order");
        }
        foreach(var invalid in new[]{"",header+combined+"\n"+header+combined,
            header.Replace("19294-19344,50000-50100","1-65535")+combined,
            header.Replace("discord,stun","any")+combined,header+combined.Replace(",stun",""),
            header+split+"\n--hostlist=other",header+combined+"\n--payload=stun",
            header+combined+"\n--lua-desync=%OTHER%"}){
            try{Arguments(web+"\n"+invalid,"lua",true);}
            catch(InvalidDataException){continue;}
            throw new Exception("Unsafe or incomplete voice section accepted");
        }

        var browser=new Profile("ALT",false);
        var call=new Profile("ALT",true);
        if(!VoiceRequired([DesktopApps.Discord],false)||!VoiceRequired(Media,false)||
            VoiceRequired([DesktopApps.Youtube],false)||VoiceRequired([DesktopApps.Discord],true)||
            browser.Covers(DesktopApps.Discord)||!browser.Covers(DesktopApps.Youtube)||!call.Covers(DesktopApps.Discord)||
            !VoiceMode(true,browser,_=>true)||VoiceMode(false,browser,_=>true)||VoiceMode(false,null,_=>true)||
            !VoiceMode(false,call,_=>true)||VoiceMode(false,call,_=>false))
            throw new Exception("Discord voice target, reuse or club policy");
        Check[] checks=[new(DesktopApps.Discord,true)];
        if(!Report(checks,false,true).Contains("Discord Voice включён")||
            !Report(checks,false,true).Contains("RTC не проверялся")||Report(checks,false).Contains("включён")||
            Report([new(DesktopApps.Youtube,true)],false,true).Contains("RTC"))
            throw new Exception("Discord HTTP result misreported as a voice test");
        Console.WriteLine("PASS: Discord Voice section, web-only isolation, WARP, profile reuse and RTC status");
    }
}
