using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace F5.AgentInternal.Automation;

internal static partial class Program {
    static partial class GameReadyWizard {
        const string PackageHash=F5.Shared.InstallerProtocol.GameReady62147;
        const string SetupHash="4049326349CB220F9E3C261D6437B0CE928AC96ABF1999458E271BC006E78E0C";
        const string Express="Экспресс",Both="Драйвер и NVIDIA App",Scrolled="Прокрутка условий до конца",
            Accepted="Условия комплекта подтверждены в панели";
        internal const string ConsentDigest="CAD1E61B70B74B52304696B86CF1E943B1715A10780E2B97BD3CA27231A93D59";
        const string LicenseLink="лицензионного соглашения с конечным пользователем";
        const string PrivacyLink="политики конфиденциальности NVIDIA";
        sealed record Control(string Id,ControlType Type,string Label,bool Enabled,double? Scroll=null);
        internal static string TextDigest(string text)=>Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(Regex.Replace(text.Trim(),@"\s+"," "))));
        static bool KnownTerms(int pid){
            using var p=Process.GetProcessById(pid);
            if(p.MainModule?.FileName is not {} exe)return false;
            var dir=Path.Combine(Path.GetDirectoryName(exe)!,"NvApp");
            bool Match(string relative,string hash){
                var path=Path.Combine(dir,relative);
                if(!File.Exists(path))return false;
                F5.Shared.LauncherWorkflow.RequireOrdinaryFile(path);
                using var file=File.OpenRead(path);
                return file.Length is >0 and <8_388_608&&Convert.ToHexString(SHA256.HashData(file))==hash;
            }
            return Match("FunctionalConsent_ru-RU.txt","C6AD20FFCD667BA15262A648CD3B0543952E078C653A7060866F46AB530E53F8")&&
                Match(@"Unified_EULA\EULA_DD_NvApp_ru-RU.html","82366DDD0083DE4D753BA65DF87A639DBCC87984EAD814B576835EED99EBF393")&&
                Match(@"PrivacyPolicy\PrivacyPolicy_ru-RU.htm","D2A41AA8A9A7474C0E6EA15649865F1DD0E9035B2CC4588ABAC7392E8D4BE64A");
        }
        static bool KnownInstaller(int pid,DateTime start){
            using var p=Process.GetProcessById(pid);
            var path=p.MainModule?.FileName;
            if(path==null||p.StartTime.ToUniversalTime()!=start||
                !Path.GetFileName(path).Equals("setup.exe",StringComparison.OrdinalIgnoreCase))return false;
            using var stream=File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream))==SetupHash&&!p.HasExited;
        }
        // NVI2 exposes ATL option selectors as push buttons, without SelectionItem.
        // Never treat the window's system Close as a wizard action.
        static string? Plan62147(Control[] controls,HashSet<string> done,bool bundle){
            bool Has(string id,ControlType type,string text)=>controls.Count(c=>c.Id==id)==1&&
                controls.Any(c=>c.Id==id&&c.Type==type&&c.Label==text&&c.Enabled);
            bool Button(string id,string label)=>Has(id,ControlType.Button,label);
            if(!Has("1010",ControlType.Text,"Графический драйвер NVIDIA")||
               !Has("1011",ControlType.Text,"Версия: 621.47"))return null;
            var buttons=controls.Count(c=>c.Type is ControlType.Button or ControlType.CheckBox or ControlType.RadioButton);
            if(bundle&&buttons==4&&!done.Overlaps([Accepted,Express,Next,ProgressSeen,Only])&&
               Button("1015","Графический драйвер NVIDIA и NVIDIA App")&&Button("1016","Графический драйвер NVIDIA")&&
               Button("1028","ОТМЕНА")&&controls.Count(c=>c.Id=="1027")==1&&
               controls.Any(c=>c is {Id:"1027",Type:ControlType.Button,Label:"ПРИНИМАЮ. ПРОДОЛЖИТЬ"})&&
               controls.Count(c=>c.Id=="1017")==1&&
               controls.Single(c=>c.Id=="1017") is {Type:ControlType.Pane,Enabled:true,Label:ConsentDigest,Scroll:>=0 and <=100} pane&&
               controls.Any(c=>c.Id=="1018"&&c.Type==ControlType.Pane&&c.Label.Contains(LicenseLink)&&c.Label.Contains(PrivacyLink))&&
               controls.Where(c=>c.Type==ControlType.Hyperlink).Select(c=>c.Label).SequenceEqual(new[]{LicenseLink,PrivacyLink})&&
               controls.All(c=>c.Type is ControlType.Button or ControlType.Hyperlink||
                   c.Type==ControlType.Pane&&c.Id is "1017" or "1018" or "1"||
                   c.Type==ControlType.Text&&c.Id is "1000" or "1002" or "1004" or "1006" or "1008" or "1010" or "1011")){
                if(!done.Contains(Both))return "1015";
                if(!done.Contains(Scrolled))return "1017";
                return pane.Scroll==100&&Button("1027","ПРИНИМАЮ. ПРОДОЛЖИТЬ")?"1027":null;
            }
            if((done.Contains(Next)||done.Contains(ProgressSeen))&&!Completed(done)&&buttons==1&&
               Has("1013",ControlType.Text,"Установка NVIDIA завершена")&&Button("1019","ЗАКРЫТЬ")&&
               Has("1016",ControlType.List,"")&&
               controls.Where(c=>c.Type==ControlType.ListItem).Select(c=>c.Label).SequenceEqual(new[]{
                  "Создать ярлык на рабочем столе для NVIDIA App","Запустить NVIDIA App"})&&
               controls.All(c=>c.Type is ControlType.ListItem or ControlType.Button or ControlType.List||
                   c.Type==ControlType.Text&&c.Id is "1000" or "1002" or "1004" or "1006" or "1008" or "1010" or "1011" or "1013"))
                return "1019";
            if(!done.Contains(Next)&&!done.Contains(ProgressSeen)&&buttons==5&&
                Has("1013",ControlType.Text,"Параметры установки")&&Button("1015","Экспресс (рекомендуется)")&&
                Button("1017","Выборочная установка (дополнительные параметры)")&&Button("1021","НАЗАД")&&
                Button("1022","ДАЛЕЕ")&&Button("1024","ОТМЕНА")&&
                !controls.Any(c=>c.Label!="Лицензия"&&InstallerConsent.Required(c.Label,c.Id)))
                return done.Contains(Express)?"1022":"1015";
            return null;
        }
        static (string? Id,AutomationElement? Element) Observe62147(AutomationElement window,int pid,HashSet<string> done,bool bundle){
            var elements=window.FindAllDescendants(cf=>cf.ByProcessId(pid));
            if(elements.Length>80)return default;
            var controls=new List<Control>();
            foreach(var e in elements){
                var type=e.ControlType;
                if(type is ControlType.TitleBar or ControlType.MenuBar or ControlType.MenuItem or ControlType.Image)continue;
                if(!e.Properties.IsOffscreen.TryGetValue(out var hidden))return default;
                if(hidden)continue;
                var id=e.Properties.AutomationId.ValueOrDefault??"";
                if(type==ControlType.Button&&id==""&&e.Parent?.ControlType==ControlType.TitleBar)continue;
                var label=(e.Properties.Name.ValueOrDefault??"").Trim();
                double? percent=null;
                if(type==ControlType.Pane&&id=="1017"&&bundle){
                    label=TextDigest(label);
                    if(e.Patterns.Scroll.PatternOrDefault is {} scroll&&
                       scroll.VerticallyScrollable.TryGetValue(out var canScroll)&&canScroll&&
                       scroll.VerticalScrollPercent.TryGetValue(out var position))percent=position;
                }
                controls.Add(new(id,type,label,e.IsEnabled,percent));
            }
            var target=Plan62147(controls.ToArray(),done,bundle);
            if(target==null)return default;
            var hits=elements.Where(e=>e.Properties.AutomationId.ValueOrDefault==target).ToArray();
            return hits is [var element]?(target,element):default;
        }
        static void Contract62147(){
            Control Text(string id,string label)=>new(id,ControlType.Text,label,true);
            Control Button(string id,string label)=>new(id,ControlType.Button,label,true);
            Control[] header=[Text("1010","Графический драйвер NVIDIA"),Text("1011","Версия: 621.47")];
            Control[] terms=[..header,Button("1015","Графический драйвер NVIDIA и NVIDIA App"),Button("1016","Графический драйвер NVIDIA"),
                Button("1028","ОТМЕНА"),new("1018",ControlType.Pane,LicenseLink+" "+PrivacyLink,true),
                new("",ControlType.Hyperlink,LicenseLink,true),new("",ControlType.Hyperlink,PrivacyLink,true)];
            Control[] Screen(double? pos,bool enabled=true,string digest=ConsentDigest)=>[..terms,
                new("1017",ControlType.Pane,digest,true,pos),new("1027",ControlType.Button,"ПРИНИМАЮ. ПРОДОЛЖИТЬ",enabled)];
            Control[] options=[..header,Text("1013","Параметры установки"),Button("1015","Экспресс (рекомендуется)"),
                Button("1017","Выборочная установка (дополнительные параметры)"),Button("1021","НАЗАД"),
                Button("1022","ДАЛЕЕ"),Button("1024","ОТМЕНА")];
            Control[] finish=[..header,Text("1013","Установка NVIDIA завершена"),Button("1019","ЗАКРЫТЬ"),
                new("1016",ControlType.List,"",true),new("",ControlType.ListItem,"Создать ярлык на рабочем столе для NVIDIA App",true),
                new("",ControlType.ListItem,"Запустить NVIDIA App",true)];
            void Expect(string? id,Control[] page,HashSet<string> done,bool approved=true){
                if(Plan62147(page,done,approved)!=id)throw new InvalidOperationException("Game Ready 621.47 state "+id);
            }
            Expect(null,Screen(100),[Both,Scrolled],false);
            Expect("1015",Screen(0,false),[]);
            Expect("1017",Screen(0,false),[Both]);
            Expect(null,Screen(99.99),[Both,Scrolled]);
            Expect(null,Screen(100,false),[Both,Scrolled]);
            Expect(null,Screen(null),[Both,Scrolled]);
            Expect(null,Screen(100,true,TextDigest("different")), [Both,Scrolled]);
            Expect(null,[..Screen(100),Button("1027","ПРИНИМАЮ. ПРОДОЛЖИТЬ")],[Both,Scrolled]);
            Expect(null,[..Screen(100),Text("1023","Другие условия")],[Both,Scrolled]);
            Expect("1027",Screen(100),[Both,Scrolled]);
            Expect(null,Screen(100),[Both,Scrolled,Accepted]);
            Expect("1015",options,[Accepted]);Expect("1022",options,[Express]);Expect(null,options,[Next]);
            Expect(null,[..options,Button("2","Установить")],[Express]);
            Expect(null,finish,[]);Expect("1019",finish,[Next]);Expect(null,finish,[Next,Close]);
            Expect(null,[..finish,Button("1020","Перезагрузить")],[Next]);
            Console.WriteLine("PASS: 621.47 RU bundle, terms identity, scroll readback, express and completion");
        }
        // NVI2 creates an empty, zero-area Trident helper with WS_VISIBLE set.
        internal static bool IsHiddenHelper(UIA3Automation automation,MsaaInstallerWorker.Target target,int pid){
            if(target.Pid!=pid||target.Title!="")return false;
            var pane=automation.FromHandle(target.Window);
            return pane.ClassName=="Internet Explorer_Hidden"&&pane.ControlType==ControlType.Pane&&
                pane.IsOffscreen&&pane.BoundingRectangle.IsEmpty&&pane.FindAllChildren().Length==0;
        }
        static string? Advance62147(UIA3Automation automation,AutomationElement window,Dictionary<int,DateTime> tracked,
            HashSet<string> done,Session session,Action beforeStep,int pid,DateTime start,bool bundle){
            const string changed="Game Ready · проверка окна установки";
            if(window.Name!="Программа установки NVIDIA"||window.ClassName!="NVISetupFrame")return null;
            var first=Observe62147(window,pid,done,bundle);
            if(first.Element==null)return null;
            if(!KnownInstaller(pid,start))return changed;
            var terms=first.Id is "1017" or "1027"||first.Id=="1015"&&first.Element.Name.Contains("NVIDIA App");
            if(terms&&(!bundle||!KnownTerms(pid)))return ConsentMessage;
            beforeStep();
            var living=ProcessTree.Update(tracked);
            if(!DesktopReady()||!living.Contains(pid)||
                MsaaInstallerWorker.Visible(living).Where(t=>!IsHiddenHelper(automation,t,pid)).ToArray() is not [var visible]||
                visible.Pid!=pid||visible.Title!=window.Name||!MsaaInstallerWorker.Valid(visible))return changed;
            var fresh=automation.FromHandle(visible.Window);
            if(!automation.Compare(fresh,window))return changed;
            var second=Observe62147(fresh,pid,done,bundle);
            if(first.Id!=second.Id||second.Element is not {} button||!automation.Compare(first.Element,button)||
               button.Properties.ProcessId.ValueOrDefault!=pid||button.IsOffscreen||!button.IsEnabled||
               !ProcessTree.Update(tracked).Contains(pid)||!DesktopReady())return changed;
            if(terms&&(!bundle||!KnownTerms(pid)))return ConsentMessage;
            beforeStep();
            session.Remember(pid,start);
            if(second.Id=="1017"){
                if(button.Patterns.Scroll.PatternOrDefault is not {} scroll||!scroll.VerticallyScrollable.Value||
                    !done.Add(Scrolled))return ConsentMessage;
                scroll.SetScrollPercent(-1,100);
                return "FlaUI: "+Scrolled;
            }
            if(!button.Patterns.Invoke.IsSupported)return changed;
            var action=second.Id switch{"1015"=>terms?Both:Express,"1027"=>Accepted,
                "1022"=>Next,"1019"=>Close,_=>throw new InvalidDataException()};
            if(!done.Add(action))return changed;
            button.Patterns.Invoke.Pattern.Invoke();
            return "FlaUI: "+action;
        }
    }
}
