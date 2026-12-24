using System.Diagnostics;
using System.Text.Json;
using F5.Shared;

namespace F5.AgentInternal;

internal static partial class VodkaProfile {
    internal static void SelfTest(){
        var original="\uFEFF; keep\r\n[picture]\r\nframe_rate = 30 # cap\r\nframe_rate=60\r\n"+
            "lod_scale=1 ; reset\r\n[controller]\r\ncontroller_speaker = on\r\n";
        var ini=Settings(original);
        if(ini!=Settings(ini)||!ini.StartsWith("\uFEFF; keep\r\n[picture]\r\n",StringComparison.Ordinal)||
            !ini.Contains("controller_speaker = on")||!ini.Contains("frame_rate = 120 # cap")||
            !ini.Contains("; reset")||ini.Contains("lod_scale=")||
            !ini.Contains("draw_scale = 80%")||!ini.Contains("crowd_density = 75%")||
            !ini.Contains("frame_generator = dlss")||!ini.Contains("frame_generation = 2x")||
            !ini.Contains("upscaler_mode = quality")||!ini.Contains("bvh_quality = ultra")||
            Picture.Concat(Detail).Any(pair=>ini.Split('\n').Count(line=>line.StartsWith(pair.Key+" = "))!=1))
            throw new InvalidOperationException("VODKA INI preservation and preset");
        var app=new LocalGameFiles.Installation(Path.Combine("Games","VODKA","vodka-launcher.exe"),
            Path.Combine("Games","VODKA","vodka.exe"),Path.Combine("Games","Game","game_scarlett_master.exe"));
        var doc=Parse("""{"paths":{"gameDir":"stale"},"profiles":{"Mine":{}},"launch":{"useMfgUnlocker":true,"vsync":true}}""");
        var config=Configure(doc,app,"data","cache",false);
        if(Configure(Parse(config),app,"data","cache",false)!=config||
            doc["paths"]!["gameDir"]!.GetValue<string>()!=Path.GetDirectoryName(app.Game)||
            doc["paths"]!["larpExe"]!.GetValue<string>()!=app.Engine||
            doc["launch"]!["console"]!.GetValue<string>()!="series-x"||
            doc["launch"]!["useMfgUnlocker"]!.GetValue<bool>()||
            !doc["launch"]!["vsync"]!.GetValue<bool>()||doc["profiles"]!["Mine"]==null)
            throw new InvalidOperationException("VODKA launcher profile merge");
        var play=Parse(Configure(doc,app,"data","updated-cache",false,true,true));
        if(play["paths"]!["modsDir"]!.GetValue<string>()!=ViceLinkPackage.Mods(app)||
           play["paths"]!["cacheDir"]!.GetValue<string>()!="updated-cache"||
           play["launch"]!["disableNativeMods"]!.GetValue<bool>()||play["launch"]!["autoRuntimes"]!.GetValue<bool>())
            throw new InvalidOperationException("VODKA approved Quick Play");
        var offline=Parse(Configure(play,app,"data","cache",false,false,true));
        if(!offline["launch"]!["disableNativeMods"]!.GetValue<bool>()||
           offline["paths"]!["modsDir"]!.GetValue<string>()!="")
            throw new InvalidOperationException("VODKA offline mods");
        var start=new ProcessStartInfo(app.Launcher);
        start.ArgumentList.Add("--play");
        start.Environment["LARP_MFG_UNLOCKER"]="untrusted";
        start.Environment["LARP_MODS_DIR"]="untrusted";
        EnvironmentFor(app,start,"data","cache");
        if(start.Environment.ContainsKey("LARP_MFG_UNLOCKER")||start.Environment.ContainsKey("LARP_MODS_DIR")||
            start.Environment["LARP_DATA_DIR"]!="data"||!start.ArgumentList.SequenceEqual(new[]{"--play"})||
            Apply(app,start,()=>false)!="declined")
            throw new InvalidOperationException("VODKA guarded command");
        if(!Command(app,start,"data","cache",false,false)||Command(app,start,"other","cache",false,false))
            throw new InvalidOperationException("VODKA Quick Play paths");
        var direct=new ProcessStartInfo(app.Engine);
        foreach(var arg in new[]{"run",app.Game!,"--execute"})direct.ArgumentList.Add(arg);
        direct.Environment["LARP_FRAME_RATE"]="30";
        direct.Environment["LARP_FULL_REFLECTIONS"]="off";
        EnvironmentFor(app,direct,"data","cache");
        Play(app,direct,false,false);
        Play(app,direct,false,false);
        if(!Command(app,direct,"data","cache",false,false)||Command(app,direct,"data","cache",false,true)||
            direct.Environment.ContainsKey("LARP_FRAME_RATE")||direct.Environment.ContainsKey("LARP_FULL_REFLECTIONS")||
            direct.Environment["LARP_NO_MODS"]!="1")
            throw new InvalidOperationException("VODKA direct launch");
        EnvironmentFor(app,direct,"data","cache");
        Play(app,direct,true,true);
        if(!Command(app,direct,"data","cache",true,true)||Command(app,direct,"data","cache",false,true)||
            direct.Environment["LARP_MODS_DIR"]!=ViceLinkPackage.Mods(app))
            throw new InvalidOperationException("VODKA direct LAN mode");
        direct.ArgumentList.Add("--play");
        if(Command(app,direct,"data","cache",true,true))throw new InvalidOperationException("VODKA command tampering");
        VodkaSetup.SelfTest();
    }
}

