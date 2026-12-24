using System.Diagnostics;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace F5.AgentInternal.Automation;

internal static partial class Program {
    // The RU 2026.8 installer exposes the underlying Install button even while
    // its removal dialog is open. This observer never invokes a control.
    sealed class GHubInstaller {
        enum Screen { Unknown, Modal, Decision, Ready, Running, Failed }
        readonly record struct Item(ControlType Type,string Id,string Text,bool Enabled=true,bool Advanced=false);
        static string Normalize(string s)=>s.Replace('\u00a0',' ').Replace('\u202f',' ').Trim().ToUpperInvariant();
        static bool Title(string s)=>Normalize(s)=="УСТАНОВЩИК LOGITECH G HUB";
        static Screen Identify(Item[] items,string destination,bool seenPrompt){
            if(items.Any(i=>i.Id is "DialogDescription" or "RadioButtonLaunch" or "RadioButtonReinstall" or "CheckboxSaveSettings"||
                i.Type is ControlType.Window or ControlType.RadioButton or ControlType.CheckBox or ControlType.Edit||
                i.Text is "ВЫХОД" or "УДАЛИТЬ" or "ПЕРЕУСТАНОВИТЬ"))
                return Screen.Modal;
            if(items.Any(i=>i.Text.Contains("ОШИБК")||i.Text.Contains("НЕ УДАЛОСЬ")||i.Text.Contains("ОТМЕНЕН")||
                i.Text.Contains("ОТМЕНЁН")||i.Text.Contains("СБОЙ")||i.Text.Contains("НЕ ВЫПОЛНЕН")))
                return Screen.Failed;
            bool OneText(string value)=>items.Count(i=>i.Type==ControlType.Text&&i.Text==value)==1;
            bool version=OneText("LOGITECH G HUB")&&OneText("ВЕРСИЯ 2026.8");
            var buttons=items.Where(i=>i.Type==ControlType.Button&&i.Id=="ButtonInstall").ToArray();
            if(items.Any(i=>i.Type==ControlType.Button&&i.Id is not ("ButtonClose" or "ButtonInstall"))||
               buttons.Length>1||buttons.Any(i=>i.Text!="УСТАНОВИТЬ"))return Screen.Unknown;
            // 2026.8 keeps ButtonInstall enabled and the entire UserAgreement subtree
            // in UIA while downloading and extracting. Only observe. Never invoke.
            var bars=items.Where(i=>i.Type==ControlType.ProgressBar&&i.Id=="Progressbar").ToArray();
            bool path=OneText("УСТАНОВКА В "+Normalize(destination));
            if(version&&path&&OneText("ПОДОЖДИТЕ, ПОКА ЗАВЕРШИТСЯ УСТАНОВКА G HUB.")&&bars is [var progress]&&
               (progress.Advanced||items.Any(i=>i.Type==ControlType.Text&&i.Id=="InstallationInfo"&&
                   i.Text is "ИЗВЛЕЧЕНИЕ ФАЙЛОВ" or "УСТАНОВКА")))return Screen.Running;
            var agreements=items.Where(i=>i.Id=="UserAgreement").ToArray();
            if(agreements.Length>1||agreements.Any(i=>i.Text!="ЛИЦЕНЗИОННОЕ СОГЛАШЕНИЕ С КОНЕЧНЫМ ПОЛЬЗОВАТЕЛЕМ")||
                items.Any(i=>i.Id!="UserAgreement"&&InstallerConsent.Required(i.Text,i.Id)))return Screen.Decision;
            if(buttons is [{Enabled:true}]){
                if(!version||!path)return Screen.Unknown;
                return agreements.Length==1?Screen.Decision:Screen.Ready;
            }
            // These three controls already exist at 0% on the welcome screen.
            // Require evidence of activity in this exact installer session.
            if(!(seenPrompt||version)||bars.Length!=1)return Screen.Unknown;
            bool active=items.Any(i=>i.Type==ControlType.Text&&(i.Id is "DownloadInfo" or "InstallationInfo")&&
                (i.Text.StartsWith("ЗАГРУЗКА ")||i.Text.StartsWith("УСТАНОВКА ")&&!i.Text.StartsWith("УСТАНОВКА В ")));
            return bars[0].Advanced||active?Screen.Running:Screen.Unknown;
        }

