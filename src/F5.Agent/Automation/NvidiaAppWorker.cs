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
    sealed class NvidiaAppWorker
    {
        const string Kind="update-nvidia-app";
        internal const string ErrorCode="nv-package-error", CppCode="nv-package-cpp", DecisionCode="nv-decision";
        internal sealed class Review(string reason):Exception { internal string Reason=>reason; }
        internal static string Detail(string reason)=>reason switch{
            CppCode=>"NVIDIA App · Package сообщил об ошибке 0xe06d7363. Установка не подтверждена. Проверьте окно ошибки, журнал установки и версию на ПК.",
            ErrorCode=>"NVIDIA App · ошибка пакета. Проверьте установщик и версию на ПК. Автоматического повтора не было.",
            DecisionCode=>"NVIDIA App · истекло время ожидания решения о лицензии и передаче данных. Проверьте окно и версию на ПК.",
            _=>throw new InvalidDataException()
        };
        internal static bool PackageError(string title)=>title.Trim().ToLowerInvariant() is
            "package: ошибка" or "package: error" or "package:ошибка" or "package:error";
        internal static string Classify(string message)=>Regex.IsMatch(message,@"(?<![a-z0-9])0xe06d7363(?![a-z0-9])",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)?CppCode:ErrorCode;
        internal static bool Completed(HashSet<string> done)=>done.Contains("Установка")||
            done.Contains("Обновить версию")&&done.Contains("Готово");
        internal static string? Next(HashSet<string> done,string label){
            var step=Steps(Kind).SingleOrDefault(s=>s.Names.Contains(label.Trim(),StringComparer.OrdinalIgnoreCase));
            if(step==null||done.Contains(step.Id)||done.Contains("Готово"))return null;
            return step.Id switch{
                "Готово" when done.Contains("Установка")||done.Contains("Обновить версию")=>step.Id,
                "Установка" when !done.Contains("Установка")=>step.Id,
                "Обновить версию" when done.Count==0=>step.Id,
                _=>null
            };
        }
        static void DetectError(UIA3Automation automation,MsaaInstallerWorker.Target dialog){
            // Read only static text in an error box of the verified package. No OK or dismissal.
            var code=ErrorCode;
            try{
                var texts=automation.FromHandle(dialog.Window).FindAllDescendants(cf=>cf.ByProcessId(dialog.Pid)
                    .And(cf.ByControlType(ControlType.Text)));
                if(texts.Take(24).Any(x=>Classify(x.Properties.Name.ValueOrDefault??"")==CppCode))code=CppCode;
            }catch(Exception e) when(e is not OutOfMemoryException){}
            throw new Review(code);
        }
        internal static bool MaySwitch(int completed,bool attempted,bool ambiguous)=>completed==0&&!attempted&&!ambiguous;
        readonly MsaaInstallerWorker fallback=new();
        bool useMsaa,attempted;
        long? waitingSince;
        internal bool AwaitingDecision {get;private set;}
        string lastStatus="";
        internal void Tick(UIA3Automation automation,HashSet<int> living,Dictionary<int,DateTime> tracked,
            int packagePid,Func<int,bool> verifiedSetup,HashSet<string> done,Action<string> progress,Action beforeStep){
            void Status(string text){if(lastStatus!=text){progress(text);lastStatus=text;}}
            bool Trusted(int pid)=>pid==packagePid||verifiedSetup(pid);
            var visible=MsaaInstallerWorker.Visible(living);
            foreach(var dialog in visible)
                if(PackageError(dialog.Title)&&Trusted(dialog.Pid))DetectError(automation,dialog);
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
                return current.Contains(target.Pid)&&MsaaInstallerWorker.Visible(current) is [var only]&&
                    only==target&&MsaaInstallerWorker.Valid(target)&&Trusted(target.Pid);
            }
            void Consent(){
                waitingSince=null;
                AwaitingDecision=true;
                Status("NVIDIA App · ожидается решение на ПК о лицензии и передаче данных. Автоматическое принятие отключено.");
            }
            string? Select(string name)=>Next(done,name);
            void Commit(string backend,string action){
                done.Add(action);
                Status(backend+": "+action);
            }
            if(!Authorized())return;
            AwaitingDecision=false;
            if(!useMsaa){
                bool ambiguous=false;
                try{
                    var window=automation.FromHandle(target.Window);
                    if(window.Properties.ProcessId.ValueOrDefault!=target.Pid||window.Name!=target.Title)return;
                    if(ManualDecision([window],living)){Consent();return;}
                    AutomationElement[] Buttons(AutomationElement w)=>w.FindAllDescendants(cf=>cf.ByProcessId(target.Pid)
                        .And(cf.ByControlType(ControlType.Button))).Where(b=>b.Properties.IsEnabled.ValueOrDefault&&
                            b.Properties.IsOffscreen.TryGetValue(out var hidden)&&!hidden&&
                            Select(b.Properties.Name.ValueOrDefault??"")!=null).ToArray();
                    var candidates=Buttons(window);
                    ambiguous=candidates.Length>1;
                    if(ambiguous){waitingSince=null;Status("NVIDIA App · несколько доступных действий. Проверьте окно на ПК.");return;}
                    if(candidates.Length==1){
                        var first=candidates[0];
                        if(!first.Patterns.Invoke.IsSupported)throw new UiaSupport.UnsupportedOperation();
                        beforeStep();
                        var current=automation.FromHandle(target.Window);
                        if(current.Properties.ProcessId.ValueOrDefault!=target.Pid||current.Name!=target.Title||
                            ManualDecision([current],living)){Consent();return;}
                        if(Buttons(current) is not [var button]||button.Name!=first.Name||
                            UiaSupport.OptionalId(button)!=UiaSupport.OptionalId(first)||
                            InstallerConsent.Required(button.Name,UiaSupport.OptionalId(button))||
                            Select(button.Name) is not { } action||!Authorized())return;
                        var pattern=button.Patterns.Invoke.Pattern;
                        beforeStep();attempted=true;
                        pattern.Invoke();
                        Commit("FlaUI",action);
                        return;
                    }
                    waitingSince??=Environment.TickCount64;
                    if(!MaySwitch(done.Count,attempted,false)||Environment.TickCount64-waitingSince<8000){
                        Status("FlaUI · NVIDIA App, ожидание доступного действия");
                        return;
                    }
                }catch(Exception e) when(UiaSupport.Unsupported(e)&&MaySwitch(done.Count,attempted,ambiguous)){}
                useMsaa=true;
                Status("MSAA · проверка окна NVIDIA App без повторного запуска установки");
            }
            var result=fallback.TryStep(target,Select,Authorized,beforeStep,out var step);
            if(result==MsaaInstallerWorker.Outcome.Invoked)Commit("MSAA",step!);
            else if(result==MsaaInstallerWorker.Outcome.Consent)Consent();
            else Status(result==MsaaInstallerWorker.Outcome.Review?"MSAA · проверьте диалог NVIDIA App на ПК":
                "MSAA · NVIDIA App, ожидание доступного действия");
        }

        internal static void SelfTest(){
            if(!PackageError("Package: ошибка")||!PackageError("Package: Error")||PackageError("Package")||
               Classify("Код исключения:\n0xe06d7363")!=CppCode||Classify("0xe06d73630")!=ErrorCode||
               MaySwitch(1,false,false)||MaySwitch(0,true,false)||MaySwitch(0,false,true)||!MaySwitch(0,false,false))
                throw new InvalidOperationException("NVIDIA package dialog contract");
            foreach(var route in new[]{new[]{"UPGRADE","DONE"},new[]{"ОБНОВИТЬ ВЕРСИЮ","УСТАНОВИТЬ","ГОТОВО"},new[]{"INSTALL","CLOSE"}}){
                var done=new HashSet<string>();
                if(Next(done,"DONE")!=null||Next(done,"ПРИНИМАЮ. ПРОДОЛЖИТЬ")!=null||Next(done,"OK")!=null||
                    Next(done,"RESTART")!=null||Next(done,"НЕ УСТАНАВЛИВАТЬ")!=null)throw new InvalidOperationException("Unexpected NVIDIA action");
                foreach(var label in route){
                    if(Next(done,label) is not {} action||!done.Add(action)||Next(done,label)!=null||
                        done.SetEquals(["Обновить версию"])&&Completed(done))throw new InvalidOperationException("NVIDIA route");
                }
                if(!Completed(done))throw new InvalidOperationException("NVIDIA final step");
            }
        }
    }
}
