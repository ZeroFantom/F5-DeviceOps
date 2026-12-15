using F5.Shared;
using System.Text.Json;

namespace F5.AgentInternal.Setup;

sealed partial class SetupForm {
    // Read-only checks. Never print the registration, public key contents or task command line.
    Task CheckReadiness(){
        RequireAdmin();
        NoLink(Root);
        Say("Подготовка станции · "+Environment.MachineName);
        Say(Healthy()?"Service · свежий heartbeat текущей версии":"Service · нет свежего heartbeat версии "+ReleaseVersion.Current);
        try{
            using var config=JsonDocument.Parse(ReadMigrationText(Path.Combine(Root,"settings.json")));
            var id=config.RootElement.EnumerateObject().First(p=>p.Name.Equals("id",StringComparison.OrdinalIgnoreCase)).Value.GetString();
            if(!Guid.TryParseExact(id,"N",out _))throw new InvalidDataException();
            var initial=StationPreparation.Read(Root,id!);
            var check=StationPreparation.Read(Root,id!,true);
            var latest=check!=null&&(initial==null||check.At>=initial.At)?check:initial;
            if(latest==null)Say("SSH · нет корректного отчёта. Запросите проверку подготовки в веб-панели.");
            else{
                var policy=initial?.SshPolicy switch{"configured"=>"настроен","not-requested"=>"не запрашивался","failed"=>"ошибка установки",_=>"неизвестно"};
                Say($"SSH при установке · {policy}");
                if(InstallationStatus.SshIssueText(initial?.SshSetupIssue) is {} issue)Say(issue);
                Say($"Служба sshd · {latest.SshService} · {latest.At.ToLocalTime():dd.MM HH:mm}");
                Say(latest.SshHost==null?"Ключ хоста не подтверждён в отчёте.":"Ключ хоста в отчёте. Удалённую проверку смотрите на сервере.");
                if(StationPreparation.ManualGuidance(latest) is {} note)Say(note);
            }
        }catch(Exception e){Say("Отчёт станции недоступен · "+e.GetType().Name);}
        try{
            NoLink(UpdaterRoot);
            var version=UpdaterBuild(Path.Combine(UpdaterRoot,"bin"));
            var installed=ReadMigrationText(UpdaterVersion,256).Trim();
            if(!SupportedPrevious(installed))throw new InvalidDataException();
            Say($"Updater {version} · версия по журналу {installed}");
            if(version!=ReleaseVersion.Current)Say("Перед назначением новой версии проверьте совместимость Updater в полном комплекте Setup.");
            _=ReleaseTrust.PublicKey(ReadMigrationText(Path.Combine(UpdaterRoot,"release-public.xml"),16384));
            Say(VerifiedUpdaterTask()?"Ключ читается · задача SYSTEM включена":"Ключ читается · задача SYSTEM отключена");
            if(File.Exists(Path.Combine(UpdaterRoot,"transaction.json"))||File.Exists(UpdaterRepairMarker))
                Say("Есть незавершённая замена файлов. Сначала проверьте восстановление.");
            if(File.Exists(Path.Combine(UpdaterRoot,"result.json")))Say("Итоговый отчёт ожидает отправки на сервер.");
        }catch(Exception e){Say("Обновления не подтверждены · "+e.GetType().Name+". Проверьте комплект Updater, ключ и задачу SYSTEM.");}
        return Task.CompletedTask;
    }
}
