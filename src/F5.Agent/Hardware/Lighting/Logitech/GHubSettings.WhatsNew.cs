using System.Diagnostics;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace F5.AgentInternal;

internal static partial class GHubSettings
{
    // A notice embedded in the existing, signed G HUB window. Never attach to
    // another HWND or follow the release notes link, even if dismissal fails.
    sealed class WhatsNew(UIA3Automation automation,int pid,IntPtr hwnd,Action guard)
    {
        const string Prefix="Что нового в ",Notes="Просмотреть заметки о выпуске",Ok="Ясно";
        const string Version=@"20[0-9]{2}\.(?:0?[1-9]|1[0-2])(?:\.[0-9]{1,9}){0,2}";
        // The Russian client inserts the localized label "Версия" after "в".
        // A combined release can wrap after '&' or use a separate UIA text node.
        static readonly Regex Heading=new(@"^Что нового в верси[ия] "+Version+@"(?: ?& ?"+Version+@")?\??$",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(50));
        static readonly TimeSpan Budget=TimeSpan.FromSeconds(8);
        internal sealed class Blocked(string code="windows"):Exception {internal string Code=>code;}
        readonly Stopwatch wait=new();
        bool sent;
        string failure="notice-scope";

        readonly record struct Item(ControlType Type,string Name,string Id="",bool Usable=true,bool Interactive=false);
        readonly record struct Signature(string Version,string NotesId,string OkId);
        // The updates page can offer release notes even when there is no notice.
        static bool Hint(string name)=>name.StartsWith(Prefix,StringComparison.OrdinalIgnoreCase)||Same(name,Ok);
        static bool NoteLabel(string name)=>Same(name,Notes)||Same(name,"Просмотреть примечания к выпуску")||
            Same(name,"Посмотреть заметки о выпуске");
        static bool Sensitive(string name,string id)=>Automation.InstallerConsent.Required(name,id)||
            FirmwareMarker(id)||Automation.FreeWindowPolicy.Sensitive(name)||
            Automation.FreeWindowPolicy.Sensitive(id)||name.Contains("услови",StringComparison.OrdinalIgnoreCase)||
            name.Contains("политик",StringComparison.OrdinalIgnoreCase)||name.Contains("передач",StringComparison.OrdinalIgnoreCase)||
            name.Contains("privacy",StringComparison.OrdinalIgnoreCase)||name.Contains("terms",StringComparison.OrdinalIgnoreCase);
        static bool Passive(ControlType type)=>type is ControlType.Text or ControlType.Header or ControlType.Group or ControlType.Pane;
        // Only a description of a fixed bug can mention firmware. A button, a
        // link, a firmware ID or any actionable text is never a release bullet.
        static bool FixedBug(Item item){
            if((!Passive(item.Type)&&item.Type!=ControlType.ListItem)||item.Interactive||item.Name.Length>1024)return false;
            var text=string.Join(" ",item.Name.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries))
                .TrimStart('•','-',' ').Replace('\u2011','-').Replace('\u2010','-');
            return text.StartsWith("Исправлена проблема, из-за которой ",StringComparison.OrdinalIgnoreCase)&&
                text.Contains("обновления прошивки",StringComparison.OrdinalIgnoreCase);
        }
        static bool Denied(Item item)=>Sensitive(item.Name,item.Id)||FirmwareMarker(item.Name)&&!FixedBug(item);
        static (Signature Key,int Index)? Match(Item[] items)=>Match(items,out _);
        static (Signature Key,int Index)? Match(Item[] items,out string reason){
            string? heading=null,notes=null;
            int ok=-1;
            reason="notice-blocked";
            if(items.Any(Denied))return null;
            for(int i=0;i<items.Length;i++){
                var item=items[i];
                var name=BannerText(item.Name);
                if(item.Type==ControlType.ListItem&&FixedBug(item))continue;
                if(item.Type is ControlType.Button or ControlType.Hyperlink){
                    if(!item.Usable){reason="notice-buttons";return null;}
                    if(NoteLabel(name)&&notes==null)notes=item.Id;
                    else if(item.Type==ControlType.Button&&Same(name,Ok)&&ok<0)ok=i;
                    else {reason="notice-scope";return null;}
                }else if(Passive(item.Type)){
                    if(item.Interactive)return null;
                    if(!name.StartsWith(Prefix,StringComparison.OrdinalIgnoreCase))continue;
                    if(!item.Usable)return null;
                    for(int parts=1;parts<4&&i+1<items.Length;parts++){
                        var next=items[i+1];
                        if(next.Type is not (ControlType.Text or ControlType.Header or ControlType.Group)||next.Interactive||!next.Usable)break;
                        var more=BannerText(next.Name);
                        if(more.Length==0||more[0]!='&'&&!char.IsAsciiDigit(more[0]))break;
                        if(Heading.IsMatch(name)&&more[0]!='&')break;
                        name+=" "+more;i++;
                    }
                    if(!Heading.IsMatch(name)){reason="notice-title";return null;}
                    name=name.Replace(" &","&",StringComparison.Ordinal).Replace("& ","&",StringComparison.Ordinal);
                    // Chromium can repeat the accessible name of the dialog on its header.
                    if(heading!=null&&!Same(name,heading)){reason="notice-scope";return null;}
                    heading=name;
                }else return null;
            }
            if(heading==null){reason="notice-title";return null;}
            if(notes==null||ok<0){reason="notice-buttons";return null;}
            return (new Signature(heading,notes,items[ok].Id),ok);
        }

