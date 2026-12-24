using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace F5.AgentInternal.Automation;

internal static partial class Program {
    // Only the built-in driver workflow sees versioned extractor titles. The recorded
    // scenario allowlist, installer hash/signature checks and Windows elevation stay separate.
    static partial class NvidiaExtraction {
        const string Kind=CommandId.UpdateNvidiaDriver;
        const string Prompt="Specify the folder where the driver files are to be saved.";
        const string Label="Extraction path:";
        static readonly string[] Prompts=[
            Prompt,"Укажите папку, в которую будут сохранены файлы драйвера.",
            "Укажите папку, в которой будут сохранены файлы драйвера.",
            "Укажите папку, где будут сохранены файлы драйвера.",
            "Укажите папку для сохранения файлов драйвера."
        ];
        static readonly string[] Labels=[Label,"Путь распаковки:","Путь для распаковки:","Путь извлечения:","Путь для извлечения:"];
        static readonly string[] OtherButtons=["","...","…","Browse","Browse...","Browse…","Обзор","Обзор...","Обзор…",
            "Close","Закрыть","Minimize","Свернуть","Maximize","Развернуть"];
        internal enum Result { Absent, Review, Consent, Ready, Invoked }
        readonly record struct Item(ControlType Type,string Name,string Id,int Pid,bool Enabled);
        sealed record Candidate(AutomationElement Window,AutomationElement Field,AutomationElement Button,
            int Pid,string Title,string Path);

        internal static bool PackageTitle(string kind,string? title)=>kind==Kind&&title is {Length:<=100}&&
            Regex.IsMatch(title,@"\ANVIDIA (?:Display|Graphics) Driver v[0-9]{3}\.[0-9]{2} - (?:International|English) Package\z",
                RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

        static bool DefaultPath(string? windows,string? path){
            if(string.IsNullOrEmpty(windows)||string.IsNullOrEmpty(path))return false;
            var prefix=windows+@"\Temp\";
            return path.Length==prefix.Length+36&&path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)&&
                Guid.TryParseExact(path.AsSpan(prefix.Length),"D",out var id)&&id!=Guid.Empty&&
                path.AsSpan(prefix.Length).Equals(id.ToString("D"),StringComparison.OrdinalIgnoreCase);
        }
        static bool SafeDirectory(string windows,string path,DateTime startedUtc){
            if(!DefaultPath(windows,path))return false;
            return AvailableLeaf(windows,path,startedUtc);
        }
        static bool AvailableLeaf(string windows,string path,DateTime startedUtc){
            static bool DirectoryOnly(string p)=>(File.GetAttributes(p)&(FileAttributes.Directory|FileAttributes.ReparsePoint))==FileAttributes.Directory;
            try{
                if(!DirectoryOnly(windows)||!DirectoryOnly(Path.Combine(windows,"Temp")))return false;
                // The extractor may defer creation of its random leaf until OK.
                try{if(!DirectoryOnly(path))return false;}
                catch(FileNotFoundException){return true;}
                return Directory.GetCreationTimeUtc(path)>=startedUtc&&!Directory.EnumerateFileSystemEntries(path).Any();
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException){return false;}
        }

        static string Caption(string? name)=>(name??"").Trim().Replace("&","");
        static bool IsOk(string? name)=>Caption(name).Equals("OK",StringComparison.OrdinalIgnoreCase)||
            Caption(name).Equals("ОК",StringComparison.OrdinalIgnoreCase);
        static Result Check(string title,int owner,Item[] controls,out int button,out int field){
            button=field=-1;
            if(owner<=0||!(PackageTitle(Kind,title)||AllowedTitle(Kind,title)))return Result.Review;
            bool prompt=false,label=false,cancel=false;
            for(int i=0;i<controls.Length;i++){
                var item=controls[i];
                if(item.Pid!=owner)return Result.Review;
                if(InstallerConsent.Required(item.Name,item.Id))return Result.Consent;
                var text=Caption(item.Name);
                switch(item.Type){
                    case ControlType.Edit:
                        if(field>=0||!item.Enabled)return Result.Review;
                        field=i;break;
                    case ControlType.Text:
                        text=Regex.Replace(text,@"[ \t\r\n]+"," ");
                        if(Prompts.Contains(text,StringComparer.OrdinalIgnoreCase))prompt=true;
                        else if(Labels.Contains(text,StringComparer.OrdinalIgnoreCase))label=true;
                        else if(text.Length>0&&text!=title)return Result.Review;
                        break;
                    case ControlType.Button:
                        // The stock 621.47 browse button is icon-only. It has no
                        // UIA Name. Never permit an unknown unnamed button.
                        if(text.Length==0){
                            if(item.Id!="1207"||!PackageTitle(Kind,title))return Result.Review;
                            break;
                        }
                        if(IsOk(text)){
                            if(button>=0||!item.Enabled)return Result.Review;
                            button=i;
                        }else if(text.Equals("Cancel",StringComparison.OrdinalIgnoreCase)||text.Equals("Отмена",StringComparison.OrdinalIgnoreCase)){
                            if(cancel||!item.Enabled)return Result.Review;
                            cancel=true;
                        }else if(!OtherButtons.Contains(text,StringComparer.OrdinalIgnoreCase))return Result.Review;
                        break;
                    default:return Result.Review;
                }
            }
            return prompt&&label&&cancel&&field>=0&&button>=0?Result.Ready:Result.Review;
        }

