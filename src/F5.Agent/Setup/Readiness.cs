using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using F5.Shared;
using System.Text.Json;

namespace F5.AgentInternal.Setup;

sealed partial class SetupForm {
    // Separate local action: independent of post-update repair and read-only rechecks.
    async Task RetrySsh(){
        RequireAdmin();CheckNoMigration();NoLink(Root);
        if(!RegisteredStationSettingsValid()||!Healthy())throw new InstallationFailure("Проверьте регистрацию и связь службы F5 с сервером.");
        var file=Path.Combine(Root,AgentDefaults.Files.Settings);
        var station=JsonSerializer.Deserialize<RegisteredStation>(ReadMigrationText(file,16384),Json)!;
        var origin=new Uri(station.Server);
        async Task<ManagementAddress?> Policy(){
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            return await SshManagement.ResolveManagement(origin,station.Id,station.Token,timeout.Token,station.TlsPin,true);
        }
        var target=await Policy();
        if(target?.Address==null||target.Ssh==null){
            Say("Не получена политика SSH. Проверьте обновление F5 Server, локальный HTTPS и настройки развёртывания клуба.");return;
        }
        var profile=SshManagement.Validate(target.Ssh);
        var source=profile.UseGitHubPackage?"Пакет Microsoft OpenSSH 10.4 Preview с GitHub.":"Компонент Windows. Windows может добавить стандартное правило TCP/22.";
        if(!await Confirm($"Настроить OpenSSH Server для {profile.AdminUser} с доступом от {target.Address}? {source} При переходе на новую версию служба перезапустится с сохранением ключей и настроек. При отключённой фильтрации порт 22 может быть виден другим ПК."))return;
        using var migration=OpenMaintenanceLock(Path.Combine(Root,"migration.lock"));
        using var operation=OpenMaintenanceLock(Path.Combine(Root,StationFiles.OperationLock));
        if(await Policy()!=target||JsonSerializer.Deserialize<RegisteredStation>(ReadMigrationText(file,16384),Json)!=station)
            throw new InstallationFailure("Политика SSH или регистрация изменилась. Повторите проверку.");
        RequireAdmin();CheckNoMigration();CheckUpdaterIdle();ClientReplacement.CheckTasks();
        var task=ExistingTask(AgentTask);
        if(task==null)throw new InstallationFailure("Не подтверждена учётная запись Agent.");
        string user=task.Definition.Principal.UserId;
        var agentSid=user.StartsWith("S-1-",StringComparison.OrdinalIgnoreCase)?new System.Security.Principal.SecurityIdentifier(user):
            (System.Security.Principal.SecurityIdentifier)new System.Security.Principal.NTAccount(user).Translate(typeof(System.Security.Principal.SecurityIdentifier));
        if(ResolveAgentUser(profile.AdminUser).Equals(agentSid))throw new InstallationFailure("Для SSH нужен администратор, отличный от пользователя Agent.");
        Say("Подготовка OpenSSH по политике клуба…");
        SshResult result;
        try{result=await ManagedSsh.Run(Root,"install",target.Address,profile,CancellationToken.None);}
        catch(SshSetupException e){Say(e.Message);return;}
        catch(OperationCanceledException){Say("Превышено время установки. Проверьте службу sshd.");return;}
        var report=await StationPreparation.CaptureRecheck(Root,station.Id,CancellationToken.None);
        if(result!=SshResult.Managed){
            Say(result==SshResult.Stopped?"Версия проверена. Служба оставлена остановленной.":"Версия проверена. Сохранены настройки доступа существующей службы. Проверьте вход отдельно.");
            return;
        }
        if(report.SshService=="running"&&report.SshHost is {} host&&host.AdminUser==profile.AdminUser&&
           host.ServerPublicKey==profile.PublicKey&&string.Equals(host.Machine,Environment.MachineName,StringComparison.OrdinalIgnoreCase))
            Say("Служба sshd запущена. После отправки отчёта подтвердите ключ станции и проверьте вход в веб-панели.");
        else Say("OpenSSH установлен, но работа службы или ключ ещё не подтверждены. Запросите перепроверку в веб-панели.");
    }

    // Read-only checks. Never print the registration, public key contents or task command line.
    Task CheckReadiness(){
        RequireAdmin();
        NoLink(Root);
        Say("Подготовка станции · "+Environment.MachineName);
        Say(Healthy()?"Service · свежий heartbeat текущей версии":"Service · нет свежего heartbeat версии "+ReleaseVersion.Current);
        try{
            using var config=JsonDocument.Parse(ReadMigrationText(Path.Combine(Root,AgentDefaults.Files.Settings)));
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
