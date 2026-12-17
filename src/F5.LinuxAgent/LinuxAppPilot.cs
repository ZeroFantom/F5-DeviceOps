using F5.Shared;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace F5.LinuxAgent;

/// <summary>Local, unprivileged application navigation. No arbitrary selectors, URLs, input or commands.</summary>
internal static class LinuxAppPilot
{
    internal sealed record Item(int Id,string Caption,string Kind,bool Selected,string Fingerprint);
    internal sealed record Snapshot(string Kind,string Window,Item[] Items);
    sealed record Request(int Parent,string Kind,Snapshot? Previous,int Id);
    sealed record Reply(string State,Snapshot? View=null);
    sealed record Grant(long Until,Item[] Items);
    static readonly ConditionalWeakTable<Snapshot,Grant> Active=new();
    static readonly Regex Audio=new(@"\b(?:pulse[ -]?audio|pavucontrol|регулятор\w* громкости|микшер\w*(?: громкости)?|окн[оеа] звука)\b",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase,TimeSpan.FromMilliseconds(50));
    static readonly Regex Steam=new(@"\b(?:steam|стим[еа]?)\b",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase,TimeSpan.FromMilliseconds(50));
    internal static string? Kind(string query)
    {
        if(query.Length>512||query.Any(char.IsControl))return null;
        try{
            bool steam=Steam.IsMatch(query),audio=Audio.IsMatch(query);
            return steam==audio?null:steam?"steam":"audio";
        }catch(RegexMatchTimeoutException){return null;}
    }
    internal static string Label(string kind)=>kind switch{"audio"=>"PulseAudio (pavucontrol)","steam"=>"Steam",_=>""};
    static readonly string[] AudioPages=["Playback","Recording","Output Devices","Input Devices","Configuration","Проигрывание","Воспроизведение","Запись","Устройства вывода","Устройства ввода","Конфигурация"];
    static readonly string[] SteamPages=["Library","Downloads","Controller","Interface","Библиотека","Загрузки","Контроллер","Интерфейс"];
    internal static string? PublicName(string kind,string type,string? name)
    {
        if(type is not ("tab" or "button")||kind=="audio"&&type!="tab")return null;
        string[] labels=kind switch{"audio"=>AudioPages,"steam"=>SteamPages,_=>[]};
        return labels.FirstOrDefault(x=>x.Equals(name,StringComparison.OrdinalIgnoreCase));
    }
    internal static string Digest(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    static bool Valid(Snapshot view)=>Label(view.Kind)!=""&&view.Window.Length==64&&view.Items.Length is >0 and <=16&&
        view.Items.All(x=>x.Fingerprint.Length==64&&x.Caption==PublicName(view.Kind,x.Kind,x.Caption))&&
        view.Items.Select(x=>x.Id).SequenceEqual(Enumerable.Range(1,view.Items.Length))&&
        view.Items.Select(x=>x.Caption).Distinct(StringComparer.OrdinalIgnoreCase).Count()==view.Items.Length;
    internal static bool Matches(Snapshot old,Snapshot fresh,int id)=>Valid(old)&&old.Kind==fresh.Kind&&
        old.Window==fresh.Window&&old.Items.SequenceEqual(fresh.Items)&&old.Items.Any(x=>x.Id==id&&!x.Selected);
    static bool Take(Snapshot view,int id)
    {
        lock(Active){
            if(!Active.TryGetValue(view,out var grant)||!Active.Remove(view))return false;
            return Environment.TickCount64<grant.Until&&view.Items.SequenceEqual(grant.Items)&&Matches(view,view,id);
        }
    }

    internal static async Task<Snapshot?> InspectAsync(string kind,CancellationToken ct)
    {
        if(Label(kind)=="")return null;
        var answer=await Exchange(new(Environment.ProcessId,kind,null,0),ct);
        if(answer is not {State:"view",View:{} view}||view.Kind!=kind||!Valid(view))return null;
        Active.Add(view,new(Environment.TickCount64+90_000,[..view.Items]));
        return view;
    }

    // One approval consumes its snapshot, including on failure or cancellation.
    internal static async Task<string> InvokeAsync(Snapshot view,int id,CancellationToken ct)
    {
        if(!Take(view,id))return "Выбор устарел. Повторите запрос в чате.";
        var answer=await Exchange(new(Environment.ProcessId,view.Kind,view,id),ct);
        return answer?.State switch {
            "selected"=>"Открыт раздел «"+view.Items[id-1].Caption+"».",
            "changed"=>"Окно или набор кнопок изменился. Нажатия не было.",
            _=>"Переход не подтверждён. Проверьте окно приложения. Повторного нажатия не было."
        };
    }

    static async Task<Reply?> Exchange(Request request,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(!OperatingSystem.IsLinux()||Environment.ProcessPath is not {} exe)return null;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(16));
        var token=limit.Token;
        try{
            var info=new ProcessStartInfo(exe){UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true};
            if(Path.GetFileName(exe)=="dotnet")info.ArgumentList.Add(Path.GetFullPath(Environment.GetCommandLineArgs()[0]));
            info.ArgumentList.Add("--atspi-worker");
            using var child=Process.Start(info)??throw new IOException();
            try{
                using var stop=token.Register(()=>{try{if(!child.HasExited)child.Kill();}catch{}});
                var input=child.StandardInput.BaseStream;
                var output=child.StandardOutput.BaseStream;
                await LocalTransport.Write(input,request,token);
                var result=await LocalTransport.Read<Reply>(output,token);
                if(request.Previous is {} previous){
                    if(result is {State:"changed",View:null})return result;
                    if(result is not {State:"ready",View:{} fresh}||!Matches(previous,fresh,request.Id))return null;
                    token.ThrowIfCancellationRequested();
                    await LocalTransport.Write(input,true,token);
                    result=await LocalTransport.Read<Reply>(output,token);
                    if(result.View!=null||result.State is not ("changed" or "selected" or "unconfirmed"))return null;
                }
                await child.WaitForExitAsync(token);
                token.ThrowIfCancellationRequested();
                return child.ExitCode==0?result:null;
            }finally{
                if(!child.HasExited){child.Kill();await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2));}
            }
        }catch(Exception e) when(e is IOException or InvalidOperationException or OperationCanceledException or TimeoutException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException){
            ct.ThrowIfCancellationRequested();return null;
        }
    }

    [DllImport("libc")] static extern int getppid();
    [DllImport("libc")] static extern uint geteuid();
    [DllImport("libc")] static extern uint getuid();
    static bool LocalDesktop()
    {
        var address=Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS")??"";
        var display=Environment.GetEnvironmentVariable("DISPLAY")??"";
        var bus=Environment.GetEnvironmentVariable("AT_SPI_BUS_ADDRESS")??"";
        return geteuid()!=0&&geteuid()==getuid()&&Regex.IsMatch(display,@"^:[0-9]+(?:\.[0-9]+)?$")&&
            address.StartsWith("unix:",StringComparison.Ordinal)&&!address.Contains(';')&&
            (bus==""||bus.StartsWith("unix:",StringComparison.Ordinal)&&!bus.Contains(';'));
    }

    // Only the direct F5 parent can submit a request over the inherited anonymous pipes.
    internal static int Worker()
    {
        try{
            if(!Console.IsInputRedirected||!Console.IsOutputRedirected||!LocalDesktop())return 2;
            var parent=getppid();
            if(parent<=1||new FileInfo($"/proc/{parent}/exe").LinkTarget!=Environment.ProcessPath)return 2;
            if(Path.GetFileName(Environment.ProcessPath)=="dotnet"){
                var command=File.ReadAllText($"/proc/{parent}/cmdline").Split('\0');
                if(command.Length<2||Path.GetFullPath(command[1])!=Path.GetFullPath(Environment.GetCommandLineArgs()[0]))return 2;
            }
            using var timer=new Timer(_=>Environment.Exit(124),null,15_000,Timeout.Infinite);
            using var input=Console.OpenStandardInput();
            using var output=Console.OpenStandardOutput();
            T Receive<T>()=>LocalTransport.Read<T>(input,CancellationToken.None).GetAwaiter().GetResult();
            void Send(Reply reply)=>LocalTransport.Write(output,reply,CancellationToken.None).GetAwaiter().GetResult();
            var job=Receive<Request>();
            if(job.Parent!=parent||Label(job.Kind)==""||getppid()!=parent)return 2;
            if(job.Previous==null&&job.Id==0){
                using var view=AtSpiNavigation.Read(job.Kind,10_000);
                Send(new("view",view?.View));return 0;
            }
            if(job.Previous is not {} old||old.Kind!=job.Kind||!Matches(old,old,job.Id))return 2;
            using var current=AtSpiNavigation.Read(job.Kind,6_000);
            if(current==null||!Matches(old,current.View,job.Id)){Send(new("changed"));return 0;}
            Send(new("ready",current.View));
            if(!Receive<bool>()||getppid()!=parent)return 2;
            using var final=AtSpiNavigation.Read(job.Kind,0);
            if(final==null||!Matches(old,final.View,job.Id)||getppid()!=parent){Send(new("changed"));return 0;}
            Send(new(AtSpiNavigation.Activate(final,job.Id)?"selected":"unconfirmed"));return 0;
        }catch{return 3;}
    }

    internal static void SelfTest()
    {
        static void Check(bool ok){if(!ok)throw new InvalidOperationException("Linux app navigation contract");}
        Check(Kind("Покажи вкладки в окне звука")=="audio"&&Kind("В Steam открой библиотеку")=="steam"&&Kind("Steam и микшер")==null);
        Check(PublicName("audio","button","Recording")==null&&PublicName("steam","button","Удалить")==null&&PublicName("audio","tab","Пароль")==null);
        var item=new Item(1,"Recording","tab",false,Digest("record"));
        var view=new Snapshot("audio",Digest("window"),[item]);
        Check(Matches(view,view,1)&&!Matches(view,view,2)&&!Take(view,1));
        foreach(var stale in new[]{view with{Window=Digest("new")},view with{Items=[item with{Selected=true}]},
            view with{Items=[item,item with{Id=2}]},view with{Items=[item with{Fingerprint=Digest("other")}]}})
            Check(!Matches(stale,view,1)&&!Matches(view,stale,1));
        Active.Add(view,new(Environment.TickCount64+5_000,[item]));
        Check(Take(view,1)&&!Take(view,1));
        AtSpiNavigation.SelfTest();
    }
}