        static Item[] Read(UIA3Automation automation,MsaaInstallerWorker.Target target){
            var window=automation.FromHandle(target.Window);
            if(window.Properties.ProcessId.ValueOrDefault!=target.Pid||!Title(window.Name)||
               UiaSupport.OptionalId(window)!="ApplicationTitle")return [];
            var controls=window.FindAllDescendants();
            if(controls.Length>180)return [];
            var result=new List<Item>();
            foreach(var e in controls){
                if(!e.Properties.IsOffscreen.TryGetValue(out var hidden))return [];
                if(hidden)continue;
                if(e.Properties.ProcessId.ValueOrDefault!=target.Pid)return [];
                var id=UiaSupport.OptionalId(e);
                var type=e.ControlType;
                bool advanced=false;
                if(type==ControlType.ProgressBar&&id=="Progressbar"&&e.Patterns.RangeValue.IsSupported){
                    var range=e.Patterns.RangeValue.Pattern;
                    if(range.Minimum.TryGetValue(out var min)&&range.Maximum.TryGetValue(out var max)&&
                       range.Value.TryGetValue(out var value)&&double.IsFinite(min)&&double.IsFinite(max)&&
                       min<value&&value<=max)advanced=true;
                }
                result.Add(new(type,id,Normalize(e.Properties.Name.ValueOrDefault??""),e.Properties.IsEnabled.ValueOrDefault,advanced));
            }
            return result.ToArray();
        }

        (int Pid,DateTime Start)? owner;
        bool seenPrompt,started,blocked;
        string last="";
        internal bool Detected { get;private set; }
        internal bool CanVerify(int exitCode)=>Detected&&started&&!blocked&&exitCode==0;
        void Record(Screen screen,Action<string> progress){
            if(screen is Screen.Ready or Screen.Decision)seenPrompt=true;
            if(screen==Screen.Running)started=true;
            if(screen is Screen.Modal or Screen.Failed)blocked=true;
            var status=screen switch{
                Screen.Modal=>"G HUB · открыт дополнительный диалог. Проверьте установку на ПК. Удаление и переустановка не запускаются.",
                Screen.Failed=>"G HUB · установщик сообщил об ошибке или отмене. Проверьте окно на ПК.",
                Screen.Decision=>"G HUB · ознакомьтесь с лицензией и примите решение на ПК. Ожидаем начала установки.",
                Screen.Ready=>"G HUB · проверьте окно на ПК и запустите установку.",
                Screen.Running=>"G HUB · началась загрузка или установка. После выхода мастера служба проверит версию.",
                _=>started?"G HUB · ожидаем завершения мастера":"G HUB · проверяем окно установки на ПК"
            };
            if(last!=status){last=status;progress(status);}
        }

        internal bool TryObserve(UIA3Automation automation,HashSet<int> living,Dictionary<int,DateTime> tracked,
            Action<string> progress,Action pulse){
            var windows=MsaaInstallerWorker.Visible(living);
            if(!windows.Any(w=>Title(w.Title)))return Detected;
            Detected=true; // Never fall back to the generic button matcher after detection.
            if(windows is not [var target]||!MsaaInstallerWorker.Valid(target)||
               !tracked.TryGetValue(target.Pid,out var start)){
                Record(windows.Count>1?Screen.Modal:Screen.Unknown,progress);return true;
            }
            if(owner==null){
                using var process=Process.GetProcessById(target.Pid);
                if(process.StartTime.ToUniversalTime()!=start||process.MainModule?.FileName is not {} path)return true;
                VerifyLauncherFile(path,["Logitech Inc","Logitech Inc.","Logitech, Inc.","Logitech Europe S.A."],null,pulse);
                if(process.HasExited||!MsaaInstallerWorker.Valid(target))return true;
                owner=(target.Pid,start);
            }
            if(owner!=(target.Pid,start)){Record(Screen.Modal,progress);return true;}
            Item[] items;
            try{items=Read(automation,target);}
            catch(Exception e) when((e is FlaUI.Core.Exceptions.ElementNotAvailableException or System.Runtime.InteropServices.COMException)
                &&!MsaaInstallerWorker.Valid(target)){
                // The installer can close between enumeration and the UIA read.
                // A vanished window is never evidence of an installation step.
                return true;
            }
            var destination=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"LGHUB");
            if(MsaaInstallerWorker.Valid(target))Record(Identify(items,destination,seenPrompt),progress);
            return true;
        }

