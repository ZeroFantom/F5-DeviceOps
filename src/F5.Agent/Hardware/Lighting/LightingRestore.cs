using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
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
        if(job.Kind==CommandId.RgbMouse)Set("mouse");
        if(OpenRgbMachine.PcWritten(job.Kind,summary)||job.Kind is CommandId.RgbPc or MaintenanceJobs.MsiBoard or MaintenanceJobs.MsiBoth)Set("board");
        if(OpenRgbMachine.RamWritten(job.Kind,summary)||job.Kind is MaintenanceJobs.MsiRam or MaintenanceJobs.MsiBoth||job.Kind==CommandId.RgbPc&&summary.StartsWith("MSI Center · MB и DRAM ·",StringComparison.Ordinal))Set("dram");
        Save(zones);
    }

    // Only the authenticated station policy can authorize restoring a local colour.
    // Charge an attempt before entering vendor code, even if it never returns.
    internal async Task<bool> Run(RgbTargets? targets,Func<bool> ready,Func<string,string,int,Task> apply,Action<string,string?> failed,Action<string> log){
        var zones=Read();
        bool retry=false;
        // A previous OpenRGB result describes the last write only. Retry MSI
        // on every boot, with independent success and failure for each zone.
        foreach(var (key,color) in new[]{("mouse",targets?.Mouse),("board",targets?.Pc),("dram",targets?.Dram)}){
            void Set(Zone value){zones[key]=value;Save(zones);}
            if(color==null){if(zones.Remove(key))Save(zones);continue;}
            if(!MaintenanceJobs.Valid(CommandId.RgbPc,color))continue;
            if(!zones.TryGetValue(key,out var z)||z==null||!string.Equals(z.Color,color,StringComparison.OrdinalIgnoreCase))
                z=new(color,boot,null);
            if(z.Boot!=boot)z=new(color,boot,z.Job);
            if(z.Done||z.Reported)continue;
            if(z.Attempts<3){
                if(!ready())return true;
                Set(z=z with{Attempts=z.Attempts+1});
                try{
                    await apply(key,color,z.Attempts);
                    z=z with{Done=true};
                }catch(Exception e) when(e is not OutOfMemoryException){
                    if(!ready()){Set(z with{Attempts=z.Attempts-1});return true;}
                    log($"RGB · {key} · {z.Attempts}/3 · {e.Message}");
                }
                if(z.Done){Set(z);continue;}
            }
            if(z.Attempts>=3){
                failed("rgb-restore-"+key+"-failed",z.Job);
                Set(z with{Reported=true});
            }else retry=true;
        }
        return retry;
    }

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
            bool ready=true;
            var paused=new LightingRestore(file,Guid.NewGuid());
            for(int i=0;i<4;i++){
                ready=true;
                await paused.Run(new("#FF6000"),()=>ready,(_,_,n)=>{
                    if(n!=1)throw new Exception("Stale attempt");
                    ready=false;
                    throw new IOException("Busy");
                },(_,_)=>throw new Exception("False failure"),_=>throw new Exception("Stale attempt charged"));
            }
            await new LightingRestore(file,next).Run(null,()=>true,Apply,(_,_)=>{},_=>{});
            if(File.ReadAllText(file)!="{}")throw new Exception("Lighting clear");
            var joint=job with{Kind=OpenRgbMachine.Both};
            new LightingRestore(file,first).Remember(joint,"OpenRGB · MB и DRAM · #00A0FF. SDK подтвердил цвет.");
            var restored=new List<string>();
            Task<bool> Reapply(Guid id,RgbTargets targets)=>new LightingRestore(file,id).Run(targets,()=>true,
                (key,_,_)=>{restored.Add(key);return Task.CompletedTask;},(_,_)=>throw new Exception("Unexpected restore failure"),_=>{});
            RgbTargets both=new(job.Color,Dram:job.Color);
            await Reapply(first,both);await Reapply(next,both);await Reapply(next,both);
            if(!restored.SequenceEqual(["board","dram"]))throw new Exception("OpenRGB paired restore");
            restored.Clear();
            await Reapply(Guid.NewGuid(),new(Dram:job.Color));
            if(!restored.SequenceEqual(["dram"]))throw new Exception("Removed board still targeted");
            restored.Clear();
            new LightingRestore(file,first).Remember(job with{Kind=OpenRgbMachine.Ram},"OpenRGB · DRAM · #00A0FF. SDK подтвердил цвет.");
            await Reapply(next,new(Dram:job.Color));
            if(!restored.SequenceEqual(["dram"]))throw new Exception("OpenRGB memory restore");
            restored.Clear();
            new LightingRestore(file,first).Remember(job with{Kind=CommandId.RgbPc},"OpenRGB · MB и DRAM · #00A0FF. SDK подтвердил цвет.");
            await Reapply(next,both);
            if(!restored.SequenceEqual(["board","dram"]))throw new Exception("Restore four-zone routing");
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
    Task? lightingWork;
    RgbTargets? currentTargets;
    async Task RestoreCycle(PollResponse data){
        try{
            await ApplyGHubDefaults(data);
            if(exiting||remoteJobPending||currentTargets!=data.DesiredRgb)return;
            await ResumeKeyboard(data.DesiredRgb?.Keyboard);
            if(exiting||remoteJobPending||currentTargets!=data.DesiredRgb||DateTimeOffset.UtcNow<checkColorsAfter)return;
            checkColorsAfter=DateTimeOffset.UtcNow.AddSeconds(45);
            await RestoreLighting(data.DesiredRgb);
        }catch(OperationCanceledException)when(lifetime.IsCancellationRequested){}
        catch(Exception e)when(e is not OutOfMemoryException){WriteLog("RGB · "+e.Message);journal.Add("rgb-storage-failed");}
    }
    async Task RestoreLighting(RgbTargets? colors){
        var station=cfg?.Id;
        bool Ready()=>LightingPermission(()=>RemoteReady&&active==null&&work==null&&serviceJob==null&&!guest.ActionRunning&&!testing&&!InteractionOpen&&
            !automationOpen&&!desktopJobPending&&!remoteJobPending&&!transferPending&&station==cfg?.Id&&currentTargets==colors&&
            lastHeartbeatSuccess is {} last&&DateTimeOffset.UtcNow-last<TimeSpan.FromSeconds(20))&&Automation.Program.DesktopReady();
        if(!Ready())return;
        localBusy=true;
        try{
            bool applied=false;
            async Task Apply(string key,string color,int attempt){
                if(key!="mouse")applied=true;
                var result=await Task.Run(()=>key=="mouse"?Maintenance.Restore(CommandId.RgbMouse,color,Ready):
                    PcLighting.Apply(key=="board"?MaintenanceJobs.MsiBoard:MaintenanceJobs.MsiRam,color,Ready,lifetime.Token));
                if(result.StartsWith("OpenRGB ·",StringComparison.Ordinal))journal.Add("rgb-openrgb-fallback");
                WriteLog(result);
            }
            var retry=await SavedLights().Run(colors,Ready,Apply,journal.Add,WriteLog);
            if(applied){controllerStarted=true;refreshRgb=true;}
            if(!controllerStarted&&controllerTries<3&&colors?.Pc==null&&colors?.Dram==null&&File.Exists(OpenRgbMachine.PausedFile)&&Ready()){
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
