using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using F5.Shared;

namespace F5.AgentInternal;

// Windows VODKA 0.9.2: launcher/src-tauri/src/{config,settings,platform/windows/paths}.rs
// A profile is local user data. Never take paths, INI values or switches from a job.
internal static partial class VodkaProfile {
    const string Config="launcher-config.json";
    const string Title="7952987A";
    static readonly UTF8Encoding Utf8=new(false,true);
    static readonly JsonSerializerOptions Json=new(){WriteIndented=true,AllowDuplicateProperties=false};
    const int MaxBytes=1024*1024;

    static string ConfigPath(LocalGameFiles.Installation app){
        var root=Path.GetDirectoryName(app.Launcher)!;
        var portable=Path.Combine(root,Config);
        if(File.Exists(portable)||File.Exists(Path.Combine(root,"vodka-portable.txt")))return portable;
        const string legacy=@"F:\UserData\larp-launcher\launcher-config.json";
        if(new DriveInfo(@"F:\").DriveType==DriveType.Fixed&&File.Exists(legacy))return legacy;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"app.skuza.vodka",Config);
    }

    static string? Read(string file){
        if(!LocalGameCache.LocalDirectory(Path.GetDirectoryName(file)!))return null;
        try{_ = File.GetAttributes(file);}
        catch(FileNotFoundException){return null;}
        LauncherWorkflow.RequireOrdinaryFile(file);
        using var input=File.OpenRead(file);
        if(!LocalGameCache.SingleLink(input.SafeFileHandle)||input.Length>MaxBytes)throw new InvalidDataException();
        var bytes=new byte[input.Length];
        input.ReadExactly(bytes);
        var text=Utf8.GetString(bytes);
        return text.Contains('\0')?throw new InvalidDataException():text;
    }

    static JsonObject Parse(string? json)=>json==null?new():
        JsonSerializer.Deserialize<JsonObject>(json.TrimStart('\uFEFF'),Json)??throw new InvalidDataException();

    // Keep both F5 launches and maintenance on one title directory without
    // overwriting saves in a player's existing portable or AppData profile.
    internal static string DataDirectory(){
        var data=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "F5-DeviceOps","GTA6","data");
        LocalGameCache.LocalDirectory(Path.Combine(data,Title));
        return data;
    }

    static string CacheDirectory(LocalGameFiles.Installation app){
        var shaders=LocalGameCache.ShaderFolder(app);
        LocalGameCache.LocalDirectory(shaders);
        return Path.GetDirectoryName(shaders)!;
    }

    static void Write(string file,string? original,string value,Func<bool> allowed){
        if(original==value)return;
        if(!allowed())throw new OperationCanceledException();
        var dir=Path.GetDirectoryName(file)!;
        if(!LocalGameCache.LocalDirectory(dir)){
            Directory.CreateDirectory(dir);
            if(!LocalGameCache.LocalDirectory(dir))throw new IOException();
        }
        var bytes=Utf8.GetBytes(value);
        if(bytes.Length>MaxBytes)throw new InvalidDataException();
        var temp=Path.Combine(dir,".f5-"+Guid.NewGuid().ToString("N")+".tmp");
        using var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.Delete);
        try{
            output.Write(bytes);
            output.Flush(true);
            if(!allowed())throw new OperationCanceledException();
            if(Read(file)!=original||!LocalGameCache.SingleLink(output.SafeFileHandle))throw new IOException();
            File.Move(temp,file,original!=null);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }

    // launcher/src/graphics-presets.ts. The UI recognizes PS5 Pro as Series X
    // plus detail overrides, and Balanced from the draw and density settings.
    static readonly Dictionary<string,string> Picture=new(){
        ["upscaler"]="dlss",["upscaler_mode"]="quality",["frame_generation"]="2x",["frame_generator"]="dlss",
        ["frame_rate"]="120",["texture_detail"]="full",["draw_scale"]="80%",["crowd_density"]="75%",
        ["traffic_density"]="75%",["ray_reconstruction"]="on",["reflex"]="boost",["full_reflections"]="on"
    };
    static readonly Dictionary<string,string> Detail=new(){
        ["bvh_quality"]="ultra",["rt_directional_shadows"]="low",["rt_lod_light_shadows"]="on",
        ["rt_dynamic_shadows"]="on",["global_illumination_quality"]="high",["reflection_quality"]="ultra",
        ["mirror_quality"]="high",["directional_shadow_quality"]="high",["local_shadow_quality"]="high",
        ["shadow_soft_shadows"]="high",["directional_screen_space_shadow_quality"]="2",["lighting_quality"]="high",
        ["particle_quality"]="high",["subsurface_scatter_quality"]="high",["tessellation"]="high",
        ["texture_quality"]="high",["volumetrics_quality"]="high",["water_quality"]="high",
        ["async_compute_enabled"]="on",["damage_models_enabled"]="on",["decal_quality"]="high",
        ["decoration_resolution_shift"]="0",["deepsurface_quality"]="high",["fur_display_quality"]="high",
        ["hair_gpu_memory_budget"]="high",["hair_simulation_quality"]="high",["texture_streaming_quality"]="high",
        ["ped_max_texture_quality"]="ultra",["ped_prop_max_texture_quality"]="ultra",["pom_quality"]="high",
        ["shadow_alpha_shadow_quality"]="high",["shadow_alpha_tinted_shadows"]="on",["shadow_grass_shadows"]="high",
        ["shadow_long_shadows"]="on",["shadow_particle_shadows"]="on",["tree_tessellation_enabled"]="off",
        ["vehicle_max_texture_quality"]="ultra",["vehicle_hd_count"]="2",["volumetrics_lighting_quality"]="medium",
        ["volumetrics_raymarch_resolution_unclamped"]="on",["water_lighting_quality"]="high",
        ["water_simulation_quality"]="high",["water_surface_wave_sim_quality"]="high",["weapon_max_texture_quality"]="high",
        ["map_msaa"]="on",["vrs_enabled"]="off",["timecycle_quality"]="medium"
    };

    static string Settings(string source){
        var text=source.TrimStart('\uFEFF');
        var newline=text.Contains("\r\n")||text.Length==0?"\r\n":"\n";
        var lines=new List<string>();
        var seen=new HashSet<string>();
        using var reader=new StringReader(text);
        while(reader.ReadLine() is {} line){
            var equals=line.IndexOf('=');
            var key=equals<0?"":line[..equals].Trim();
            if(!Picture.TryGetValue(key,out var value)&&!Detail.TryGetValue(key,out value)&&key!="lod_scale"){
                lines.Add(line);
                continue;
            }
            int note=line.IndexOfAny([';','#'],equals+1);
            // Balanced resets lod_scale to its default, represented by absence.
            if(key=="lod_scale"||!seen.Add(key)){
                if(note>=0)lines.Add(line[note..]);
            }else lines.Add($"{key} = {value}"+(note<0?"":" "+line[note..]));
        }
        void Add(string header,Dictionary<string,string> settings){
            var missing=settings.Where(p=>!seen.Contains(p.Key)).Select(p=>$"{p.Key} = {p.Value}").ToArray();
            if(missing.Length==0)return;
            var index=lines.FindLastIndex(line=>line.Trim().Equals(header,StringComparison.OrdinalIgnoreCase));
            if(index<0){lines.Add(header);index=lines.Count-1;}
            lines.InsertRange(index+1,missing);
        }
        Add("[picture]",Picture);
        Add("[untested]",Detail);
        return source[..(source.Length-text.Length)]+string.Join(newline,lines)+newline;
    }

    static string Configure(JsonObject config,LocalGameFiles.Installation app,string data,string cache,bool int8,bool lan=false,bool play=false){
        var paths=(config["paths"]??=new JsonObject()).AsObject();
        paths["gameDir"]=Path.GetDirectoryName(app.Game);
        paths["larpExe"]=app.Engine;
        paths["dataDir"]=data;
        paths["cacheDir"]=cache;
        var launch=(config["launch"]??=new JsonObject()).AsObject();
        // The extra native mod folder is active only with owner approval. Do not
        // silently load an old custom folder when the operator switches LAN off.
        if(lan)paths["modsDir"]=ViceLinkPackage.Mods(app);
        else if(paths["modsDir"]?.GetValue<string>()==ViceLinkPackage.Mods(app))paths["modsDir"]="";
        launch["disableNativeMods"]=!lan;
        launch["console"]="series-x";
        launch["useMfgUnlocker"]=false;
        launch["dlssInt8"]=int8?"auto-precision":"off";
        // Only a standalone maintenance launch may install new DLLs. A
        // --play invocation must continue using the approved runtime files.
        launch["autoRuntimes"]=!play;
        return config.ToJsonString(Json);
    }

    // These engine overrides take priority over settings.ini. Start the
    // launcher and direct engine with the same graphics settings and cache.
    static readonly string[] Overrides=[
        "UPSCALER","UPSCALER_SCALE","FRAME_GENERATION","FRAME_GENERATOR","FRAME_RATE",
        "DRAW_SCALE","CROWD_DENSITY","TRAFFIC_DENSITY","TEXTURE_DETAIL","FULL_REFLECTIONS","RR","REFLEX","XESS_FG",
        "DLSS_INT8","DLSS_INT8_DIR","DLSS_INT8_FG","MFG_UNLOCKER","NO_MODS","MODS_DIR",
        "DLSS_PATH","STREAMLINE_DIR","FSR_PATH","XESS_PATH","SHADER_REPLACE"
    ];

    static void EnvironmentFor(LocalGameFiles.Installation app,ProcessStartInfo start,string data,string cache){
        foreach(var key in Overrides)start.Environment.Remove("LARP_"+key);
        start.Environment["LARP_GAME_DIR"]=Path.GetDirectoryName(app.Game);
        start.Environment["LARP_DATA_DIR"]=data;
        start.Environment["LARP_CACHE_DIR"]=cache;
    }

    static void Engine(LocalGameFiles.Installation app,ProcessStartInfo start,bool int8,bool lan){
        var root=Path.GetDirectoryName(app.Engine)!;
        start.Environment["LARP_RT"]="hardware";
        start.Environment["LARP_DLSS_PATH"]=Path.Combine(root,"dlss");
        start.Environment["LARP_STREAMLINE_DIR"]=Path.Combine(root,"streamline");
        if(int8){
            start.Environment["LARP_DLSS_INT8"]="auto-precision";
            start.Environment["LARP_DLSS_INT8_DIR"]=Path.Combine(root,"dlss-int8");
            start.Environment["LARP_DLSS_INT8_FG"]="1";
        }
        if(lan)start.Environment["LARP_MODS_DIR"]=ViceLinkPackage.Mods(app);
        else start.Environment["LARP_NO_MODS"]="1";
    }

    static void Play(LocalGameFiles.Installation app,ProcessStartInfo start,bool int8,bool lan){
        Engine(app,start,int8,lan);
        if(start.ArgumentList.SequenceEqual(new[]{"run",app.Game!,"--execute"})){
            start.ArgumentList.Add("--console");
            start.ArgumentList.Add("series-x");
        }
    }

    internal static void Prepare(LocalGameFiles.Installation app,ProcessStartInfo start){
        EnvironmentFor(app,start,DataDirectory(),CacheDirectory(app));
        Engine(app,start,VodkaSetup.Int8Gpu(),false);
    }

    static bool Command(LocalGameFiles.Installation app,ProcessStartInfo start,string data,string cache,bool int8,bool lan){
        var expected=new ProcessStartInfo();
        expected.Environment.Clear();
        EnvironmentFor(app,expected,data,cache);
        if(start.FileName==app.Engine){
            if(!start.ArgumentList.SequenceEqual(new[]{"run",app.Game!,"--execute","--console","series-x"}))return false;
            Engine(app,expected,int8,lan);
        }else if(start.FileName!=app.Launcher||!start.ArgumentList.SequenceEqual(new[]{"--play"}))return false;
        return expected.Environment.All(p=>start.Environment.TryGetValue(p.Key,out var value)&&value==p.Value)&&
            Overrides.All(key=>!start.Environment.ContainsKey("LARP_"+key)||expected.Environment.ContainsKey("LARP_"+key));
    }

    // Recheck the command and on-disk settings after a long shader warm-up.
    internal static bool Confirmed(LocalGameFiles.Installation app,ProcessStartInfo start,bool lan){
        try{
            var data=DataDirectory();
            var cache=CacheDirectory(app);
            var int8=VodkaSetup.Int8Gpu();
            if(app.Game==null||!Command(app,start,data,cache,int8,lan))return false;
            var text=Read(ConfigPath(app));
            if(text==null)return false;
            var ini=Read(Path.Combine(data,Title,"settings.ini"));
            var expected=Configure(Parse(text),app,data,cache,int8,lan,true);
            return ini!=null&&Settings(ini)==ini&&JsonNode.DeepEquals(Parse(text),Parse(expected));
        }catch(Exception e) when(e is not OutOfMemoryException){return false;}
    }

    internal static string? Apply(LocalGameFiles.Installation app,ProcessStartInfo start,Func<bool> guard,bool lan=false){
        if(app.Game==null)return null;
        try{
            if(!guard())return "declined";
            var file=ConfigPath(app);
            var original=Read(file);
            var profile=Parse(original);
            var data=DataDirectory();
            var ini=Path.Combine(data,Title,"settings.ini");
            var before=Read(ini);
            var direct=start.FileName==app.Engine;
            var play=direct||start.ArgumentList.Contains("--play");
            var int8=VodkaSetup.Int8Gpu();
            var cache=CacheDirectory(app);
            var after=Configure(profile,app,data,cache,int8,lan,play);
            var picture=Settings(before??"");
            Write(ini,before,picture,guard);
            Write(file,original,after,guard);
            if(Read(file)!=after||Read(ini)!=picture||Settings(picture)!=picture||
                Configure(Parse(after),app,data,cache,int8,lan,play)!=after)return "game-profile";
            EnvironmentFor(app,start,data,cache);
            if(direct)Play(app,start,int8,lan);
            return null;
        }catch(OperationCanceledException){return "declined";}
        catch(Exception e) when(e is not OutOfMemoryException){return "game-profile";}
    }
}