        internal static void SelfTest(){
            const string folder=@"C:\Program Files\LGHUB";
            Item Text(string text,string id="")=>new(ControlType.Text,id,Normalize(text));
            var bar=new Item(ControlType.ProgressBar,"Progressbar","");
            Item[] start=[Text("LOGITECH G HUB"),Text("ВЕРСИЯ 2026.8"),Text("Установка в "+folder),
                new(ControlType.Button,"ButtonClose",""),new(ControlType.Button,"ButtonInstall","УСТАНОВИТЬ"),
                Text("ЛИЦЕНЗИОННОЕ СОГЛАШЕНИЕ С КОНЕЧНЫМ ПОЛЬЗОВАТЕЛЕМ","UserAgreement"),
                bar,Text("","DownloadInfo"),Text("","InstallationInfo")];
            if(!Title("Установщик Logitech G\u00a0HUB")||Title("Установщик Logitech G HUB 2")||
                Title("Logitech G HUB Installer")||Identify(start,folder,false)!=Screen.Decision||
                Identify(start,folder+"2",false)!=Screen.Unknown||
                Identify([..start,Text("","DialogDescription")],folder,false)!=Screen.Modal||
                Identify([..start,new(ControlType.RadioButton,"RadioButtonLaunch","")],folder,false)!=Screen.Modal||
                Identify([..start,new(ControlType.Button,"","УДАЛИТЬ")],folder,false)!=Screen.Modal||
                Identify([..start,new(ControlType.CheckBox,"CheckboxSaveSettings","")],folder,false)!=Screen.Modal||
                Identify([bar],folder,true)==Screen.Running||Identify([bar with{Advanced=true}],folder,false)==Screen.Running)
                throw new InvalidOperationException("G HUB installer identity and modal isolation");
            Item[] during=[..start[..6],bar with{Advanced=true},Text("Подождите, пока завершится установка G HUB."),
                Text("66.7 МБ из 212.9 МБ (7.69 МБ/с)","DownloadInfo"),
                Text("Нажимая кнопку «Установить», вы принимаете условия")];
            if(Identify(during,folder,true)!=Screen.Running||Identify(during,folder+"2",true)==Screen.Running||
               Identify([..during,Text("Удалить","DialogDescription")],folder,true)!=Screen.Modal||
               Identify([..during,Text("Ошибка установки")],folder,true)!=Screen.Failed||
               Identify([..during,bar],folder,true)==Screen.Running)
                throw new InvalidOperationException("G HUB active progress with retained install controls");
            during[6]=bar;
            if(Identify(during,folder,true)==Screen.Running||
               Identify([..during,Text("Извлечение файлов","InstallationInfo")],folder,true)!=Screen.Running)
                throw new InvalidOperationException("G HUB zero progress and extraction");
            var session=new GHubInstaller{Detected=true};
            session.Record(Identify(start,folder,false),_=>{});
            if(session.CanVerify(0))throw new InvalidOperationException("G HUB welcome is not progress");
            session.Record(Identify([bar with{Advanced=true}],folder,true),_=>{});
            if(!session.CanVerify(0)||session.CanVerify(1)||session.CanVerify(3010))
                throw new InvalidOperationException("G HUB installer exit contract");
            session.Record(Identify([bar,Text("Ошибка установки")],folder,true),_=>{});
            if(session.CanVerify(0))throw new InvalidOperationException("G HUB error ignored");
        }
    }
}
