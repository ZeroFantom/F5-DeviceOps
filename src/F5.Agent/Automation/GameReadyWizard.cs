using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace F5.AgentInternal.Automation;

internal static partial class Program {
    // Desktop Game Ready WHQL. Model selection, package verification and final
    // version verification belong to VendorUpdates. Never infer success from Close.
    static class GameReadyWizard {
        const string Kind="update-nvidia-driver";
        internal const string Failed="nv-driver-failure", Package="nv-driver-package", Cpp="nv-driver-cpp";
        internal const string Only="Только графический драйвер", Next="Далее", Later="Перезагрузить позже", Close="Закрыть";
        internal sealed class Review(string code):Exception { internal string Code=>code; }
        internal static string Detail(string code)=>code switch{
            Failed=>"Game Ready · установщик сообщил об ошибке. Проверьте список компонентов и совместимость драйвера на ПК.",
            Cpp=>"Game Ready · ошибка пакета 0xe06d7363. Проверьте установщик и версию на ПК.",
            Package=>"Game Ready · ошибка пакета NVIDIA. Проверьте окно установки и версию на ПК.",
            _=>throw new InvalidDataException()
        };
        internal static bool Completed(HashSet<string> done)=>done.Contains(Next)&&(done.Contains(Close)||done.Contains(Later));
        static string Caption(string? s)=>(s??"").Replace("&","").Trim().ToUpperInvariant();
        sealed record Item(string Name,ControlType Type,bool Enabled,bool? Selected=false,bool Consent=false);
        readonly record struct Plan(string? Action,string Status,int Index=-1);
        static Plan Decide(Item[] items,HashSet<string> done){
            bool Has(params string[] labels)=>items.Any(i=>labels.Contains(Caption(i.Name)));
            int[] Find(ControlType type,params string[] labels)=>Enumerable.Range(0,items.Length)
                .Where(n=>items[n].Type==type&&items[n].Enabled&&labels.Contains(Caption(items[n].Name))).ToArray();
            Plan Wait(string text)=>new(null,"Game Ready · "+text);
            if(Has("NVIDIA INSTALLER FAILED","НЕ УДАЛОСЬ УСТАНОВИТЬ ПРОГРАММНОЕ ОБЕСПЕЧЕНИЕ NVIDIA",
                "NVIDIA INSTALLER CANNOT CONTINUE","ПРОДОЛЖИТЬ УСТАНОВКУ NVIDIA НЕВОЗМОЖНО","СБОЙ","FAILED"))
                throw new Review(Failed);
            var radios=items.Count(i=>i.Type==ControlType.RadioButton);
            var only=Find(ControlType.RadioButton,"ГРАФИЧЕСКИЙ ДРАЙВЕР NVIDIA","NVIDIA GRAPHICS DRIVER");
            var both=Find(ControlType.RadioButton,"ГРАФИЧЕСКИЙ ДРАЙВЕР NVIDIA И NVIDIA APP","NVIDIA GRAPHICS DRIVER AND NVIDIA APP");
            var consent=items.Any(i=>i.Consent||InstallerConsent.Required(i.Name,null));
            if(only.Length!=0||both.Length!=0){
                if(only.Length!=1||both.Length!=1||radios!=2)return Wait("проверьте выбранные компоненты на ПК");
                if(items[only[0]].Selected==false&&items[both[0]].Selected==true&&!done.Contains(Only)&&!done.Contains(Next))
                    return new(Only,"",only[0]);
                if(items[only[0]].Selected!=true||items[both[0]].Selected!=false)
                    return Wait("выберите на ПК только графический драйвер NVIDIA");
            }
            if(consent)return Wait("ожидается решение по лицензии на ПК. Выберите только графический драйвер NVIDIA.");
            if(Has("ПАРАМЕТРЫ ВЫБОРОЧНОЙ УСТАНОВКИ","CUSTOM INSTALLATION OPTIONS","ВЫПОЛНИТЬ ЧИСТУЮ УСТАНОВКУ","PERFORM A CLEAN INSTALLATION"))
                return Wait("выборочная установка требует проверки компонентов и профилей на ПК");
            var next=Find(ControlType.Button,"ДАЛЕЕ","NEXT");
            var close=Find(ControlType.Button,"ЗАКРЫТЬ","CLOSE");
            var later=Find(ControlType.Button,"ПЕРЕЗАГРУЗИТЬ ПОЗЖЕ","RESTART LATER");
            if(next.Length+close.Length+later.Length>1)return Wait("несколько доступных действий, проверьте окно");
            if(Has("INSTALLATION OPTIONS","ПАРАМЕТРЫ УСТАНОВКИ")&&!done.Contains(Next)){
                var express=Find(ControlType.RadioButton,"ЭКСПРЕСС (РЕКОМЕНДУЕТСЯ)","EXPRESS (RECOMMENDED)");
                var custom=Find(ControlType.RadioButton,"ВЫБОРОЧНАЯ УСТАНОВКА (ДОПОЛНИТЕЛЬНЫЕ ПАРАМЕТРЫ)","CUSTOM (ADVANCED)");
                if(radios==2&&express is [var e]&&custom is [var c]&&items[e].Selected==true&&items[c].Selected==false&&
                   !items.Any(i=>i.Type==ControlType.CheckBox)&&next is [var n])return new(Next,"",n);
                return Wait("проверьте выбор экспресс-установки на ПК");
            }
            if(Has("NVIDIA INSTALLER HAS FINISHED","УСТАНОВКА NVIDIA ЗАВЕРШЕНА","INSTALL COMPLETE","УСТАНОВКА ЗАВЕРШЕНА")&&
                done.Contains(Next)&&!Completed(done)){
                if(items.Any(i=>i.Type==ControlType.CheckBox&&i.Selected!=false))return Wait("проверьте дополнительные действия на ПК");
                if(later is [var l])return new(Later,"",l);
                if(close is [var x])return new(Close,"",x);
            }
            return Wait(Completed(done)?"ожидание закрытия установщика":"ожидание следующего экрана установщика");
        }
        static (Plan Plan,AutomationElement? Control) Observe(AutomationElement window,int pid,HashSet<string> done){
            var controls=window.FindAllDescendants(cf=>cf.ByProcessId(pid).And(cf.ByControlType(ControlType.Text)
                .Or(cf.ByControlType(ControlType.Button)).Or(cf.ByControlType(ControlType.RadioButton))
                .Or(cf.ByControlType(ControlType.CheckBox))));
            if(controls.Length>240)return (new(null,"Game Ready · слишком много элементов окна"),null);
            var items=new List<Item>();var elements=new List<AutomationElement>();
            foreach(var control in controls){
                var type=control.ControlType;
                if(!control.Properties.IsOffscreen.TryGetValue(out var hidden)){
                    if(type!=ControlType.Text)return (new(null,"Game Ready · проверьте окно на ПК"),null);
                    continue;
                }
                if(hidden)continue;
                bool? selected=null;
                if(type==ControlType.RadioButton&&control.Patterns.SelectionItem.IsSupported)
                    selected=control.Patterns.SelectionItem.Pattern.IsSelected.Value;
                if(type==ControlType.CheckBox&&control.Patterns.Toggle.IsSupported)
                    selected=control.Patterns.Toggle.Pattern.ToggleState.Value!=ToggleState.Off;
                var name=control.Properties.Name.ValueOrDefault??"";
                items.Add(new(name,type,control.Properties.IsEnabled.ValueOrDefault,selected,
                    type!=ControlType.Text&&InstallerConsent.Required(name,UiaSupport.OptionalId(control))));
                elements.Add(control);
            }
            var plan=Decide(items.ToArray(),done);
            return (plan,plan.Index<0?null:elements[plan.Index]);
        }
        internal static void CheckPackage(UIA3Automation automation,HashSet<int> living){
            foreach(var dialog in MsaaInstallerWorker.Visible(living)){
                if(!NvidiaAppWorker.PackageError(dialog.Title))continue;
                var code=Package;
                try{
                    var labels=automation.FromHandle(dialog.Window).FindAllDescendants(cf=>cf.ByProcessId(dialog.Pid).And(cf.ByControlType(ControlType.Text)));
                    if(labels.Take(24).Any(l=>NvidiaAppWorker.Classify(l.Properties.Name.ValueOrDefault??"")==NvidiaAppWorker.CppCode))code=Cpp;
                }catch(Exception e) when(e is not OutOfMemoryException){}
                throw new Review(code);
            }
        }
        internal static string Advance(UIA3Automation automation,AutomationElement window,Dictionary<int,DateTime> tracked,
            HashSet<string> done,Action beforeStep,Action<int> checkSignature){
            const string changed="Game Ready · окно изменилось, повторная проверка";
            int pid=window.Properties.ProcessId.ValueOrDefault;
            if(!NvidiaDriver.Contains(window.Name,StringComparer.OrdinalIgnoreCase)||pid<=0)return changed;
            checkSignature(pid);
            var first=Observe(window,pid,done);
            if(first.Control==null)return first.Plan.Status;
            beforeStep();
            var living=ProcessTree.Update(tracked);
            if(!DesktopReady()||!living.Contains(pid)||MsaaInstallerWorker.Visible(living) is not [var visible]||
                visible.Pid!=pid||visible.Title!=window.Name||!MsaaInstallerWorker.Valid(visible))return changed;
            var fresh=automation.FromHandle(visible.Window);
            if(!automation.Compare(fresh,window))return changed;
            var second=Observe(fresh,pid,done);
            if(second.Control is not {} button||second.Plan!=first.Plan||!automation.Compare(first.Control,button)||
                button.Properties.ProcessId.ValueOrDefault!=pid||button.IsOffscreen||!button.IsEnabled||
                InstallerConsent.Required(button.Name,UiaSupport.OptionalId(button)))return changed;
            var action=second.Plan.Action!;
            if(action!=Only&&ManualDecision([fresh],living))return ConsentMessage;
            if(!ProcessTree.Update(tracked).Contains(pid)||!DesktopReady())return changed;
            beforeStep();
            if(action==Only){
                if(!button.Patterns.SelectionItem.IsSupported)return "Game Ready · выберите только графический драйвер на ПК";
                button.Patterns.SelectionItem.Pattern.Select();
            }else{
                if(!button.Patterns.Invoke.IsSupported)throw new UiaSupport.UnsupportedOperation();
                button.Patterns.Invoke.Pattern.Invoke();
            }
            done.Add(action);
            return "FlaUI: "+action;
        }
        internal static void SelfTest(){
            Item Radio(string label,bool active)=>new(label,ControlType.RadioButton,true,active);
            Item Text(string label)=>new(label,ControlType.Text,true);
            Item Button(string label)=>new(label,ControlType.Button,true);
            Item[] components=[Radio("Графический драйвер NVIDIA",false),Radio("Графический драйвер NVIDIA и NVIDIA App",true),Button("ПРИНИМАЮ. ПРОДОЛЖИТЬ")];
            Item[] express=[Text("Параметры установки "),Radio("&Экспресс (рекомендуется)",true),
                Radio("Выборочная установка (дополнительные параметры)",false),Button("&Далее")];
            Item[] success=[Text("Установка NVIDIA завершена"),Button("Закрыть")];
            if(Decide(components,[]).Action!=Only||Decide(components,[Only]).Action!=null||
               Decide([Button("AGREE AND CONTINUE")],[]).Action!=null||Decide(express,[]).Action!=Next||
               Decide(express,[Next]).Action!=null||Decide([..express,Button("Next")],[]).Action!=null||
               Decide([..express,Button("Accept")],[]).Action!=null||
               Decide([Text("Custom installation options"),Button("Next")],[]).Action!=null||
               Decide([Button("Close")],[Next]).Action!=null||Decide(success,[]).Action!=null||
               Decide(success,[Next]).Action!=Close||Decide([Text("Install Complete"),Button("Restart now")],[Next]).Action!=null||
               Decide([Text("Install Complete"),Button("Restart later")],[Next]).Action!=Later||
               Completed([Next])||!Completed([Next,Later]))throw new InvalidOperationException("Game Ready dialog contract");
            foreach(var text in new[]{"NVIDIA Installer failed","Продолжить установку NVIDIA невозможно","Сбой"}){
                try{Decide([Text(text),..success],[Next]);throw new InvalidOperationException("False success");}catch(Review){}
            }
        }
    }
}
