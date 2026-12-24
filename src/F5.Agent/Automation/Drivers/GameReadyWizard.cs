using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using AccessibleState=FlaUI.Core.WindowsAPI.AccessibilityState;
using AccessibleRole=FlaUI.Core.WindowsAPI.AccessibilityRole;

namespace F5.AgentInternal.Automation;

internal static partial class Program {
    // Desktop Game Ready WHQL. Model selection, package verification and final
    // version verification belong to VendorUpdates. Never infer success from Close.
    static partial class GameReadyWizard {
        const string Kind=CommandId.UpdateNvidiaDriver;
        internal const string Failed="nv-driver-failure", Package="nv-driver-package", Cpp="nv-driver-cpp", Reboot="nv-driver-reboot";
        internal const string Only="Только графический драйвер", Next="Далее", Later="Перезагрузить позже", Close="Закрыть";
        internal sealed class Review(string code):Exception { internal string Code=>code; }
        internal static string Detail(string code)=>code switch{
            Reboot=>"Game Ready · для продолжения установки NVIDIA требуется перезагрузка. F5 перезагружает ПК только по отдельной подтверждённой команде. Затем повторите проверку NVIDIA и выберите в F5 Setup «Проверить незавершённую автоматизацию».",
            Failed=>"Game Ready · установщик сообщил об ошибке. Проверьте список компонентов и совместимость драйвера на ПК.",
            Cpp=>"Game Ready · ошибка пакета 0xe06d7363. Проверьте установщик и версию на ПК.",
            Package=>"Game Ready · ошибка пакета NVIDIA. Проверьте окно установки и версию на ПК.",
            _=>throw new InvalidDataException()
        };
        const string ProgressSeen="nv-install-observed",NoShortcut="Снять создание ярлыка NVIDIA App",NoStart="Снять запуск NVIDIA App";
        internal static bool Completed(HashSet<string> done)=>(done.Contains(Next)||done.Contains(ProgressSeen))&&(done.Contains(Close)||done.Contains(Later));
        internal sealed class Session {
            (int Pid,DateTime Start)? installer;
            internal bool Same(int pid,DateTime start)=>installer==null||installer==(pid,start);
            internal void Remember(int pid,DateTime start)=>installer??=(pid,start);
        }
        static string Caption(string? s)=>(s??"").Replace("&","").Trim().ToUpperInvariant();
        sealed record Item(string Name,ControlType Type,bool Enabled,bool? Selected=false,bool Consent=false);
        readonly record struct Plan(string? Action,string Status,int Index=-1,bool Installing=false);
        static Plan Decide(Item[] items,HashSet<string> done,bool bundle=false){
            bool Has(params string[] labels)=>items.Any(i=>labels.Contains(Caption(i.Name)));
            int[] Find(ControlType type,params string[] labels)=>Enumerable.Range(0,items.Length)
                .Where(n=>items[n].Type==type&&items[n].Enabled&&labels.Contains(Caption(items[n].Name))).ToArray();
            Plan Wait(string text)=>new(null,"Game Ready · "+text);
            // SetupNeedRebootCheck blocks installation. Distinguish it from the
            // optional Restart later action on a successful final page.
            if(Has("ТРЕБУЕТСЯ ПЕРЕЗАГРУЗИТЬ СИСТЕМУ. ПЕРЕЗАГРУЗИТЕ СИСТЕМУ И ПОВТОРИТЕ ПОПЫТКУ.",
                   "A SYSTEM RESTART IS REQUIRED. RESTART THE SYSTEM AND TRY AGAIN.",
                   "ПЕРЕЗАГРУЗИТЕ СИСТЕМУ И ПОВТОРИТЕ ПОПЫТКУ.","RESTART THE SYSTEM AND TRY AGAIN."))
                throw new Review(Reboot);
            if(Has("NVIDIA INSTALLER FAILED","НЕ УДАЛОСЬ УСТАНОВИТЬ ПРОГРАММНОЕ ОБЕСПЕЧЕНИЕ NVIDIA",
                "NVIDIA INSTALLER CANNOT CONTINUE","ПРОДОЛЖИТЬ УСТАНОВКУ NVIDIA НЕВОЗМОЖНО","СБОЙ","FAILED"))
                throw new Review(Failed);
            var radios=items.Count(i=>i.Type==ControlType.RadioButton);
            var only=Find(ControlType.RadioButton,"ГРАФИЧЕСКИЙ ДРАЙВЕР NVIDIA","NVIDIA GRAPHICS DRIVER");
            var both=Find(ControlType.RadioButton,"ГРАФИЧЕСКИЙ ДРАЙВЕР NVIDIA И NVIDIA APP","NVIDIA GRAPHICS DRIVER AND NVIDIA APP");
            // NVI2's sidebar keeps the non-interactive SBeula text on every
            // screen. The page heading, instructions and actions are distinct.
            // Never suppress a decision on a button, checkbox or radio.
            var consent=items.Any(i=>i.Consent||
                !(i.Type==ControlType.Text&&Caption(i.Name) is "ЛИЦЕНЗИЯ" or "LICENSE")&&
                InstallerConsent.Required(i.Name,null));
            if(only.Length!=0||both.Length!=0){
                if(bundle)return Wait("проверьте выбор Game Ready и NVIDIA App и условия на ПК");
                if(only.Length!=1||both.Length!=1||radios!=2)return Wait("проверьте выбранные компоненты на ПК");
                if(items[only[0]].Selected==false&&items[both[0]].Selected==true&&!done.Contains(Only)&&!done.Contains(Next))
                    return new(Only,"",only[0]);
                if(items[only[0]].Selected!=true||items[both[0]].Selected!=false)
                    return Wait("выберите на ПК только графический драйвер NVIDIA");
            }
            var decisions=items.Where(i=>i.Type==ControlType.Button&&Caption(i.Name) is
                "ПРИНИМАЮ. ПРОДОЛЖИТЬ" or "AGREE AND CONTINUE").ToArray();
            if(decisions is [{Enabled:false}])
                return Wait("кнопка согласия пока недоступна. Прочитайте условия на ПК и прокрутите текст до конца.");
            if(decisions is [{Enabled:true}])return Wait("найдена доступная кнопка «Принимаю. Продолжить». Ожидается решение на ПК.");
            if(consent)return Wait("ожидается решение по лицензии на ПК. Проверьте выбранные компоненты.");
            if(Has("ПОДГОТОВКА К УСТАНОВКЕ","PREPARING FOR INSTALL","PREPARING FOR INSTALLATION","ВЫПОЛНЯЕТСЯ УСТАНОВКА","INSTALLATION IN PROGRESS"))
                return new(null,"Game Ready · установка выполняется. Дождитесь завершения мастера NVIDIA",Installing:true);
            if(Has("ПАРАМЕТРЫ ВЫБОРОЧНОЙ УСТАНОВКИ","CUSTOM INSTALLATION OPTIONS","ВЫПОЛНИТЬ ЧИСТУЮ УСТАНОВКУ","PERFORM A CLEAN INSTALLATION"))
                return Wait("выборочная установка требует проверки компонентов и профилей на ПК");
            var next=Find(ControlType.Button,"ДАЛЕЕ","NEXT");
            var close=Find(ControlType.Button,"ЗАКРЫТЬ","CLOSE");
            var later=Find(ControlType.Button,"ПЕРЕЗАГРУЗИТЬ ПОЗЖЕ","RESTART LATER");
            if(next.Length+close.Length+later.Length>1)return Wait("несколько доступных действий, проверьте окно");
            if(Has("INSTALLATION OPTIONS","ПАРАМЕТРЫ УСТАНОВКИ")&&!done.Contains(Next)&&!done.Contains(ProgressSeen)){
                var express=Find(ControlType.RadioButton,"ЭКСПРЕСС (РЕКОМЕНДУЕТСЯ)","EXPRESS (RECOMMENDED)");
                var custom=Find(ControlType.RadioButton,"ВЫБОРОЧНАЯ УСТАНОВКА (ДОПОЛНИТЕЛЬНЫЕ ПАРАМЕТРЫ)","CUSTOM (ADVANCED)");
                if(radios==2&&express is [var e]&&custom is [var c]&&items[e].Selected==true&&items[c].Selected==false&&
                   !items.Any(i=>i.Type==ControlType.CheckBox)&&next is [var n])return new(Next,"",n);
                return Wait("проверьте выбор экспресс-установки на ПК");
            }
            if(Has("NVIDIA INSTALLER HAS FINISHED","УСТАНОВКА NVIDIA ЗАВЕРШЕНА","INSTALL COMPLETE","УСТАНОВКА ЗАВЕРШЕНА")&&
                (done.Contains(Next)||done.Contains(ProgressSeen))&&!Completed(done)){
                var checks=items.Where(i=>i.Type==ControlType.CheckBox).ToArray();
                if(checks.Length>0){
                    var shortcut=Find(ControlType.CheckBox,"СОЗДАТЬ ЯРЛЫК НА РАБОЧЕМ СТОЛЕ ДЛЯ NVIDIA APP","CREATE DESKTOP SHORTCUT FOR NVIDIA APP","CREATE A DESKTOP SHORTCUT FOR NVIDIA APP");
                    var start=Find(ControlType.CheckBox,"ЗАПУСТИТЬ NVIDIA APP","LAUNCH NVIDIA APP");
                    if(checks.Length!=2||checks.Any(c=>c.Selected==null)||shortcut is not [var s]||start is not [var a]||
                       close.Length!=1||radios!=0||items.Count(i=>i.Type==ControlType.Button&&i.Enabled)!=1)
                        return Wait("проверьте дополнительные действия на ПК");
                    // Driver-only command. Deselect each known post-install action once, then read both again.
                    if(items[s].Selected==true)return done.Contains(NoShortcut)?Wait("проверьте флажок ярлыка на ПК"):new(NoShortcut,"",s);
                    if(items[a].Selected==true)return done.Contains(NoStart)?Wait("проверьте флажок запуска на ПК"):new(NoStart,"",a);
                }
                if(later is [var l])return new(Later,"",l);
                if(close is [var x])return new(Close,"",x);
            }
            return Wait(Completed(done)?"ожидание закрытия установщика":"ожидание следующего экрана установщика");
        }
        static bool? LegacySelection(AccessibleRole role,AccessibleState state){
            const AccessibleState invalid=AccessibleState.STATE_SYSTEM_UNAVAILABLE|AccessibleState.STATE_SYSTEM_MIXED|
                AccessibleState.STATE_SYSTEM_INVISIBLE|AccessibleState.STATE_SYSTEM_OFFSCREEN|AccessibleState.STATE_SYSTEM_BUSY;
            if(role!=AccessibleRole.ROLE_SYSTEM_RADIOBUTTON||(state&invalid)!=0)return null;
            return (state&(AccessibleState.STATE_SYSTEM_CHECKED|AccessibleState.STATE_SYSTEM_SELECTED))!=0;
        }
        static bool? Selection(AutomationElement control){
            if(control.Patterns.SelectionItem.IsSupported&&control.Patterns.SelectionItem.Pattern.IsSelected.TryGetValue(out var selected))
                return selected;
            if(!control.Patterns.LegacyIAccessible.IsSupported)return null;
            var legacy=control.Patterns.LegacyIAccessible.Pattern;
            return legacy.Role.TryGetValue(out var role)&&legacy.State.TryGetValue(out var state)?LegacySelection(role,state):null;
        }
        static (Plan Plan,AutomationElement? Control) Observe(AutomationElement window,int pid,HashSet<string> done,bool bundle){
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
                if(type==ControlType.RadioButton)selected=Selection(control);
                if(type==ControlType.CheckBox&&control.Patterns.Toggle.IsSupported)
                    selected=control.Patterns.Toggle.Pattern.ToggleState.Value switch{ToggleState.On=>true,ToggleState.Off=>false,_=>null};
                var name=control.Properties.Name.ValueOrDefault??"";
                items.Add(new(name,type,control.Properties.IsEnabled.ValueOrDefault,selected,
                    type!=ControlType.Text&&InstallerConsent.Required(name,UiaSupport.OptionalId(control))));
                elements.Add(control);
            }
            var plan=Decide(items.ToArray(),done,bundle);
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
            HashSet<string> done,Session session,Action beforeStep,Action<int> checkSignature,string digest,bool bundle){
            const string changed="Game Ready · окно изменилось, повторная проверка";
            int pid=window.Properties.ProcessId.ValueOrDefault;
            if(!NvidiaDriver.Contains(window.Name,StringComparer.OrdinalIgnoreCase)||pid<=0)return changed;
            checkSignature(pid);
            if(!tracked.TryGetValue(pid,out var start)||!session.Same(pid,start))return changed;
            if(PackageHash.Equals(digest,StringComparison.OrdinalIgnoreCase)&&
               Advance62147(automation,window,tracked,done,session,beforeStep,pid,start,bundle) is {} result)return result;
            var first=Observe(window,pid,done,bundle);
            if(first.Plan.Installing){
                session.Remember(pid,start);
                done.Add(ProgressSeen);
            }
            if(first.Control==null)return first.Plan.Status;
            beforeStep();
            var living=ProcessTree.Update(tracked);
            if(!DesktopReady()||!living.Contains(pid)||MsaaInstallerWorker.Visible(living) is not [var visible]||
                visible.Pid!=pid||visible.Title!=window.Name||!MsaaInstallerWorker.Valid(visible))return changed;
            var fresh=automation.FromHandle(visible.Window);
            if(!automation.Compare(fresh,window))return changed;
            var second=Observe(fresh,pid,done,bundle);
            if(second.Control is not {} button||second.Plan!=first.Plan||!automation.Compare(first.Control,button)||
                button.Properties.ProcessId.ValueOrDefault!=pid||button.IsOffscreen||!button.IsEnabled||
                InstallerConsent.Required(button.Name,UiaSupport.OptionalId(button)))return changed;
            var action=second.Plan.Action!;
            if(action!=Only&&ManualDecision([fresh],living))return ConsentMessage;
            if(!ProcessTree.Update(tracked).Contains(pid)||!DesktopReady())return changed;
            beforeStep();
            session.Remember(pid,start);
            if(action is NoShortcut or NoStart){
                if(!button.Patterns.Toggle.IsSupported||button.Patterns.Toggle.Pattern.ToggleState.Value!=ToggleState.On)return changed;
                button.Patterns.Toggle.Pattern.Toggle();
            }else if(action==Only){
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
            Contract62147();
            Item Radio(string label,bool active)=>new(label,ControlType.RadioButton,true,active);
            Item Text(string label)=>new(label,ControlType.Text,true);
            Item Button(string label)=>new(label,ControlType.Button,true);
            Item[] components=[Radio("Графический драйвер NVIDIA",false),Radio("Графический драйвер NVIDIA и NVIDIA App",true),Button("ПРИНИМАЮ. ПРОДОЛЖИТЬ")];
            Item[] express=[Text("Параметры установки "),Radio("&Экспресс (рекомендуется)",true),
                Radio("Выборочная установка (дополнительные параметры)",false),Button("&Далее")];
            Item[] success=[Text("Установка NVIDIA завершена"),Button("Закрыть")];
            Item Shortcut(bool? value)=>new("Создать ярлык на рабочем столе для NVIDIA App",ControlType.CheckBox,true,value);
            Item Start(bool? value)=>new("Запустить NVIDIA App",ControlType.CheckBox,true,value);
            var session=new Session();
            session.Remember(7,DateTime.UnixEpoch);
            if(!session.Same(7,DateTime.UnixEpoch)||session.Same(8,DateTime.UnixEpoch)||session.Same(7,DateTime.UnixEpoch.AddSeconds(1))||
               !Decide([Text("Лицензия"),Text("Подготовка к установке")],[]).Installing||
               !Decide([Text("Preparing for install")],[]).Installing||
               Decide([..success,Shortcut(true),Start(true)],[ProgressSeen]).Action!=NoShortcut||
               Decide([..success,Shortcut(true),Start(true)],[ProgressSeen,NoShortcut]).Action!=null||
               Decide([..success,Shortcut(false),Start(true)],[Next]).Action!=NoStart||
               Decide([..success,Shortcut(false),Start(false)],[ProgressSeen]).Action!=Close||
               Decide([..success,Shortcut(null),Start(true)],[Next]).Action!=null||
               Decide([..success,Shortcut(true),Start(false),Button("Restart now")],[Next]).Action!=null||
               Decide([..success,Shortcut(true),new("Дополнительно",ControlType.CheckBox,true,true)],[Next]).Action!=null||
               Decide([..success,Shortcut(true),Start(true)],[]).Action!=null||
               Decide([..express],[ProgressSeen]).Action!=null||!Completed([ProgressSeen,Close])||Completed([ProgressSeen]))
                throw new InvalidOperationException("Game Ready progress and optional NVIDIA App actions");
            var read=Decide([Text("Лицензия"),Radio("Графический драйвер NVIDIA и NVIDIA App",false),
                Radio("Графический драйвер NVIDIA",true),new("ПРИНИМАЮ. ПРОДОЛЖИТЬ",ControlType.Button,false)],[Only]);
            if(read.Action!=null||!read.Status.Contains("прокрутите")||
               Decide([Text("Лицензия"),Button("ПРИНИМАЮ. ПРОДОЛЖИТЬ")],[Only]).Action!=null||
               LegacySelection(AccessibleRole.ROLE_SYSTEM_RADIOBUTTON,AccessibleState.STATE_SYSTEM_CHECKED)!=true||
               LegacySelection(AccessibleRole.ROLE_SYSTEM_RADIOBUTTON,0)!=false||
               LegacySelection(AccessibleRole.ROLE_SYSTEM_RADIOBUTTON,AccessibleState.STATE_SYSTEM_MIXED)!=null||
               LegacySelection(AccessibleRole.ROLE_SYSTEM_CHECKBUTTON,AccessibleState.STATE_SYSTEM_CHECKED)!=null)
                throw new InvalidOperationException("NVIDIA license review and radio selection");
            if(Decide([Text("Лицензия"),..express],[]).Action!=Next||
               Decide([Text("License"),..success],[Next]).Action!=Close||
               Decide([Text("Лицензия"),Button("ПРИНИМАЮ. ПРОДОЛЖИТЬ"),..express],[]).Action!=null||
               Decide([Text("Лицензионное соглашение NVIDIA"),..express],[]).Action!=null||
               Decide([Text("Лицензия"),new("Я согласен",ControlType.CheckBox,true),..express],[]).Action!=null||
               Decide([Text("Лицензия"),Text("Выполняется установка "),..express],[]).Action!=null||
               Decide([Button("License"),..success],[Next]).Action!=null||
               Decide([Text("License"),Button("Next")],[]).Action!=null)
                throw new InvalidOperationException("NVI2 sidebar must not stand in for a license screen");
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
            foreach(var text in new[]{"Требуется перезагрузить систему. Перезагрузите систему и повторите попытку.",
                "A system restart is required. Restart the system and try again.","Restart the system and try again."}){
                try{Decide([Text("Сбой"),Text(text),Button("Restart now"),..success],[Next]);throw new InvalidOperationException("Restart request accepted");}
                catch(Review review) when(review.Code==Reboot&&Detail(review.Code).Contains("отдельной подтверждённой команде")){}
            }
        }
    }
}