        static Result Observe(AutomationElement[] windows,HashSet<int> living,DateTime startedUtc,out Candidate? choice){
            choice=null;
            var visible=windows.Where(w=>w.Properties.IsEnabled.ValueOrDefault&&
                w.Properties.IsOffscreen.TryGetValue(out var off)&&!off).ToArray();
            if(visible.Length==0)return Result.Absent;
            if(visible.Length!=1)return Result.Review;
            var window=visible[0];var title=window.Properties.Name.ValueOrDefault??"";var pid=window.Properties.ProcessId.ValueOrDefault;
            if(!living.Contains(pid))return Result.Review;
            // A 621.47 dialog that appeared between enumerations must go through
            // the exact root/HWND checks on the next tick, never the generic OK.
            if(title==NativeTitle)return Result.Review;
            // Do not probe form fields on the normal NVIDIA setup pages.
            if(NvidiaDriver.Contains(title,StringComparer.OrdinalIgnoreCase)&&
                !window.FindAllDescendants(cf=>cf.ByControlType(ControlType.Button)).Any(b=>
                    b.Properties.IsOffscreen.TryGetValue(out var off)&&!off&&IsOk(b.Properties.Name.ValueOrDefault)))return Result.Absent;
            var controls=window.FindAllDescendants(cf=>cf.ByControlType(ControlType.Text).Or(cf.ByControlType(ControlType.Edit))
                .Or(cf.ByControlType(ControlType.Button)).Or(cf.ByControlType(ControlType.CheckBox)).Or(cf.ByControlType(ControlType.RadioButton))
                .Or(cf.ByControlType(ControlType.ComboBox)).Or(cf.ByControlType(ControlType.Document)).Or(cf.ByControlType(ControlType.Hyperlink)))
                .Where(e=>!e.Properties.IsOffscreen.TryGetValue(out var off)||!off).ToArray();
            if(controls.Length>32||controls.Any(e=>e.Properties.ProcessId.ValueOrDefault!=pid))return Result.Review;
            var items=new List<Item>();
            foreach(var element in controls){
                if(!element.Properties.IsOffscreen.TryGetValue(out var hidden)||hidden||
                   !element.Properties.ControlType.TryGetValue(out var type))return Result.Review;
                var id=UiaSupport.OptionalId(element);
                string? name="";
                if(type!=ControlType.Edit&&!element.Properties.Name.TryGetValue(out name)&&
                   !(type==ControlType.Button&&id=="1207"))return Result.Review;
                items.Add(new(type,name??"",id,pid,element.Properties.IsEnabled.ValueOrDefault));
            }
            var state=Check(title,pid,items.ToArray(),out int ok,out int edit);
            if(state!=Result.Ready)return state;
            var input=controls[edit];var button=controls[ok];
            if(!input.Properties.IsPassword.TryGetValue(out var secret)||secret||
                !input.Patterns.Value.IsSupported||!button.Patterns.Invoke.IsSupported||
                !input.Patterns.Value.Pattern.Value.TryGetValue(out var path))return Result.Review;
            var windowsRoot=Path.GetDirectoryName(Environment.SystemDirectory);
            if(windowsRoot==null||!SafeDirectory(windowsRoot,path,startedUtc))return Result.Review;
            choice=new(window,input,button,pid,title,path);
            return Result.Ready;
        }

        internal static Result Confirm(UIA3Automation automation,AutomationElement[] windows,HashSet<int> living,
            Dictionary<int,DateTime> tracked,DateTime startedUtc,Action pulse){
            var state=Observe(windows,living,startedUtc,out var first);
            if(state!=Result.Ready||first==null)return state;
            pulse();
            if(!DesktopReady())return Result.Review;
            var current=ProcessTree.Update(tracked);
            var fresh=InstallerWindows(automation,current,Kind,builtIn:true);
            if(ManualDecision(fresh,current))return Result.Consent;
            state=Observe(fresh,current,startedUtc,out var second);
            if(state==Result.Consent)return state;
            if(second==null||first.Pid!=second.Pid||first.Title!=second.Title||first.Path!=second.Path||
                !automation.Compare(first.Window,second.Window)||!automation.Compare(first.Field,second.Field)||
                !automation.Compare(first.Button,second.Button))return Result.Review;
            var invoke=second.Button.Patterns.Invoke.Pattern;
            if(!ProcessTree.Update(tracked).Contains(second.Pid)||!second.Button.Properties.IsEnabled.ValueOrDefault||
                !second.Button.Properties.IsOffscreen.TryGetValue(out var hidden)||hidden||
                !second.Button.Properties.Name.TryGetValue(out var name)||!IsOk(name)||
                InstallerConsent.Required(name,UiaSupport.OptionalId(second.Button))||
                !second.Field.Patterns.Value.Pattern.Value.TryGetValue(out var path)||path!=second.Path||!DesktopReady())return Result.Review;
            invoke.Invoke();
            return Result.Invoked;
        }

