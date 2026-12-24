using F5.Shared;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace F5.AgentInternal.Automation;

internal static partial class Program {
    sealed partial class NvidiaAppWorker {
        internal const string Scrolled="FlaUI: NVIDIA App · прокрутка условий до конца";
        internal const string Accepted="FlaUI: NVIDIA App · нажата кнопка «Принимаю. Продолжить»";
        const string Accept="ПРИНИМАЮ. ПРОДОЛЖИТЬ", Decline="НЕ УСТАНАВЛИВАТЬ";
        const string License="ЛИЦЕНЗИОННОЕ СОГЛАШЕНИЕ", Privacy="ПОЛИТИКА КОНФИДЕНЦИАЛЬНОСТИ NVIDIA";
        const string Version="ВЕРСИЯ: 11.0.9.603";
        enum Action603 { Review, Scroll, Wait, Invoke }
        sealed record Page603(string[] Headings,string[] Links,string[] Buttons,string Digest,double Position,bool Enabled);
        sealed record View603(Page603 Page,AutomationElement Pane,AutomationElement Button);
        bool accepted;
        int scrolls;
        (nint Handle,int Pid,DateTime Start)? scrolledWindow;
        static Action603 Plan603(Page603 page,bool allowed,int count,bool invoked){
            if(!allowed||invoked||page.Digest!=GameReadyWizard.ConsentDigest||
               page.Position is not (>=0 and <=100)||page.Buttons.Length!=2||
               !page.Buttons.Contains(Accept)||!page.Buttons.Contains(Decline)||
               page.Links.Length!=2||!page.Links.Contains(License)||!page.Links.Contains(Privacy))return Action603.Review;
            var labels=page.Headings;
            if(!(labels.Count(t=>t=="NVIDIA APP "+Version)==1||
                 labels.Count(t=>t=="NVIDIA APP")==1&&labels.Count(t=>t==Version)==1))return Action603.Review;
            if(count==0||page.Position!=100)return count<3?Action603.Scroll:Action603.Review;
            return page.Enabled?Action603.Invoke:Action603.Wait;
        }
        static View603? Read603(AutomationElement window,int pid){
            if(window.Properties.ProcessId.ValueOrDefault!=pid||window.Name!="NVIDIA"||
               !window.IsEnabled||window.IsOffscreen)return null;
            var elements=window.FindAllDescendants();
            if(elements.Length>120)return null;
            List<string> headings=[],links=[],buttons=[];
            AutomationElement? pane=null,button=null;
            double position=-1;
            foreach(var e in elements){
                var type=e.ControlType;
                if(type is ControlType.TitleBar or ControlType.MenuBar or ControlType.MenuItem or ControlType.Image)continue;
                if(!e.Properties.IsOffscreen.TryGetValue(out var hidden))return null;
                if(hidden)continue;
                if(e.Properties.ProcessId.ValueOrDefault!=pid)return null;
                if(TitleButton(e))continue;
                var name=e.Properties.Name.ValueOrDefault??"";
                var label=Caption(name);
                if(type==ControlType.Button){
                    buttons.Add(label);
                    if(label==Accept)button=e;
                    else if(label!=Decline||!e.IsEnabled)return null;
                }else if(type==ControlType.Hyperlink||type==ControlType.Text&&label is License or Privacy){
                    links.Add(label);
                }else if(type is ControlType.Text or ControlType.Pane or ControlType.Document){
                    if(GameReadyWizard.TextDigest(name)==GameReadyWizard.ConsentDigest){
                        if(pane!=null||!e.IsEnabled||e.Patterns.Scroll.PatternOrDefault is not {} scroll||
                           !scroll.VerticallyScrollable.TryGetValue(out var canScroll)||!canScroll||
                           !scroll.VerticalScrollPercent.TryGetValue(out position))return null;
                        pane=e;
                    }else{
                        if(label.Contains("ПЕРЕЗАГРУЗ")||label.Contains("ОШИБК")||label.Contains("0X8007")||
                           label.Contains("НЕ УДАЛОСЬ")||label.Contains("REBOOT")||label.Contains("FAILED"))return null;
                        headings.Add(System.Text.RegularExpressions.Regex.Replace(label,@"\s+"," "));
                    }
                }else if(type!=ControlType.ScrollBar)return null;
            }
            if(pane==null||button==null)return null;
            return new(new(headings.ToArray(),links.ToArray(),buttons.ToArray(),GameReadyWizard.ConsentDigest,position,button.IsEnabled),pane,button);
        }
        string? AdvanceTerms(UIA3Automation automation,AutomationElement window,MsaaInstallerWorker.Target target,
            DateTime start,Func<bool> authorized,Action beforeStep){
            var identity=(target.Window,target.Pid,start);
            if(approvedSetup==null||packageFailure!=null||accepted||scrolledWindow!=null&&scrolledWindow!=identity)return null;
            if(Read603(window,target.Pid) is not {} first)return null;
            var plan=Plan603(first.Page,true,scrolls,accepted);
            if(plan==Action603.Review)return null;
            if(plan==Action603.Wait)return "NVIDIA App · условия прокручены до конца, ожидаем доступности кнопки";
            beforeStep();
            if(!authorized())return null;
            try{
                if(!NvidiaAppPayload.TermsMatch(target.Pid,start,approvedSetup))return null;
            }catch(InvalidDataException){throw new Review(IntegrityCode);}
            var current=automation.FromHandle(target.Window);
            if(!automation.Compare(window,current)||Read603(current,target.Pid) is not {} next||
               !automation.Compare(first.Pane,next.Pane)||!automation.Compare(first.Button,next.Button)||
               Plan603(next.Page,true,scrolls,accepted)!=plan||!authorized())return null;
            beforeStep();
            if(plan==Action603.Scroll){
                if(next.Pane.Patterns.Scroll.PatternOrDefault is not {} scroll)return null;
                scrolledWindow=identity;
                scrolls++;
                attempted=true;
                scroll.SetScrollPercent(-1,100);
                return Scrolled;
            }
            if(next.Button.Patterns.Invoke.PatternOrDefault is not {} invoke||!next.Button.IsEnabled||
               next.Pane.Patterns.Scroll.Pattern.VerticalScrollPercent.Value!=100||!authorized())return null;
            // Mark before dispatch. A COM exception does not prove the action failed.
            accepted=attempted=true;
            invoke.Invoke();
            return Accepted;
        }
        static void TermsSelfTest(){
            Page603 page=new(["NVIDIA APP",Version],[License,Privacy],[Decline,Accept],GameReadyWizard.ConsentDigest,100,true);
            bool Valid(Page603 p,int count,Action603 goal)=>Plan603(p,true,count,false)==goal;
            if(!Valid(page with{Position=0,Enabled=false},0,Action603.Scroll)||!Valid(page,0,Action603.Scroll)||
               !Valid(page with{Position=99.99},1,Action603.Scroll)||!Valid(page with{Position=99.99},3,Action603.Review)||
               !Valid(page with{Enabled=false},1,Action603.Wait)||!Valid(page,1,Action603.Invoke)||
               Plan603(page,false,1,false)!=Action603.Review||Plan603(page,true,1,true)!=Action603.Review||
               !IsActionProgress(Scrolled)||!IsActionProgress(Accepted)||
               !NvidiaAppPayload.Prepared(Kind,InstallerProtocol.NvidiaApp1109603,Path.Combine("nvapp","setup.exe"))||
               NvidiaAppPayload.Prepared(Kind,InstallerProtocol.NvidiaApp1109603,"installer.exe")||
               NvidiaAppPayload.Prepared(Kind,new string('A',64),Path.Combine("nvapp","setup.exe")))
                throw new InvalidOperationException("Standalone NVIDIA App scroll and invocation contract");
            foreach(var bad in new[]{page with{Headings=["NVIDIA APP","ВЕРСИЯ: 11.0.9.585"]},page with{Buttons=[Accept,Accept]},
                page with{Buttons=[Accept,Decline,"OK"]},page with{Links=[License]},page with{Digest="other"},
                page with{Position=double.NaN},page with{Position=-1},page with{Position=101}})
                if(!Valid(bad,1,Action603.Review))throw new InvalidOperationException("Unrecognized NVIDIA App consent");
        }
    }
}
