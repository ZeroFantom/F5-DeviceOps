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
        const string Prefix="Что нового в версии",Notes="Просмотреть заметки о выпуске",Ok="Ясно";
        static readonly Regex Heading=new(@"^Что нового в версии 20[0-9]{2}\.(?:0?[1-9]|1[0-2])(?:\.[0-9]{1,9}){0,2}\??$",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(50));
        static readonly TimeSpan Budget=TimeSpan.FromSeconds(8);
        internal sealed class Blocked:Exception {}
        readonly Stopwatch wait=new();
        bool sent;

        readonly record struct Item(ControlType Type,string Name,string Id="",bool Usable=true);
        readonly record struct Signature(string Version,string NotesId,string OkId);
        // The updates page can offer release notes even when there is no notice.
        static bool Hint(string name)=>name.StartsWith(Prefix,StringComparison.OrdinalIgnoreCase)||Same(name,Ok);
        static bool Sensitive(string name,string id)=>Automation.InstallerConsent.Required(name,id)||
            FirmwareMarker(name)||FirmwareMarker(id)||Automation.FreeWindowPolicy.Sensitive(name)||
            Automation.FreeWindowPolicy.Sensitive(id)||name.Contains("услови",StringComparison.OrdinalIgnoreCase)||
            name.Contains("политик",StringComparison.OrdinalIgnoreCase)||name.Contains("передач",StringComparison.OrdinalIgnoreCase)||
            name.Contains("privacy",StringComparison.OrdinalIgnoreCase)||name.Contains("terms",StringComparison.OrdinalIgnoreCase);

        static (Signature Key,int Index)? Match(Item[] items){
            string? heading=null,notes=null;
            int ok=-1;
            for(int i=0;i<items.Length;i++){
                var item=items[i];
                var name=BannerText(item.Name);
                if(!item.Usable||Sensitive(item.Name,item.Id))return null;
                if(item.Type==ControlType.Button){
                    if(Same(name,Notes)&&notes==null)notes=item.Id;
                    else if(Same(name,Ok)&&ok<0)ok=i;
                    else return null;
                }else if(item.Type is ControlType.Text or ControlType.Header or ControlType.Group){
                    if(!name.StartsWith(Prefix,StringComparison.OrdinalIgnoreCase))continue;
                    if(heading!=null||!Heading.IsMatch(name))return null;
                    heading=name;
                }else return null;
            }
            return heading!=null&&notes!=null&&ok>=0?(new Signature(heading,notes,items[ok].Id),ok):null;
        }

        static bool Trusted(int owner,int expected,bool password,bool window,bool alert)=>
            owner==expected&&expected>0&&!password&&!window&&!alert;

        // A single Chromium dialog can overlay the home page. When UIA exposes
        // no dialog boundary, accept only a page with exactly the two buttons.
        (Signature Key,AutomationElement Button)? Read(AutomationElement[] elements){
            AutomationElement? dialog=null;
            foreach(var e in elements){
                if(Offscreen(e)==true)continue;
                if(!Trusted(e.Properties.ProcessId.ValueOrDefault,pid,e.Properties.IsPassword.ValueOrDefault,
                    e.ControlType==ControlType.Window,Same(e.Properties.AriaRole.ValueOrDefault,"alertdialog")))return null;
                if(e.ControlType is ControlType.Edit or ControlType.CheckBox or ControlType.RadioButton ||
                    Sensitive(e.Properties.Name.ValueOrDefault??"",Automation.UiaSupport.OptionalId(e)))return null;
                if(!UpdateDialog(e))continue;
                if(dialog!=null||Offscreen(e)!=false||!Available(e,pid))return null;
                dialog=e;
            }
            var scope=dialog?.FindAllDescendants()??elements;
            if(scope.Length>512)return null;
            List<Item> items=[];
            List<AutomationElement> nodes=[];
            foreach(var e in scope){
                if(Offscreen(e)==true)continue;
                var type=e.ControlType;
                if(e.Properties.ProcessId.ValueOrDefault!=pid||e.Properties.IsPassword.ValueOrDefault||UpdateDialog(e)||
                   type is ControlType.Window or ControlType.Edit or ControlType.CheckBox or ControlType.RadioButton
                        or ControlType.ComboBox or ControlType.Hyperlink or ControlType.MenuItem)return null;
                if(type is not (ControlType.Text or ControlType.Header or ControlType.Group or ControlType.Button))continue;
                var name=e.Properties.Name.ValueOrDefault??"";
                if(Sensitive(name,Automation.UiaSupport.OptionalId(e)))return null;
                if(type!=ControlType.Button&&!Hint(BannerText(name)))continue;
                var usable=Available(e,pid)&&(type!=ControlType.Button||!e.Patterns.Toggle.IsSupported&&
                    (!Same(BannerText(name),Ok)||e.Patterns.Invoke.IsSupported));
                nodes.Add(e);
                items.Add(new(type,name,Automation.UiaSupport.OptionalId(e),usable));
            }
            return Match([..items]) is {} match?(match.Key,nodes[match.Index]):null;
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
                e.ControlType is (ControlType.Text or ControlType.Header or ControlType.Button or ControlType.Group)&&
                Hint(BannerText(e.Properties.Name.ValueOrDefault))&&Offscreen(e)!=true))return false;
            if(!wait.IsRunning)wait.Start();
            if(wait.Elapsed>=Budget)throw new Blocked();
            if(sent||Read(elements) is not {} first)return true;
            guard();
            var root=automation.FromHandle(hwnd);
            if(!SettingsRoot(root,pid))throw new Blocked();
            var fresh=root.FindAllDescendants();
            if(fresh.Length>512||Read(fresh) is not {} second)return true;
            var button=second.Button;
            var invoke=button.Patterns.Invoke.Pattern;
            guard();
            if(!Available(button,pid)||button.ControlType!=ControlType.Button||button.Patterns.Toggle.IsSupported||
               !Same(BannerText(button.Name),Ok)||Automation.UiaSupport.OptionalId(button)!=second.Key.OkId||
               !Once(ref sent,first.Key,second.Key,wait.Elapsed,()=>invoke.Invoke()))throw new Blocked();
            return true; // Require another full read before navigation or installing.
        }

        internal static void SelfTest(){
            Item title=new(ControlType.Text,"ЧТО НОВОГО В ВЕРСИИ 2026.9.1050085?");
            Item release=new(ControlType.Button,"Просмотреть заметки о выпуске","notes");
            Item ok=new(ControlType.Button,"ЯСНО","ok");
            if(Hint(Notes)||Match([title,release,ok]) is not {} hit||hit.Index!=2||
               Match([ok,title with{Name="Что нового в версии 2026.9"},release])?.Index!=0||
               Match([title,ok])!=null||Match([release,ok])!=null||Match([title,release,ok,ok])!=null||
               Match([title,release,ok,new(ControlType.Button,"Далее")])!=null||
               Match([title,release with{Type=ControlType.Hyperlink},ok])!=null||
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
