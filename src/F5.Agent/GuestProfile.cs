using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Globalization;
using System.Text;
using F5.Shared;
namespace F5.AgentInternal;

internal sealed record GuestProfile(string Name,int Context,int Output,int Fragments,int Ttl,int MinimumRamMiB,int StopRamMiB,int QuestionChars,bool Gaming,string Model="qwen2.5-1.5b-instruct",int Input=0,string? LoadKey=null) {
    internal static readonly GuestProfile Game=new("Gaming",2048,128,2,30,5120,3584,240,true);
    internal static readonly GuestProfile Desktop=new("Desktop",4096,384,6,90,4096,2560,500,false);
    internal static GuestProfile Select(bool game,AiResourceProfile? policy=null){
        if(game)return Game;
        if(!AiResourceProfiles.Valid(policy))return Desktop;
        return policy!.Key switch{
            "economy"=>new("Economy",policy.Context,policy.Output,2,30,5120,3584,240,false,policy.Model,policy.Input),
            "balanced"=>Desktop, // Research-only Qwen2.5 3B is not enabled for commercial use.
            "enhanced"=>new("Enhanced",policy.Context,policy.Output,12,60,12288,8192,800,false,policy.Model,policy.Input),
            _=>Desktop with{Input=policy.Input}
        };
    }
    internal bool CanLoad(long freeMiB)=>freeMiB>=MinimumRamMiB;
    internal bool MustStop(long freeMiB)=>freeMiB<StopRamMiB;
    internal string Gpu(long freeMiB)=>!Gaming&&freeMiB>=4096?"max":"off";
    // Conservative UTF-8 byte estimate, not the actual Qwen tokenizer.
    internal int InputBudget(int output,int reserve=128)=>Math.Min(Context-output-reserve,Input>0?Input:Context);
    internal bool Fits(string system,string input,int output,int reserve=128)=>output>0&&
        (long)Encoding.UTF8.GetByteCount(system)+Encoding.UTF8.GetByteCount(input)<=InputBudget(output,reserve);
    internal static string SupportInput(string question,IEnumerable<string> fragments)=>"Материалы:\n"+string.Join("\n\n",fragments)+"\n\nВопрос: "+question;
    internal string[] Fit(string system,string question,IEnumerable<string> ranked){
        int remaining=InputBudget(Output)-Encoding.UTF8.GetByteCount(system)-Encoding.UTF8.GetByteCount(SupportInput(question,[]));
        var selected=new List<string>();
        foreach(var fragment in ranked){if(selected.Count>=Fragments)break;int bytes=Encoding.UTF8.GetByteCount(fragment)+4;if(bytes>remaining)continue;selected.Add(fragment);remaining-=bytes;}
        return selected.ToArray();
    }
    internal static int SelfTest(){
        void Assert(bool condition){if(!condition)throw new InvalidOperationException("Guest profile contract failed");}
        Assert(Select(true)==Game&&Select(false)==Desktop);
        Assert(Game.Context==2048&&Game.Output==128&&Game.Ttl==30&&Game.Gpu(99999)=="off");
        Assert(Desktop.Context==4096&&Desktop.Output==384&&Desktop.Ttl==90&&Desktop.Gpu(4095)=="off"&&Desktop.Gpu(4096)=="max");
        Assert(!Game.CanLoad(5119)&&Game.CanLoad(5120)&&!Desktop.CanLoad(4095)&&Desktop.CanLoad(4096));
        Assert(Game.MustStop(3583)&&!Game.MustStop(3584)&&Desktop.MustStop(2559));
        Assert(Game.Fit("sys","question",Enumerable.Repeat("фрагмент",10)).Length==2);
        Assert(Desktop.Fit("sys","question",Enumerable.Repeat("фрагмент",10)).Length==6);
        Assert(Game.Fit("sys","question",[new string('я',3000)]).Length==0);
        Assert(Select(false,AiResourceProfiles.Enhanced).Model==AiResourceProfiles.Enhanced.Model&&Select(false,AiResourceProfiles.Enhanced).Context==8192&&Select(true,AiResourceProfiles.Enhanced)==Game);
        Assert(Select(false,AiResourceProfiles.Balanced)==Desktop);
        Assert(Select(false,AiResourceProfiles.Economy).Output==128&&Select(false,AiResourceProfiles.Economy with{Context=99999})==Desktop);
        Assert(Game.InputBudget(128)==1792&&Desktop.InputBudget(384)==3584);
        Assert(Desktop.Fits("sys",new string('x',3581),384)&&!Desktop.Fits("sys",new string('x',3582),384));
        Assert(!(Desktop with{Input=100}).Fits("sys",new string('я',50),64));
        foreach(var p in new[]{Game,Desktop,Select(false,AiResourceProfiles.Enhanced)}){
            var fragments=p.Fit(GuestPrompt.System,"Правила посещения",Enumerable.Repeat("Правила клуба: уточните у администратора.",20));
            Assert(fragments.Length>0&&p.Fits(GuestPrompt.System,SupportInput("Правила посещения",fragments),p.Output));
            Console.WriteLine($"AI budget {p.Name}: context={p.Context}, output={p.Output}, estimated-input-bytes={p.InputBudget(p.Output)}, system-bytes={Encoding.UTF8.GetByteCount(GuestPrompt.System)}, selected-fixture-fragments={fragments.Length}");
        }
        GuestGameLibrary.SelfTest();MinecraftProbe.SelfTest().GetAwaiter().GetResult();GuestModel.AdaptiveSelfTest();GuestPrompt.SelfTest();GuestAiAudit.SelfTest();GuestPlanner.SelfTest();GuestAudio.SelfTest();GuestDisplay.SelfTest();GuestDisplayPreview.SelfTest();GuestPeripheral.SelfTest();GuestGameHubCatalog.SelfTest();GuestMouseTuning.SelfTest();PeripheralTestCounters.SelfTest();MicrophoneSignalCheck.SelfTest();PeripheralDescriptorProbe.SelfTest();PeripheralGuidedChecks.SelfTest();GuestWindowExplorer.SelfTest();GuestTimer.SelfTest();GuestFloating.SelfTest();
        if(!GuestExperience.NoticeAllowed("center",false)||GuestExperience.NoticeAllowed("toast",false)||!GuestExperience.NoticeAllowed("toast",true)||GuestExperience.NoticeAllowed("unknown",true))throw new InvalidOperationException("Guest notification display policy failed");
        GuestMcp.SelfTest().GetAwaiter().GetResult();
        Console.WriteLine("PASS: guest confidentiality and response policy");
        Console.WriteLine("PASS: guest profile switching, RAM/VRAM thresholds, output and context budget");return 0;
    }
}