        internal static void SelfTest(){
            NativeDialogSelfTest();
            const string title="NVIDIA Display Driver v621.47 - International Package";
            const string windows=@"C:\Windows",path=@"C:\Windows\Temp\31380f17-0475-4ead-b2ee-66fda6ff6285";
            if(!PackageTitle(Kind,title)||!PackageTitle(Kind,"NVIDIA Graphics Driver v572.83 - English Package")||
                PackageTitle(CommandId.UpdateNvidiaApp,title)||AllowedTitle(Kind,title)||
                new[]{title+" (1)",title+"\n","Other "+title,title.Replace("621.47","621x47"),title.Replace("International","External")}.Any(t=>PackageTitle(Kind,t)))
                throw new InvalidOperationException("NVIDIA extractor title scope");
            if(!DefaultPath(windows,path)||!DefaultPath(windows,path.ToUpperInvariant())||
                new[]{path+" ",path+@"\sub",path+".exe",path+":stream",path.Replace("Temp","TempX"),path.Replace("Temp",@"Temp\..\Temp"),
                    path.Replace(@"C:",@"\\server\share"),path.Replace("3138","XXXX"),windows+@"\Temp\"+Guid.Empty.ToString("D"),@"C:\Temp",@""}.Any(p=>DefaultPath(windows,p)))
                throw new InvalidOperationException("NVIDIA extractor path");
            Item Text(string text)=>new(ControlType.Text,text,"",17,true);
            Item Button(string text)=>new(ControlType.Button,text,"",17,true);
            Item[] ok=[Text(Prompt),Text(Label),new(ControlType.Edit,"","",17,true),Button("..."),Button("OK"),Button("Отмена")];
            Result Test(Item[] items)=>Check(title,17,items,out _,out _);
            Item[] native=[Text(Prompt) with{Id="1202"},ok[2] with{Id="1206"},Button("") with{Id="1207"},
                Button("OK") with{Id="1203"},Button("Отмена") with{Id="1204"},Text(Label) with{Id="1205"},Button("Закрыть")];
            if(Check(title,17,native,out var yes,out var field)!=Result.Ready||yes!=3||field!=1||
               Test([..native,Button("")])!=Result.Review||Test([..native,Button("Accept")])!=Result.Consent)
                throw new InvalidOperationException("NVIDIA package controls with nameless browse button");
            if(Test(ok)!=Result.Ready||Test([Text(Prompts[1]),Text(Labels[1]),ok[2],Button("ОК"),Button("Отмена")])!=Result.Ready||
                Test([..ok,Button("OK")])==Result.Ready||Test([..ok,ok[2]])==Result.Ready||Test(ok[1..])==Result.Ready||
                Test([..ok[..4],ok[4] with{Pid=19},ok[5]])==Result.Ready||Test([..ok[..4],ok[4] with{Enabled=false},ok[5]])==Result.Ready||
                Test([..ok,Text("Install another program")])==Result.Ready||Test([..ok,Button("NEXT")])==Result.Ready||
                Test([..ok,Text("Лицензионное соглашение")])!=Result.Consent||Test([..ok,Button("I agree")])!=Result.Consent||
                Test([..ok[..4],ok[4] with{Id="AcceptLicense"},ok[5]])!=Result.Consent||
                Steps(Kind).Any(s=>s.Names.Any(IsOk)))throw new InvalidOperationException("NVIDIA extractor controls");
            var sandbox=Directory.CreateTempSubdirectory("F5-Nvidia-");
            try{
                var leaf=Path.Combine(sandbox.CreateSubdirectory("Temp").FullName,Guid.NewGuid().ToString("D"));
                if(!AvailableLeaf(sandbox.FullName,leaf,DateTime.MinValue))throw new InvalidOperationException("Missing extraction leaf");
                Directory.CreateDirectory(leaf);
                if(!AvailableLeaf(sandbox.FullName,leaf,DateTime.MinValue)||AvailableLeaf(sandbox.FullName,leaf,DateTime.MaxValue))
                    throw new InvalidOperationException("Extraction leaf age");
                File.WriteAllText(Path.Combine(leaf,"existing.txt"),"test");
                if(AvailableLeaf(sandbox.FullName,leaf,DateTime.MinValue))throw new InvalidOperationException("Nonempty extraction leaf");
            }finally{sandbox.Delete(true);}
            Console.WriteLine("PASS: NVIDIA driver extractor, scoped EN/RU prompts, exact temp GUID and ambiguous/consent rejection");
        }
    }
}
