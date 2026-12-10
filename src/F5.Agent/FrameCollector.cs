using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using F5.Shared;

// Opt-in, bounded capture of the foreground game's Present() intervals.
// Never download tools, elevate, inject, capture input, or save raw CSV.
sealed class FrameCollector {
    sealed record Capture(string Name,(int Pid,long Started) Key,long At,FrameSample? Sample);
    Task<Capture>? pending;
    long last=long.MinValue;
    bool discarded;
    internal void Reset(){discarded=true;}
    internal FrameSample? Poll(string? name,(int Pid,long Started) key){
        var now=Environment.TickCount64;
        if(name==null)Reset();
        FrameSample? result=null;
        if(pending is {IsCompleted:true} done){
            if(!discarded&&done.IsCompletedSuccessfully&&done.Result.Name==name&&done.Result.Key==key&&now-done.Result.At is >=0 and <=25000)
                result=done.Result.Sample;
            pending=null;
        }
        if(name!=null&&key.Pid>0&&pending==null&&(last==long.MinValue||now-last>=60000)){
            last=now;discarded=false;pending=Task.Run(()=>Measure(name,key));
        }
        return result;
    }
    static bool Same((int Pid,long Started) key){
        try{using var p=Process.GetProcessById(key.Pid);return p.StartTime.ToUniversalTime().Ticks==key.Started;}catch{return false;}
    }
    static async Task<Capture> Measure(string name,(int Pid,long Started) key){
        FrameSample? sample=null;
        try{
            var marker=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"F5-DeviceOps","agent","presentmon.enabled");
            var directory=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Tools");
            var exe=Path.Combine(directory,"PresentMon.exe");var checksum=Path.Combine(directory,"PresentMon.sha256");
            if(!File.Exists(marker)||!File.Exists(exe)||!File.Exists(checksum)||!Same(key))return new(name,key,Environment.TickCount64,null);
            foreach(var path in new[]{directory,exe,checksum})if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)return new(name,key,Environment.TickCount64,null);
            using var hashFile=new FileStream(checksum,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(hashFile.Length is <64 or >128)return new(name,key,Environment.TickCount64,null);
            using var hashReader=new StreamReader(hashFile);var expected=hashReader.ReadToEnd().Trim();
            using var binary=new FileStream(exe,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(expected.Length!=64||!Convert.ToHexString(SHA256.HashData(binary)).Equals(expected,StringComparison.OrdinalIgnoreCase))return new(name,key,Environment.TickCount64,null);
            var psi=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,WorkingDirectory=directory};
            foreach(var arg in new[]{"--process_id",key.Pid.ToString(CultureInfo.InvariantCulture),"--timed","8","--terminate_after_timed","--terminate_on_proc_exit","--output_stdout","--no_console_stats","--v1_metrics","--no_track_gpu","--no_track_input","--no_track_display","--session_name","F5-"+Guid.NewGuid().ToString("N")})psi.ArgumentList.Add(arg);
            using var process=Process.Start(psi);if(process==null)return new(name,key,Environment.TickCount64,null);
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(18));
            try{
                var lines=new List<string>();
                // Bound both row count and line size. Only an administrator-pinned binary is launched.
                while(await process.StandardOutput.ReadLineAsync(deadline.Token) is {} line){
                    if(line.Length>4096||lines.Count>=20000)throw new InvalidDataException("PresentMon output limit");
                    lines.Add(line);
                }
                await process.WaitForExitAsync(deadline.Token);
                if(process.ExitCode==0&&Same(key))sample=Parse(lines,key.Pid,name);
            }finally{
                if(!process.HasExited){try{process.Kill(entireProcessTree:true);}catch{}}
            }
        }catch{/* No samples for unsupported ETW access, absent tool or failed capture. */}
        return new(name,key,Environment.TickCount64,sample);
    }
    internal static FrameSample? Parse(IEnumerable<string> lines,int pid,string name){
        var groups=new Dictionary<string,List<double>>(StringComparer.Ordinal);
        int processIndex=-1,chainIndex=-1,timeIndex=-1,count=0;
        foreach(var line in lines){
            if(line.Length>4096||++count>20000)return null;
            var cols=line.Split(',').Select(x=>x.Trim().Trim('"')).ToArray();
            if(processIndex<0){
                processIndex=Array.FindIndex(cols,x=>x.Equals("ProcessID",StringComparison.OrdinalIgnoreCase));
                chainIndex=Array.FindIndex(cols,x=>x.Equals("SwapChainAddress",StringComparison.OrdinalIgnoreCase));
                timeIndex=Array.FindIndex(cols,x=>x.Equals("MsBetweenPresents",StringComparison.OrdinalIgnoreCase));
                if(processIndex<0||chainIndex<0||timeIndex<0){processIndex=-1;continue;}
                continue;
            }
            if(cols.Length<=Math.Max(processIndex,Math.Max(chainIndex,timeIndex))||!int.TryParse(cols[processIndex],out var id)||id!=pid)continue;
            if(!double.TryParse(cols[timeIndex],NumberStyles.Float,CultureInfo.InvariantCulture,out var ms)||!double.IsFinite(ms)||ms<0.1||ms>10000)continue;
            var chain=cols[chainIndex];if(chain.Length is <1 or >64)continue;
            if(!groups.TryGetValue(chain,out var list)){if(groups.Count>=64)return null;groups[chain]=list=new();}
            list.Add(ms);
        }
        var frames=groups.OrderByDescending(g=>g.Value.Count).ThenBy(g=>g.Key,StringComparer.Ordinal).FirstOrDefault().Value;
        if(frames==null||frames.Count<100||frames.Sum()<2000)return null;
        frames.Sort();
        var n=frames.Count;var mean=frames.Average();
        double Low(double fraction)=>1000/frames.Skip(n-(int)Math.Ceiling(n*fraction)).Average();
        var sample=new FrameSample(name,n,mean,frames[(int)Math.Ceiling(n*0.99)-1],Low(0.01),n>=1000?Low(0.001):null);
        return UsageCatalog.ValidFrame(sample)?sample:null;
    }
    internal static void SelfTest(){
        var lines=new List<string>{"Application,ProcessID,SwapChainAddress,MsBetweenPresents"};
        for(var i=0;i<1000;i++)lines.Add("cs2.exe,42,0x1,"+(i<10?"40":"10"));
        for(var i=0;i<500;i++)lines.Add("cs2.exe,42,0x2,1");
        lines.Add("other.exe,99,0x1,1000");
        var x=Parse(lines,42,"cs2");
        if(x==null||x.Frames!=1000||Math.Abs(x.MeanFrameMs-10.3)>0.001||x.Low1Fps!=25||x.Low01Fps!=25||Parse(lines,99,"cs2")!=null)
            throw new Exception("PresentMon CSV and slow-frame metrics");
        var shortCapture=Parse(lines.Take(501),42,"cs2");
        if(shortCapture==null||shortCapture.Low01Fps!=null)throw new Exception("Insufficient 0.1% low sample");
    }
}
