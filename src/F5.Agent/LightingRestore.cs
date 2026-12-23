using F5.Shared;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace F5.AgentInternal;

// A boot identifier is stable across Agent restarts and wall-clock corrections.
internal sealed class LightingRestore(string path,Guid boot) {
    [DllImport("ntdll.dll")]
    static extern int NtQuerySystemInformation(int type,[Out] byte[] buffer,int length,out int returned);
    internal static Guid BootId(){
        var data=new byte[64];
        if(NtQuerySystemInformation(90,data,data.Length,out var size)!=0||size<16)
            throw new IOException("Windows boot identifier unavailable");
        return new Guid(data.AsSpan(0,16));
    }
    internal record Zone(string Color,Guid Boot,string? Job,int Attempts=0,bool Done=false,bool Reported=false);
    Dictionary<string,Zone> Read()=>File.Exists(path)
        ?JsonSerializer.Deserialize<Dictionary<string,Zone>>(File.ReadAllBytes(path))??new():new();
    void Save(Dictionary<string,Zone> zones){
        var tmp=path+"."+Guid.NewGuid().ToString("N");
        try{
            File.WriteAllBytes(tmp,JsonSerializer.SerializeToUtf8Bytes(zones));
            File.Move(tmp,path,true);
        }finally{File.Delete(tmp);}
    }

    internal void Remember(Job job,string summary){
        var zones=Read();
        void Set(string key)=>zones[key]=new(job.Color!,boot,job.Id,Done:true);
        if(job.Kind=="rgb-mouse")Set("mouse");
        if(OpenRgbMachine.PcWritten(job.Kind,summary)||job.Kind is "rgb-pc" or MaintenanceJobs.MsiBoard or MaintenanceJobs.MsiBoth)Set("board");
        if(OpenRgbMachine.RamWritten(job.Kind,summary)||job.Kind is MaintenanceJobs.MsiRam or MaintenanceJobs.MsiBoth||job.Kind=="rgb-pc"&&summary.StartsWith("MSI Center · MB и DRAM ·",StringComparison.Ordinal))Set("dram");
        Save(zones);
    }

    // Only the authenticated station policy can authorize restoring a local colour.
    // Charge an attempt before entering vendor code, even if it never returns.
    internal async Task<bool> Run(RgbTargets? targets,Func<bool> ready,Func<string,string,int,Task> apply,Action<string,string?> failed,Action<string> log){
        var zones=Read();
        bool retry=false;
        foreach(var (key,color) in new[]{("mouse",targets?.Mouse),("board",targets?.Pc),("dram",targets?.Dram)}){
            if(color==null){if(zones.Remove(key))Save(zones);continue;}
            if(!MaintenanceJobs.Valid("rgb-pc",color))continue;
            if(!zones.TryGetValue(key,out var z)||z==null||!string.Equals(z.Color,color,StringComparison.OrdinalIgnoreCase))
                z=new(color,boot,null);
            if(z.Boot!=boot)z=new(color,boot,z.Job);
            if(z.Done||z.Reported)continue;
            if(z.Attempts<3){
                if(!ready())return true;
                zones[key]=z=z with{Attempts=z.Attempts+1};
                Save(zones);
                try{
                    await apply(key,color,z.Attempts);
                    zones[key]=z with{Done=true};
                }catch(Exception e) when(e is not OutOfMemoryException){
                    log($"RGB · {key} · {z.Attempts}/3 · {e.Message}");
                }
                if(zones[key].Done){Save(zones);continue;}
            }
            if(z.Attempts>=3){
                failed("rgb-restore-"+key+"-failed",z.Job);
                zones[key]=z with{Reported=true};
                Save(zones);
            }else retry=true;
        }
        return retry;
    }

    internal static bool UseOpen(string key,int attempt,bool preferred,bool installed)=>
        key is "board" or "dram"&&(preferred||attempt>1&&installed);