        static bool Trusted(int owner,int expected,bool password,bool window,bool alert)=>
            owner==expected&&expected>0&&!password&&!window&&!alert;

        bool Safe(AutomationElement e)=>Trusted(e.Properties.ProcessId.ValueOrDefault,pid,e.Properties.IsPassword.ValueOrDefault,
            e.ControlType==ControlType.Window,Same(e.Properties.AriaRole.ValueOrDefault,"alertdialog"));
        static bool Actionable(AutomationElement e)=>e.Patterns.Invoke.IsSupported||e.Patterns.Toggle.IsSupported||
            e.Patterns.SelectionItem.IsSupported||e.Patterns.ExpandCollapse.IsSupported;
        static bool HeadingNode(AutomationElement e)=>Passive(e.ControlType)&&
            BannerText(e.Properties.Name.ValueOrDefault).StartsWith(Prefix,StringComparison.OrdinalIgnoreCase);

        (Signature Key,AutomationElement Button)? Scope(AutomationElement? container,AutomationElement[] scope){
            failure="notice-scope";
            if(scope.Length>512)return null;
            List<Item> items=[];
            List<AutomationElement> nodes=[];
            failure="notice-blocked";
            if(container!=null){
                if(!Safe(container)||Offscreen(container)==true||!Passive(container.ControlType)||Actionable(container))return null;
                // The ARIA dialog itself may be the only named heading.
                nodes.Add(container);
                items.Add(new(container.ControlType,container.Properties.Name.ValueOrDefault??"",Automation.UiaSupport.OptionalId(container)));
            }
            foreach(var e in scope){
                if(Offscreen(e)==true)continue;
                var type=e.ControlType;
                if(!Safe(e)||UpdateDialog(e)||type is ControlType.Edit or ControlType.CheckBox or ControlType.RadioButton
                    or ControlType.ComboBox or ControlType.MenuItem or ControlType.TabItem or ControlType.Slider)return null;
                var name=e.Properties.Name.ValueOrDefault??"";
                var id=Automation.UiaSupport.OptionalId(e);
                if(Sensitive(name,id))return null;
                bool button=type is ControlType.Button or ControlType.Hyperlink;
                // Chromium may repeat a bullet in both ListItem and its Text child.
                if(type==ControlType.ListItem&&FirmwareMarker(name)){
                    if(!FixedBug(new(type,name,id,Interactive:Actionable(e))))return null;
                    continue;
                }
                if(!button&&!Passive(type)){
                    if(FirmwareMarker(name)||Actionable(e))return null;
                    continue;
                }
                bool usable=!button||Available(e,pid)&&!e.Patterns.Toggle.IsSupported&&!e.Patterns.ExpandCollapse.IsSupported&&
                    (!Same(BannerText(name),Ok)||e.Patterns.Invoke.IsSupported);
                bool active=!button&&Actionable(e);
                nodes.Add(e);
                items.Add(new(type,name,id,usable,active));
            }
            return Match([..items],out failure) is {} match?(match.Key,nodes[match.Index]):null;
        }

