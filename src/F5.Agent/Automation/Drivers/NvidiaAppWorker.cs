using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace F5.AgentInternal.Automation;

internal static partial class Program
{
    // Only the built-in NVIDIA App profile has a second backend. A failed Invoke
    // is never retried: the first backend may already have completed the action.
    sealed partial class NvidiaAppWorker(string? approvedSetup=null)
    {
        const string Kind=CommandId.UpdateNvidiaApp;
        internal const string ErrorCode="nv-package-error", CppCode="nv-package-cpp", DecisionCode="nv-decision",
            FailedCode="nv-app-failed", RebootCode="nv-app-reboot", IoCode="nv-app-io", MissingCode="nv-app-missing",
            IntegrityCode="nv-app-terms-mismatch";
        internal sealed class Review(string reason):Exception { internal string Reason=>reason; }
        internal static string Detail(string reason)=>reason switch{
            IntegrityCode=>"NVIDIA App · изменился установщик или файл условий. Автоматизация остановлена. Проверьте содержимое пакета.",
            CppCode=>"NVIDIA App · ошибка Package 0xe06d7363. Если мастер NVIDIA открыт, завершите его до закрытия Package. Затем проверьте версию на ПК.",
            MissingCode=>"NVIDIA App · ошибка 0x80070002. Проверьте журнал NVIDIA на отсутствие файлов. После выхода из обоих окон повторно распакуйте проверенный пакет.",
            ErrorCode=>"NVIDIA App · ошибка пакета. Проверьте установщик и версию на ПК. Автоматического повтора не было.",
            DecisionCode=>"NVIDIA App · истекло время ожидания решения о лицензии и передаче данных. Проверьте окно и версию на ПК.",
            FailedCode=>"NVIDIA App · мастер сообщил о сбое. Проверьте причину в окне NVIDIA. После удаления компонентов может потребоваться перезагрузка.",
            RebootCode=>"NVIDIA App · установщик запросил перезагрузку. Сохраните работу и перезагрузите ПК вручную. Затем проверьте версию и выберите в F5 Setup «Проверить незавершённую автоматизацию».",
            IoCode=>"NVIDIA App · ошибка ввода-вывода при работе с установщиком. Завершение не подтверждено. Проверьте окно и версию на ПК.",
            _=>throw new InvalidDataException()
        };
        internal static bool PackageError(string title)=>title.Trim().ToLowerInvariant() is
            "package: ошибка" or "package: error" or "package:ошибка" or "package:error";
        internal static string Classify(string message)=>Regex.IsMatch(message,@"(?<![a-z0-9])0xe06d7363(?![a-z0-9])",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)?CppCode:ErrorCode;
        const string ConfirmedFinish="nv-app-finish-confirmed";
        internal static bool Completed(HashSet<string> done)=>done.Contains(ConfirmedFinish)&&done.Contains("Готово");
        static string Caption(string label)=>label.Replace("&","").Trim().ToUpperInvariant();
        enum Screen { Other, Failure, Reboot, Consent, Finish, Review, Missing }
        // Even a restart prompt can display InstallerFinished. Never treat a caption alone as proof.
        static Screen ClassifyScreen(string[] labels,string[] buttons,bool uncertain,bool eligible){
            var text=labels.Concat(buttons).Select(Caption).ToArray();
            if(text.Any(s=>Regex.IsMatch(s,@"(?<![A-Z0-9])0X80070002(?![A-Z0-9])",RegexOptions.CultureInvariant)))return Screen.Missing;
            // The generic failure heading and a more specific constraint can coexist.
            // 0xE4000020 alone only means that some constraint blocked installation.
            if(text.Any(NeedsRestart))return Screen.Reboot;
            if(text.Any(s=>s is "СБОЙ" or "FAILED" or "NVIDIA INSTALLER FAILED" or "NVIDIA INSTALLER CANNOT CONTINUE"
                or "НЕ УДАЛОСЬ УСТАНОВИТЬ ПРОГРАММНОЕ ОБЕСПЕЧЕНИЕ NVIDIA" or "ПРОДОЛЖИТЬ УСТАНОВКУ NVIDIA НЕВОЗМОЖНО"||
                s.StartsWith("ВОЗНИКЛА ПРОБЛЕМА ПРИ ОБНОВЛЕНИИ NVIDIA APP",StringComparison.Ordinal)||
                s.StartsWith("THERE WAS A PROBLEM UPDATING NVIDIA APP",StringComparison.Ordinal)))return Screen.Failure;
            if(text.Any(s=>s.Contains("RESTART")||s.Contains("REBOOT")||s.Contains("ПЕРЕЗАГРУЗ")))return Screen.Reboot;
            if(text.Any(s=>InstallerConsent.Required(s,null)))return Screen.Consent;
            bool finished=labels.Any(s=>Caption(s) is "INSTALL COMPLETE" or "NVIDIA INSTALLER HAS FINISHED"
                or "УСТАНОВКА ЗАВЕРШЕНА" or "УСТАНОВКА NVIDIA ЗАВЕРШЕНА");
            bool terminal=buttons.Any(s=>Caption(s) is "DONE" or "ГОТОВО" or "CLOSE" or "ЗАКРЫТЬ");
            if(!finished&&!terminal)return Screen.Other;
            return eligible&&finished&&terminal&&buttons.Length==1&&!uncertain?Screen.Finish:Screen.Review;
        }
        static bool NeedsRestart(string label)=>label.Contains("ТРЕБУЕТСЯ ПЕРЕЗАГРУЗИТЬ СИСТЕМУ",StringComparison.Ordinal)||
            label.Contains("ПЕРЕЗАГРУЗИТЕ СИСТЕМУ И ПОВТОРИТЕ ПОПЫТКУ",StringComparison.Ordinal)||
            label.Contains("A SYSTEM RESTART IS REQUIRED",StringComparison.Ordinal)||
            label.Contains("RESTART THE SYSTEM AND TRY AGAIN",StringComparison.Ordinal);
        static bool TitleButton(AutomationElement item)=>item.ControlType==ControlType.Button&&item.Parent?.ControlType==ControlType.TitleBar;
        static Screen Inspect(AutomationElement window,int pid,bool eligible){
            var controls=window.FindAllDescendants(cf=>cf.ByProcessId(pid).And(cf.ByControlType(ControlType.Text)
                .Or(cf.ByControlType(ControlType.Button)).Or(cf.ByControlType(ControlType.RadioButton))
                .Or(cf.ByControlType(ControlType.CheckBox)).Or(cf.ByControlType(ControlType.Edit))));
            if(controls.Length>240)return Screen.Review;
            List<string> labels=[],buttons=[];
            bool uncertain=false;
            foreach(var item in controls){
                if(TitleButton(item))continue;
                if(!item.Properties.IsOffscreen.TryGetValue(out var hidden)){uncertain=true;continue;}
                if(hidden)continue;
                if(item.ControlType==ControlType.Text)labels.Add(item.Properties.Name.ValueOrDefault??"");
                else if(item.ControlType==ControlType.Button){
                    var name=item.Properties.Name.ValueOrDefault??"";
                    if(!item.Properties.IsEnabled.ValueOrDefault||InstallerConsent.Required(name,UiaSupport.OptionalId(item)))uncertain=true;
                    buttons.Add(name);
                }else uncertain=true;
            }
            var screen=ClassifyScreen(labels.ToArray(),buttons.ToArray(),uncertain,eligible);
            if(screen==Screen.Missing)throw new Review(MissingCode);
            if(screen==Screen.Failure){
                // Some versions expose the reason as an owner-drawn constraint list.
                // Its text can only refine the reason for stopping. Never use it for input.
                var details=window.FindAllDescendants(cf=>cf.ByProcessId(pid));
                if(details.Take(240).Any(c=>c.Properties.IsOffscreen.TryGetValue(out var hidden)&&!hidden&&
                    NeedsRestart(Caption(c.Properties.Name.ValueOrDefault??""))))throw new Review(RebootCode);
                throw new Review(FailedCode);
            }
            if(screen==Screen.Reboot)throw new Review(RebootCode);
            return screen;
        }
        internal static string? Next(HashSet<string> done,string label,bool verifiedFinish=false){
            var step=Steps(Kind).SingleOrDefault(s=>s.Names.Contains(Caption(label),StringComparer.OrdinalIgnoreCase));
            if(step==null||done.Contains(step.Id)||done.Contains("Готово"))return null;
            return step.Id switch{
                "Готово" when verifiedFinish=>step.Id,
                "Установка" when !done.Contains("Установка")=>step.Id,
                "Обновить версию" when done.Count==0=>step.Id,
                _=>null
            };
        }
        static string PackageCode(UIA3Automation automation,MsaaInstallerWorker.Target dialog){
            // Read only static text in an error box of the verified package. No OK or dismissal.
            var code=ErrorCode;
            try{
                var texts=automation.FromHandle(dialog.Window).FindAllDescendants(cf=>cf.ByProcessId(dialog.Pid)
                    .And(cf.ByControlType(ControlType.Text)));
                if(texts.Take(24).Any(x=>Classify(x.Properties.Name.ValueOrDefault??"")==CppCode))code=CppCode;
            }catch(Exception e) when(e is not OutOfMemoryException){}
            return code;
        }
        // A failing self-extractor can still own the files of a running setup.
        // Observe its signed child without sending input to either window.
        string? packageFailure;
        long firstFailure;
        int? childPid;
        internal string? PackageFailure=>packageFailure;
        static bool WaitForChild(string reason,bool signedChild,bool seenChild,long elapsed)=>
            reason==CppCode&&(signedChild||!seenChild&&elapsed<15000);
        internal static bool MaySwitch(int completed,bool attempted,bool ambiguous)=>completed==0&&!attempted&&!ambiguous;
        readonly MsaaInstallerWorker fallback=new();
        bool useMsaa,attempted;
        (int Pid,DateTime Start)? presented;
        long? waitingSince;
        internal bool AwaitingDecision {get;private set;}
        string lastStatus="";
        internal void Tick(UIA3Automation automation,HashSet<int> living,Dictionary<int,DateTime> tracked,
            int packagePid,Func<int,bool> verifiedSetup,HashSet<string> done,Action<string> progress,Action beforeStep){
            void Status(string text){if(lastStatus!=text){progress(text);lastStatus=text;}}
            bool Trusted(int pid)=>pid==packagePid||verifiedSetup(pid);
            List<MsaaInstallerWorker.Target> Windows(HashSet<int> ids)=>MsaaInstallerWorker.Visible(ids)
                .Where(w=>approvedSetup==null||!GameReadyWizard.IsHiddenHelper(automation,w,packagePid)).ToList();
            var visible=Windows(living);
            foreach(var dialog in visible){
                if(!PackageError(dialog.Title)||!Trusted(dialog.Pid))continue;
                if(dialog.Pid!=packagePid)throw new Review(PackageCode(automation,dialog));
                if(packageFailure==null){
                    packageFailure=PackageCode(automation,dialog);
                    firstFailure=Environment.TickCount64;
                }
                break;
            }
            if(packageFailure!=null){
                var children=visible.Where(w=>w.Pid!=packagePid&&NativeAppTitle(Kind,w.Title)).ToArray();
                if(children is [var child]&&verifiedSetup(child.Pid)){
                    if(childPid!=null&&childPid!=child.Pid)throw new Review(packageFailure);
                    childPid=child.Pid;
                }
                bool alive=childPid is int id&&living.Contains(id)&&verifiedSetup(id);
                if(!WaitForChild(packageFailure,alive,childPid!=null,Environment.TickCount64-firstFailure))
                    throw new Review(packageFailure);
                const string warning="NVIDIA App · ошибка Package 0xe06d7363. Не закрывайте Package до завершения мастера NVIDIA. ";
                if(!alive){Status(warning+"Проверяем запуск мастера.");return;}
                var state=Screen.Other;
                if(children is [var wizard]&&wizard.Pid==childPid&&MsaaInstallerWorker.Valid(wizard)){
                    try{state=Inspect(automation.FromHandle(wizard.Window),wizard.Pid,false);}
                    catch(Exception e) when(UiaSupport.Unsupported(e)){}
                }
                AwaitingDecision=state==Screen.Consent;
                Status(warning+(AwaitingDecision?"В мастере ожидается решение о лицензии и передаче данных.":"Проверьте окно мастера на ПК."));
                return;
            }
            if(visible.Count!=1){
                waitingSince=null;
                Status(visible.Count==0?"NVIDIA App · ожидаем окно установщика":"NVIDIA App · открыто несколько окон, требуется проверка на ПК");
                return;
            }
            var target=visible[0];
            if(!MsaaInstallerWorker.Valid(target)||!(NativeAppTitle(Kind,target.Title)||AllowedTitle(Kind,target.Title))||
                !Trusted(target.Pid)){
                waitingSince=null;
                Status("NVIDIA App · ожидаем подтверждённое окно установщика");
                return;
            }
            bool Authorized(){
                if(!DesktopReady())return false;
                var current=ProcessTree.Update(tracked);
                return current.Contains(target.Pid)&&Windows(current) is [var only]&&
                    only==target&&MsaaInstallerWorker.Valid(target)&&Trusted(target.Pid);
            }
            void Consent(AutomationElement? window=null){
                waitingSince=null;
                AwaitingDecision=true;
                // Evidence of a displayed decision, never of acceptance.
                if(tracked.TryGetValue(target.Pid,out var start))presented=(target.Pid,start);
                if(approvedSetup==null){
                    Status("NVIDIA App · ожидается решение на ПК о лицензии и передаче данных. Автоматическое принятие отключено.");
                    return;
                }
                if(window!=null&&target.Pid==packagePid&&presented==(packagePid,start)){
                    if(accepted){Status("NVIDIA App · действие уже отправлено, ожидаем перехода к установке");return;}
                    try{
                        var result=AdvanceTerms(automation,window,target,start,Authorized,beforeStep);
                        if(result!=null){AwaitingDecision=!accepted;Status(result);return;}
                    }catch(Exception e) when(UiaSupport.Unsupported(e)){
                        Status("NVIDIA App · мастер не предоставил доступ к элементу. Проверьте окно на ПК.");
                        return;
                    }
                }
                Status("NVIDIA App · не удалось подтвердить окно, условия или прокрутку. Проверьте мастер на ПК.");
            }
            string? Select(string name)=>Next(done,name);
            void Commit(string backend,string action,bool verifiedFinish=false){
                done.Add(action);
                if(action=="Готово"&&verifiedFinish)done.Add(ConfirmedFinish);
                Status(backend+": "+action);
            }
            void TryMsaa(){
                var result=fallback.TryStep(target,Select,Authorized,beforeStep,out var step);
                if(result==MsaaInstallerWorker.Outcome.Invoked)Commit("MSAA",step!);
                else if(result==MsaaInstallerWorker.Outcome.Consent)Consent();
                else Status(result==MsaaInstallerWorker.Outcome.Review?"MSAA · проверьте диалог NVIDIA App на ПК":
                    "MSAA · NVIDIA App, ожидание доступного действия");
            }
            if(!Authorized())return;
            AwaitingDecision=false;
            bool afterDecision=tracked.TryGetValue(target.Pid,out var started)&&presented==(target.Pid,started);
            bool eligible=!done.Contains("Готово")&&(afterDecision||done.Contains("Установка")||done.Contains("Обновить версию"));
            if(!useMsaa||eligible){
                bool ambiguous=false;
                try{
                    var window=automation.FromHandle(target.Window);
                    if(window.Properties.ProcessId.ValueOrDefault!=target.Pid||window.Name!=target.Title)return;
                    var screen=Inspect(window,target.Pid,eligible);
                    if(screen==Screen.Consent||ManualDecision([window],living)){Consent(window);return;}
                    if(screen==Screen.Review){Status("NVIDIA App · проверьте результат установки и дополнительные действия на ПК");return;}
                    bool finish=screen==Screen.Finish;
                    // MSAA may recognize consent, but cannot attest a successful final page.
                    if(useMsaa&&!finish&&done.Count>0){TryMsaa();return;}
                    string? Choose(string name)=>Next(done,name,finish);
                    AutomationElement[] Buttons(AutomationElement w)=>w.FindAllDescendants(cf=>cf.ByProcessId(target.Pid)
                        .And(cf.ByControlType(ControlType.Button))).Where(b=>!TitleButton(b)&&b.Properties.IsEnabled.ValueOrDefault&&
                            b.Properties.IsOffscreen.TryGetValue(out var hidden)&&!hidden&&
                            Choose(b.Properties.Name.ValueOrDefault??"")!=null).ToArray();
                    var candidates=Buttons(window);
                    ambiguous=candidates.Length>1;
                    if(ambiguous){waitingSince=null;Status("NVIDIA App · несколько доступных действий. Проверьте окно на ПК.");return;}
                    if(candidates.Length==1){
                        var first=candidates[0];
                        if(!first.Patterns.Invoke.IsSupported)throw new UiaSupport.UnsupportedOperation();
                        beforeStep();
                        var current=automation.FromHandle(target.Window);
                        if(current.Properties.ProcessId.ValueOrDefault!=target.Pid||current.Name!=target.Title||!automation.Compare(window,current))return;
                        if(ManualDecision([current],living)){Consent();return;}
                        if(Inspect(current,target.Pid,eligible)!=screen)return;
                        if(Buttons(current) is not [var button]||button.Name!=first.Name||
                            !automation.Compare(first,button)||
                            UiaSupport.OptionalId(button)!=UiaSupport.OptionalId(first)||
                            InstallerConsent.Required(button.Name,UiaSupport.OptionalId(button))||
                            Choose(button.Name) is not { } action||finish!=(action=="Готово")||!Authorized())return;
                        var pattern=button.Patterns.Invoke.Pattern;
                        beforeStep();attempted=true;
                        pattern.Invoke();
                        Commit("FlaUI",action,finish);
                        return;
                    }
                    waitingSince??=Environment.TickCount64;
                    if(afterDecision||!MaySwitch(done.Count,attempted,false)||Environment.TickCount64-waitingSince<8000){
                        Status("FlaUI · NVIDIA App, ожидание доступного действия");
                        return;
                    }
                }catch(Exception e) when(UiaSupport.Unsupported(e)&&!afterDecision&&MaySwitch(done.Count,attempted,ambiguous)){}
                useMsaa=true;
                Status("MSAA · проверка окна NVIDIA App без повторного запуска установки");
            }
            TryMsaa();
        }