    internal static async Task SelfTest(){
        if(OperatingSystem.IsWindows()&&(BootId()==Guid.Empty||BootId()!=BootId()))throw new Exception("Windows boot identifier");
        var file=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".json");
        try{
            var first=Guid.NewGuid();var next=Guid.NewGuid();
            var job=new Job(Guid.NewGuid().ToString("N"),MaintenanceJobs.MsiBoard,DateTimeOffset.UtcNow,Color:"#00A0FF");
            new LightingRestore(file,first).Remember(job,"");
            int board=0,mouse=0,errors=0;
            Task Apply(string zone,string color,int attempt){
                if(zone=="board"){board++;throw new IOException();}
                mouse++;return Task.CompletedTask;
            }
            Task<bool> Run(Guid id)=>new LightingRestore(file,id).Run(new(job.Color,"#112233"),()=>true,Apply,
                (code,source)=>{if(code=="rgb-restore-board-failed"&&source==job.Id)errors++;},_=>{});
            await Run(first);
            if(board!=0||mouse!=1)throw new Exception("Lighting reapplied on same boot");
            for(int i=0;i<5;i++)await Run(next);
            if(board!=3||mouse!=2||errors!=1)throw new Exception("Lighting restore retry budget");
            if(UseOpen("mouse",3,true,true)||UseOpen("board",1,false,true)||!UseOpen("dram",2,false,true)||
                !UseOpen("board",1,true,true)||UseOpen("board",2,false,false))throw new Exception("Lighting fallback routing");
            var boot=Guid.NewGuid();var attempts=new List<int>();bool saved=false;
            Task Fallback(string zone,string color,int attempt){
                attempts.Add(attempt);
                if(!UseOpen(zone,attempt,saved,true))throw new IOException("MSI not ready");
                saved=true;return Task.CompletedTask;
            }
            for(int i=0;i<4;i++)await new LightingRestore(file,boot).Run(new("#FF6000"),()=>true,Fallback,(_,_)=>throw new Exception("False failure"),_=>{});
            if(!attempts.SequenceEqual([1,2])||!saved)throw new Exception("MSI to OpenRGB recovery");
            await new LightingRestore(file,Guid.NewGuid()).Run(new("#FF6000"),()=>true,Fallback,(_,_)=>throw new Exception("Restore failed"),_=>{});
            if(!attempts.SequenceEqual([1,2,1]))throw new Exception("Remembered OpenRGB not tried first");
            await new LightingRestore(file,next).Run(null,()=>true,Apply,(_,_)=>{},_=>{});
            if(File.ReadAllText(file)!="{}")throw new Exception("Lighting clear");
            Console.WriteLine("PASS: lighting boot recovery, retry cap, event and reset");
        }finally{File.Delete(file);}
    }
}

internal sealed partial class LocalWindow {
    LightingRestore? savedLights;
    string? lightingStation;
    LightingRestore SavedLights(){
        var id=cfg!.Id;
        if(!Guid.TryParseExact(id,"N",out _))throw new InvalidDataException();
        if(savedLights==null||lightingStation!=id){
            savedLights=new(Path.Combine(folder,"lighting-"+id+".json"),LightingRestore.BootId());
            lightingStation=id;
        }
        return savedLights;
    }
    bool controllerStarted;
    int controllerTries;
    async Task RestoreLighting(RgbTargets? colors){
        bool Ready()=>LightingPermission(()=>RemoteReady&&active==null&&serviceJob==null&&!guest.ActionRunning&&!testing&&!InteractionOpen&&
            !automationOpen&&!desktopJobPending)&&Automation.Program.DesktopReady()&&!GuestResources.GameRunning();
        if(!Ready())return;
        localBusy=true;
        try{
            async Task Apply(string key,string color,int attempt){
                if(key=="mouse"){await Maintenance.Restore("rgb-mouse",color,Ready);return;}
                var previous=PcLighting.PreferredOpen;
                var open=LightingRestore.UseOpen(key,attempt,previous,OpenRgbMachine.Installed());
                var kind=open?OpenRgbMachine.Command:key=="board"?MaintenanceJobs.MsiBoard:MaintenanceJobs.MsiRam;
                var scope=key=="dram"?"dram":previous&&PcLighting.WholeCase?"case":"board";
                var result=await PcLighting.Apply(kind,color,Ready,lifetime.Token,scope);
                if(open&&!previous)journal.Add("rgb-openrgb-fallback");
                WriteLog(result);
            }
            bool applied=false;
            var retry=await SavedLights().Run(colors,Ready,(k,c,n)=>{
                if(k!="mouse")applied=true;
                return Task.Run(()=>Apply(k,c,n));
            },journal.Add,WriteLog);
            if(applied){controllerStarted=true;refreshRgb=true;}
            if(!controllerStarted&&controllerTries<3&&Ready()){
                controllerTries++;
                try{
                    await Task.Run(()=>PcLighting.Boot(Ready,lifetime.Token));
                    controllerStarted=true;refreshRgb=true;
                }catch(Exception e) when(e is not OutOfMemoryException){
                    WriteLog("RGB · "+e.Message);
                    if(controllerTries==3)journal.Add("rgb-switch-failed");else retry=true;
                }
            }
            if(retry)checkColorsAfter=DateTimeOffset.UtcNow.AddSeconds(4);
        }catch(Exception e){WriteLog("RGB · "+e.Message);journal.Add("rgb-storage-failed");}
        finally{localBusy=false;}
    }
}