        // Chromium keeps the settings page in its tree behind the notice.
        // Check origin and competing windows globally, then inspect actions
        // and sensitive content inside the one validated notice boundary.
        (Signature Key,AutomationElement Button)? Read(AutomationElement[] elements){
            AutomationElement? dialog=null,ok=null;
            int count=0;
            foreach(var e in elements){
                if(Offscreen(e)==true)continue;
                if(!Safe(e)){failure="notice-blocked";return null;}
                if(UpdateDialog(e)){
                    if(dialog!=null){failure="notice-scope";return null;}
                    dialog=e;
                }
                if(e.ControlType==ControlType.Button&&Same(BannerText(e.Properties.Name.ValueOrDefault),Ok)){
                    count++;
                    ok=e;
                }
            }
            if(dialog!=null){
                if(!Available(dialog,pid)){failure="notice-blocked";return null;}
                return Scope(dialog,dialog.FindAllDescendants());
            }
            if(count!=1||ok==null){failure=count==0?"notice-buttons":"notice-scope";return null;}

            // Some G HUB builds use a named group instead of role=dialog. Only
            // consider an ancestor of the unique "Ясно", never an unrelated
            // sibling with a version string. Do not cross a document/window.
            var parent=ok.Parent;
            for(int level=0;level<12&&parent!=null&&wait.Elapsed<Budget;level++,parent=parent.Parent){
                if(parent.ControlType is ControlType.Document or ControlType.Window)break;
                if(!Safe(parent)||Offscreen(parent)==true||UpdateDialog(parent)){failure="notice-blocked";return null;}
                if(parent.ControlType is not (ControlType.Group or ControlType.Pane))continue;
                var inner=parent.FindAllDescendants();
                if(inner.Length>512){failure="notice-scope";return null;}
                if(!HeadingNode(parent)&&!inner.Any(e=>Offscreen(e)!=true&&Safe(e)&&HeadingNode(e)))continue;
                return Scope(parent,inner);
            }
            // No isolated boundary. Only a complete, otherwise inert page can qualify.
            return Scope(null,elements);
        }

        static bool Once(ref bool attempted,Signature first,Signature second,TimeSpan elapsed,Action invoke){
            if(attempted||first!=second||elapsed>=Budget)return false;
            attempted=true;
            invoke();
            return true;
        }

        internal bool Handle(AutomationElement[] elements){
            // SettingsRoot has already verified the native window and excluded password fields.
            if(!elements.Any(e=>e.Properties.ProcessId.ValueOrDefault==pid&&!e.Properties.IsPassword.ValueOrDefault&&
                (Passive(e.ControlType)||e.ControlType==ControlType.Button)&&
                Hint(BannerText(e.Properties.Name.ValueOrDefault))&&Offscreen(e)!=true))return false;
            if(!wait.IsRunning)wait.Start();
            if(wait.Elapsed>=Budget)throw new Blocked(sent?"notice-stuck":failure);
            if(sent||Read(elements) is not {} first)return true;
            guard();
            var root=automation.FromHandle(hwnd);
            if(!SettingsRoot(root,pid))throw new Blocked("notice-blocked");
            var fresh=root.FindAllDescendants();
            if(fresh.Length>512||Read(fresh) is not {} second)return true;
            var button=second.Button;
            var invoke=button.Patterns.Invoke.Pattern;
            guard();
            if(!automation.Compare(first.Button,button)||!Available(button,pid)||button.ControlType!=ControlType.Button||
               button.Patterns.Toggle.IsSupported||button.Patterns.ExpandCollapse.IsSupported||
               !Same(BannerText(button.Name),Ok)||Automation.UiaSupport.OptionalId(button)!=second.Key.OkId||
               !Once(ref sent,first.Key,second.Key,wait.Elapsed,()=>invoke.Invoke()))throw new Blocked("notice-scope");
            return true; // Require another full read before navigation or installing.
        }