internal static partial class VodkaSetup {
    internal static void SelfTest(){
        const string release="""
            {"tag_name":"v0.9.2","draft":false,"prerelease":false,
             "html_url":"https://git.gtahub.st/skuza/vodka/releases/tag/v0.9.2",
             "assets":[
               {"name":"vodka-win64.zip","size":20,"browser_download_url":"https://git.gtahub.st/skuza/vodka/releases/download/v0.9.2/vodka-win64.zip"},
               {"name":"SHA256SUMS.txt","size":64,"browser_download_url":"https://git.gtahub.st/skuza/vodka/releases/download/v0.9.2/SHA256SUMS.txt"}]}
            """;
        using var valid=JsonDocument.Parse(release);
        if(Latest(valid.RootElement)!="0.9.2"||!NeedsUpdate(new(0,8,1),false,"0.9.2")||
            NeedsUpdate(new(0,9,10),false,"0.9.2")||NeedsUpdate(new(0,9,2),false,"0.9.2")||
            !NeedsUpdate(new(0,9,2),true,"0.9.2")||ValidPlan("0.9.0-rc.4")||ValidPlan(@"D:\launcher.exe")||
            !ValidPlan("vodka-components")||!Review("0.9.2","Обновить до v0.9.2")||Review("0.9.2","Обновить")||
            !UpdateMenu("0.9.2","VODKA v0.8.1 · Проверить обновления")||UpdateMenu("0.9.2","VODKA v0.8.1 · Обновить до v0.9.1")||
            Heading("0.9.2","Доступна версия VODKA 0.9.20")||!Heading("0.9.2","VODKA 0.9.2 is available · 28 MB")||
            !Checksum("VODKA will verify the download against the SHA-256 checksum from git.gtahub.st.")||
            Checksum("VODKA will verify the download against the SHA-256 checksum from other.example."))
            throw new InvalidOperationException("VODKA stable update protocol");
        foreach(var changed in new[]{release.Replace("git.gtahub.st","other.example"),
            release.Replace("false","true"),release.Replace("v0.9.2","v0.9.2-rc.1")}){
            using var invalid=JsonDocument.Parse(changed);
            try{Latest(invalid.RootElement);throw new InvalidOperationException("Invalid VODKA feed accepted");}
            catch(InvalidDataException){}
        }
        const string nr="DLSS 5 Neural Rendering";
        if(Family("NVIDIA GeForce RTX 4070 Ti")!=4||Family("NVIDIA RTX 5000")!=0||
            !Package(nr,nr+" 310.9.16 (RTX 50, NVIDIA-signed)")||Package(nr,nr+" 310.9.16 (RTX 20/30/40, unsigned openNR)")||
            Package("NVIDIA DLSS","Universal MFG-Unlocker 1.7.3")||Package("NVIDIA DLSS","NVIDIA DLSS Ray Reconstruction 310.9.16")||
            !Package("DLSS INT8 Accelerator","DLSS INT8 Accelerator 0.4.3-bugfix2"))
            throw new InvalidOperationException("VODKA component allowlist");
    }
}