        internal static void SelfTest(){
            TermsSelfTest();
            if(!Detail(RebootCode).Contains("Проверить незавершённую автоматизацию"))
                throw new InvalidOperationException("Missing NVIDIA App restart recovery guidance");
            if(!PackageError("Package: ошибка")||!PackageError("Package: Error")||PackageError("Package")||
               Classify("Код исключения:\n0xe06d7363")!=CppCode||Classify("0xe06d73630")!=ErrorCode||
               MaySwitch(1,false,false)||MaySwitch(0,true,false)||MaySwitch(0,false,true)||!MaySwitch(0,false,false))
                throw new InvalidOperationException("NVIDIA package dialog contract");
            string[] success=["Установка NVIDIA завершена"],close=["ЗАКРЫТЬ"];
            if(ClassifyScreen(["Продолжить установку NVIDIA невозможно","Требуется перезагрузить систему. Перезагрузите систему и повторите попытку."],close,false,false)!=Screen.Reboot||
               ClassifyScreen(["NVIDIA installer cannot continue","A system restart is required. Restart the system and try again."],close,false,false)!=Screen.Reboot||
               ClassifyScreen(["NVIDIA installer cannot continue","0xe4000020"],close,false,false)!=Screen.Failure)
                throw new InvalidOperationException("NVIDIA App blocking constraint precedence");
            if(!WaitForChild(CppCode,false,false,1200)||WaitForChild(CppCode,false,false,15000)||
               !WaitForChild(CppCode,true,true,20000)||WaitForChild(CppCode,false,true,1000)||
               WaitForChild(ErrorCode,true,true,0)||
               ClassifyScreen([..success,"Код ошибки: 0x80070002"],close,false,true)!=Screen.Missing||
               ClassifyScreen(["0x800700020"],close,false,true)==Screen.Missing)
                throw new InvalidOperationException("NVIDIA child setup and extraction ownership");
            if(ClassifyScreen(success,close,false,true)!=Screen.Finish||
               ClassifyScreen(["Install Complete"],["C&LOSE"],false,true)!=Screen.Finish||
               ClassifyScreen([],close,false,true)!=Screen.Review||
               ClassifyScreen(success,close,false,false)!=Screen.Review||
               ClassifyScreen(success,close,true,true)!=Screen.Review||
               ClassifyScreen(success,["CLOSE","DONE"],false,true)!=Screen.Review||
               ClassifyScreen(success,["CLOSE","AGREE AND CONTINUE"],false,true)!=Screen.Consent||
               ClassifyScreen(["Лицензионное соглашение"],["УСТАНОВИТЬ"],false,false)!=Screen.Consent||
               ClassifyScreen([..success,"Сбой"],close,false,true)!=Screen.Failure||
               ClassifyScreen(["NVIDIA Installer failed"],["Close"],false,true)!=Screen.Failure||
               ClassifyScreen(success,["ПЕРЕЗАГРУЗИТЬ ПОЗЖЕ"],false,true)!=Screen.Reboot||
               ClassifyScreen(["NVIDIA Installer has finished","Do you want to restart now?"],["Close"],false,true)!=Screen.Reboot||
               Next([],"ПРИНИМАЮ. ПРОДОЛЖИТЬ",true)!=null||Next([],"AGREE && CONTINUE",true)!=null||
               Next([],"CLOSE",true)!="Готово"||Next(["Готово"],"CLOSE",true)!=null||
               Next(["Установка"],"Close")!=null||Completed(["Готово"])||Completed(["Установка"])||
               !Completed(["Готово",ConfirmedFinish]))throw new InvalidOperationException("NVIDIA manual decision and final screen contract");
            foreach(var route in new[]{new[]{"UPGRADE","DONE"},new[]{"ОБНОВИТЬ ВЕРСИЮ","УСТАНОВИТЬ","ГОТОВО"},new[]{"INSTALL","CLOSE"}}){
                var done=new HashSet<string>();
                if(Next(done,"DONE")!=null||Next(done,"ПРИНИМАЮ. ПРОДОЛЖИТЬ")!=null||Next(done,"OK")!=null||
                    Next(done,"RESTART")!=null||Next(done,"НЕ УСТАНАВЛИВАТЬ")!=null)throw new InvalidOperationException("Unexpected NVIDIA action");
                foreach(var label in route){
                    var finish=label==route[^1];
                    if(Next(done,label,finish) is not {} action||!done.Add(action)||Next(done,label,finish)!=null||
                        done.SetEquals(["Обновить версию"])&&Completed(done))throw new InvalidOperationException("NVIDIA route");
                    if(finish)done.Add(ConfirmedFinish);
                }
                if(!Completed(done))throw new InvalidOperationException("NVIDIA final step");
            }
        }
    }
}