        internal static void SelfTest(){
            Item title=new(ControlType.Text,"ЧТО НОВОГО В ВЕРСИИ 2026.9.1050085?");
            Item release=new(ControlType.Button,"Просмотреть заметки о выпуске","notes");
            Item ok=new(ControlType.Button,"ЯСНО","ok");
            Item pair=new(ControlType.Header,"Что нового в Версия 2026.8.1050084 &\r\n2026.8.1050085");
            Item section=new(ControlType.Text,"Исправления ошибок и улучшения");
            Item fix=new(ControlType.Text,"Исправлена проблема, из-за которой прерванные обновления прошивки на устройствах ASTRO A50 и ASTRO A50 X невозможно было впоследствии возобновить");
            var notesLink=release with{Type=ControlType.Hyperlink,Name="ПРОСМОТРЕТЬ ЗАМЕТКИ О ВЫПУСКЕ"};
            if(Match([pair,section,fix,release,ok]) is not {} combined||combined.Index!=4||
               Match([pair with{Type=ControlType.Group,Name="Что нового в Версия 2026.8.1050084&2026.8.1050085"},pair,fix,notesLink,ok])?.Key!=combined.Key||
               Match([pair,section,fix with{Type=ControlType.ListItem},fix,release,ok])?.Key!=combined.Key||
               Match([pair,section,fix with{Type=ControlType.ListItem,Interactive=true},release,ok])!=null||
               Match([pair,fix with{Type=ControlType.ListItem,Name="Обновление прошивки"},release,ok])!=null||
               Match([pair with{Name="Что нового в Версия 2026.8.1050084 &"},new(ControlType.Header,"2026.8.1050085"),
                    section,fix,notesLink,ok])?.Key!=combined.Key||
               Match([pair with{Type=ControlType.Group},section,fix,notesLink,ok])?.Index!=4||
               Match([pair with{Name="Что нового в Версия 2026.8.1050084 &"},new(ControlType.Text,"2026.8.1050085"),
                    section,fix,notesLink,ok])?.Key!=combined.Key||
               Match([pair with{Name="Что нового в Версия 2026.8.1050084"},new(ControlType.Text,"&"),new(ControlType.Text,"2026.8.1050085"),
                    section,fix,notesLink,ok])?.Key!=combined.Key||
               Match([pair with{Name="ЧТО НОВОГО В ВЕРСИЯ 2027.1.1\u00a0& 2027.2.123"},release,ok])==null||
               Match([pair with{Name="Что нового в Версия 2026.8.1050084 &"},release,ok],out var badTitle)!=null||
               badTitle!="notice-title"||Match([pair,section,fix,ok],out var missing)!=null||missing!="notice-buttons"||
               Match([pair,title,release,ok],out var ambiguous)!=null||ambiguous!="notice-scope"||
               Match([pair,fix with{Interactive=true},release,ok],out var active)!=null||active!="notice-blocked"||
               Match([pair,fix with{Type=ControlType.Button},release,ok])!=null||
               Match([pair,fix with{Id="device-firmware"},release,ok])!=null||
               Match([pair,section with{Interactive=true},release,ok])!=null||
               Match([pair,new(ControlType.Button,"Установить обновление прошивки"),notesLink,ok])!=null||
               Match([pair,new(ControlType.CheckBox,"Условия"),notesLink,ok])!=null||
               Match([pair,notesLink,ok with{Type=ControlType.Hyperlink}])!=null||
               Match([pair,notesLink,release,ok])!=null)
                throw new InvalidOperationException("G HUB combined release notice or passive firmware notes");
            if(Hint(Notes)||Match([title,release,ok]) is not {} hit||hit.Index!=2||
               Match([ok,title with{Name="Что нового в версии 2026.9"},release])?.Index!=0||
               Match([title,ok])!=null||Match([release,ok])!=null||Match([title,release,ok,ok])!=null||
               Match([title,release,ok,new(ControlType.Button,"Далее")])!=null||
               Match([title,release with{Type=ControlType.Hyperlink},ok])?.Index!=2||
               Match([title,release,ok with{Usable=false}])!=null||Match([title,release,ok with{Id="accept-eula"}])!=null||
               Match([title,release,ok with{Name="ЯСНО И ПРИНИМАЮ"}])!=null||
               Match([title with{Name="Что нового в версии 2026.8 для устройства"},release,ok])!=null||
               Match([title with{Name="Что нового в версии"},release,ok])!=null||
               Match([title,release,ok,new(ControlType.Text,"Условия передачи данных")])!=null||
               Match([title,release,ok,new(ControlType.Text,"Обновление прошивки")])!=null||
               Trusted(21,22,false,false,false)||Trusted(21,21,true,false,false)||
               Trusted(21,21,false,true,false)||Trusted(21,21,false,false,true))
                throw new InvalidOperationException("G HUB release notice scope");
            bool sent=false;
            int calls=0;
            var key=hit.Key;
            if(Once(ref sent,key,key with{Version="2026.10"},default,()=>calls++)||
               Once(ref sent,key,key with{OkId="other"},default,()=>calls++)||
               Once(ref sent,key,key,Budget,()=>calls++)||!Once(ref sent,key,key,default,()=>calls++)||
               Once(ref sent,key,key,default,()=>calls++)||calls!=1)
                throw new InvalidOperationException("G HUB release notice single dismissal");
            sent=false;
            try{Once(ref sent,key,key,default,()=>throw new InvalidOperationException());}
            catch(InvalidOperationException){}
            if(!sent||Once(ref sent,key,key,default,()=>calls++))
                throw new InvalidOperationException("G HUB release notice failed invocation retried");
            Console.WriteLine("PASS: G HUB versioned release notice and one-shot dismissal");
        }
    }
}