internal static class GuestResources {
    [StructLayout(LayoutKind.Sequential)] struct MemoryStatus {public uint Length,Load;public ulong Total,Available,TotalPage,AvailablePage,TotalVirtual,AvailableVirtual,AvailableExtended;}
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] static extern bool GlobalMemoryStatusEx(ref MemoryStatus value);
    internal static long FreeRamMiB(){if(!OperatingSystem.IsWindows())return 0;var m=new MemoryStatus{Length=(uint)Marshal.SizeOf<MemoryStatus>()};return GlobalMemoryStatusEx(ref m)?(long)(m.Available/1048576):0;}
    internal static async Task<long> FreeVramMiB(CancellationToken ct){
        // No PATH lookup or untrusted executable. Only installed NVIDIA utility.
        var candidates=new[]{Path.Combine(Environment.SystemDirectory,"nvidia-smi.exe"),Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"NVIDIA Corporation","NVSMI","nvidia-smi.exe")};
        var exe=candidates.FirstOrDefault(File.Exists);if(exe==null)return 0;
        try{
            var info=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};info.ArgumentList.Add("--query-gpu=memory.free");info.ArgumentList.Add("--format=csv,noheader,nounits");
            using var p=Process.Start(info);if(p==null)return 0;using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);limit.CancelAfter(TimeSpan.FromSeconds(3));
            try{var output=p.StandardOutput.ReadToEndAsync(limit.Token);var errors=p.StandardError.ReadToEndAsync(limit.Token);await p.WaitForExitAsync(limit.Token);var lines=(await output).Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);await errors;
                // Multiple GPUs: no assumptions about LM Studio's device selection; use CPU fallback.
                return p.ExitCode==0&&lines.Length==1&&long.TryParse(lines[0].Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out var free)?Math.Max(0,free):0;
            }catch{try{if(!p.HasExited)p.Kill(true);}catch{}ct.ThrowIfCancellationRequested();return 0;}
        }catch(OperationCanceledException){throw;}catch{return 0;}
    }
    // Local, same-session game process names. No process data goes to the server.
    // Unknown games in the foreground still hide the desktop widget.
    static readonly HashSet<string> Games=new(StringComparer.OrdinalIgnoreCase) {
        "cs2","csgo","hl","cstrike","portal2","stardew valley","terraria","dota2","valorant-win64-shipping","league of legends","fortniteclient-win64-shipping","r5apex","overwatch","overwatch2","tslgame","gta5","gta5_enhanced","gta5_legacy","rdr2","rainbowsix","rainbowsix_dx11","rainbowsix_vulkan","rocketleague","rustclient","eldenring","deadbydaylight-win64-shipping","warframe.x64","cod","cod23","cod22","modernwarfare","bf2042","bf6","thefinals","discovery","marvel-win64-shipping","minecraft.windows","javaw","fivem","robloxplayerbeta","worldoftanks","worldofwarships","aces","warhammer3","helldivers2","destiny2","palworld-win64-shipping","pathofexile","pathofexilesteam","pathofexile2","fc25","fc26","efootball","dayz_x64","arma3_x64","escapeFromTarkov","huntgame","chivalry2-win64-shipping","remnant2-win64-shipping","tekkenpolaris-win64-shipping","streetfighter6"
    };
    internal static bool KnownForegroundGame(string name)=>!name.Equals("javaw",StringComparison.OrdinalIgnoreCase)&&Games.Contains(name);
    internal static bool GameRunning(){
        try{using var current=Process.GetCurrentProcess();int session=current.SessionId;
            var processes=Process.GetProcesses();try{foreach(var p in processes){try{if(p.SessionId==session&&Games.Contains(p.ProcessName))return true;}catch{}}}finally{foreach(var p in processes)p.Dispose();}
            return false;
        }catch{return true;} // unknown state: conservative profile
    }
}
