using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;
using F5.Shared;

static class Operations {
    internal static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Service");
    static JobResult? NetworkRefusal(Job job,Func<bool> zapretAllowed){
        if(MaintenanceJobs.NetworkStop(job.Kind)&&job.Origin!=F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin)
            return new("declined","Отключение доступно только по запросу администратора с веб-панели.");
        if(MaintenanceJobs.StartsZapret(job.Kind)&&!zapretAllowed())
            return new("declined",new F5.Network.ApexNetwork.RegionUnavailable().Message);
        return null;
    }

    internal static void NetworkPermissionSelfTest(){
        var job=new Job(Guid.NewGuid().ToString("N"),"",DateTimeOffset.UtcNow,Origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin);
        var legacy=new PollResponse(null);
        foreach(var kind in new[]{CommandId.FixApexNetwork,CommandId.FixApexNetworkRestart,CommandId.FixApexWarp,DesktopApps.Discord,DesktopApps.Youtube}){
            if(NetworkRefusal(job with{Kind=kind},()=>legacy.ZapretAllowed)?.State!="declined"||
               NetworkRefusal(job with{Kind=kind},()=>true)!=null)throw new Exception("Zapret region gate");
        }
        foreach(var kind in new[]{CommandId.NetworkStopZapret,CommandId.NetworkStopWarp,CommandId.NetworkStopBoth}){
            if(!MaintenanceJobs.Privileged(kind)||!MaintenanceJobs.Valid(kind,null)||!MaintenanceJobs.NetworkStop(kind)||
               NetworkRefusal(job with{Kind=kind},()=>false)!=null||
               NetworkRefusal(job with{Kind=kind,Origin="local-service"},()=>true)?.State!="declined")
                throw new Exception("Network stop authority");
        }
        if(NetworkRefusal(job with{Kind=DesktopApps.Stop},()=>false)!=null)throw new Exception("Profile stop blocked");
        try{F5.Network.ApexNetwork.RequireRegion(()=>false);throw new Exception("Stale Zapret permission accepted");}
        catch(F5.Network.ApexNetwork.RegionUnavailable){}
        Console.WriteLine("PASS: Zapret regional launch permission, stop authority and legacy server denial");
    }

    /// <summary>Выполняет только разрешённую операцию службы с сохранённым маркером задания.</summary>
    internal static async Task<JobResult> Run(Job j,CentralClient central,Action<string> progress,Func<Task<string>> refreshSoftware,string? stationId,CancellationToken cancel,Func<bool> zapretAllowed,F5.Network.AltPlan plan) {
        if(j.Origin=="telegram"||GuestConnection.IsGuest(j.Origin)&&!GuestConnection.Valid(j))return new("declined","Недопустимый гостевой запрос.");
        if(j.ConfirmNvidiaBundle&&(j.Kind!=CommandId.UpdateNvidiaDriver||j.Origin!=F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin))
            return new("declined","Подтверждение комплекта NVIDIA не соответствует заданию администратора.");
        if(!MaintenanceJobs.Privileged(j.Kind)||!MaintenanceJobs.Valid(j.Kind,j.Color)||!Guid.TryParseExact(j.Id,"N",out _))return new("declined","Недопустимое или устаревшее задание.");
        if(File.Exists(Path.Combine(Root,"automation","studio.claim")))return new("declined","Выполняется запись сценария или требуется ручная проверка.");
        if(MaintenanceJobs.Restart(j.Kind))return await RestartOperation.Run(j,progress,cancel);
        return await DurableJobJournal.Run(Path.Combine(Root,"journal"),j.Id,async () =>
        {
        JobResult result;
        try {
            if(j.CancelRequested||cancel.IsCancellationRequested)return new("cancelled","Задание отменено до запуска.");
            if(NetworkRefusal(j,zapretAllowed) is {} refusal)return refusal;
            if(ManagedApplications.Close(j.Kind)!=null){
                if(!ManagedApplications.Allowed(j))return new("declined","Закрытие доступно только по запросу администратора.");
                return new("completed",await ClientProcesses.Close(j,progress,cancel));
            }
            if(j.Kind is KeyboardSupport.Cache or KeyboardSupport.Check or KeyboardSupport.Install)return await KeyboardSupport.Run(j,progress,cancel);
            if(MaintenanceJobs.UsbReconnect(j.Kind))return await UsbReconnect.Run(j,progress,cancel);
            if(j.Kind==MaintenanceJobs.Faceit)return await FaceitRepair.Run(j,progress,cancel);
            if(j.Kind==RgbSdkProvisioning.Command){
                if(j.Origin!=F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin)return new("declined","Загрузку SDK запускает администратор из веб-панели.");
                try{return await RgbSdkProvisioning.PrepareMachine(cancel,progress,()=>RgbRuntime.Install(cancel));}
                catch(OperationCanceledException) when(cancel.IsCancellationRequested){
                    return new("cancelled","Оставшиеся шаги подготовки SDK отменены. Установленные компоненты сохранены.");
                }
            }
            // Vendor updates acquire FlaUI only after the download and signature checks.
            using var worker=j.Kind is CommandId.UpdateGhub or CommandId.UpdateNvidiaApp or CommandId.UpdateNvidiaDriver ? null : await WorkerLaunch.Prepare(j,progress,cancel);
            cancel.ThrowIfCancellationRequested();
            if(j.Kind==CommandId.FixBootDiagnose)result=await BootHealth.Run(progress);else if(j.Kind==CommandId.FixWindowsDiagnose)result=await WindowsHealth.Run(progress);else if(MaintenanceJobs.Servicing(j.Kind))result=await WindowsServicing.Run(j,progress,cancel);else {var summary=j.Kind switch {
            _ when DesktopApps.Valid(j.Kind)=>await AppDispatch.Run(j,progress,refreshSoftware,cancel,zapretAllowed,plan),
            MaintenanceJobs.PreparationRecheck=>await RecheckPreparation(stationId,progress),
            CommandId.UpdateSoftwareScan=>await refreshSoftware(),
            CommandId.UpdateSteam=>await SteamUpdate.Run(j.Id,central,progress,cancel),
            _ when LauncherWorkflow.FromKind(j.Kind)!=null=>await LauncherClientUpdate.Run(j,central,progress,cancel),
            CommandId.FixBrowserPrivacy when BrowserPolicy.LegacyLocked()=>throw new InvalidOperationException("Сначала снимите индивидуальные режимы Chrome и Edge."),
            MaintenanceJobs.BrowserRollback when BrowserPolicy.LegacyLocked()=>throw new InvalidOperationException("Сначала снимите индивидуальные режимы Chrome и Edge."),
            CommandId.FixBrowserPrivacy=>Browser(2,true,j.Id),
            MaintenanceJobs.BrowserRollback=>BrowserPolicyRollback.Run(j,Root),
            CommandId.FixApexDiagnose=>ApexDiagnostic.Run(),
            CommandId.FixGameNetworkDiagnose=>await GameNetworkDiagnostic.Run(progress),
            CommandId.FixStorageHealth=>await StorageHealth.Run(progress),
            CommandId.FixNetworkStageZapret=>await F5.Network.ZapretPackageStage.Run(progress,cancel),
            _ when MaintenanceJobs.NetworkStop(j.Kind)=>await F5.Network.NetworkStop.Run(j.Kind,progress),
            _ when MaintenanceJobs.NetworkFix(j.Kind)=>await F5.Network.NetworkSetup.Run(j,central,progress,zapretAllowed,cancel,plan),
            BrowserModes.OverrideCommand=>BrowserPolicy.Change(j.BrowserChanges),
            CommandId.BrowserNormal=>BrowserPolicy.Club("legacy",0),CommandId.BrowserPrivate=>BrowserPolicy.Club("legacy",2),CommandId.BrowserNoPrivate=>BrowserPolicy.Club("legacy",1),
            _ when BrowserModes.TryCommand(j.Kind,out var scope,out var mode)=>BrowserPolicy.Club(scope,mode),
            CommandId.UpdateGhub or CommandId.UpdateNvidiaApp or CommandId.UpdateNvidiaDriver or CommandId.UpdateNvidiaCheck=>await VendorUpdates.Run(j,central,progress,refreshSoftware,cancel),
            _=>throw new InvalidOperationException("Unknown operation")};result=new("completed",summary); }}
        // Only a safe checkpoint may throw this exact token. Do not reinterpret a
        // timeout, a completed installer or a real failure if cancellation arrived late.
        catch(OperationCanceledException e) when(cancel.IsCancellationRequested&&e.CancellationToken==cancel){
            result=new("cancelled",j.Kind switch{
                _ when DesktopApps.Media(j.Kind)=>"Запуск приложения отменён. Подготовленные сетевые настройки сохранены.",
                _ when MaintenanceJobs.NetworkFix(j.Kind)=>"Следующий шаг подключения отменён. Уже применённые настройки и пакеты сохранены.",
                CommandId.UpdateSoftwareScan=>"Отправка инвентаризации отменена.",
                CommandId.UpdateGhub=>"Проверка G HUB отменена. Уже начатая загрузка или установка в приложении может продолжаться.",
                _=>"Задание отменено до запуска действия на ПК."
            });
        }
        catch(F5.Network.ApexNetwork.RegionUnavailable e){result=new("declined",e.Message);}
        catch(Exception e){result=new("failed",e.Message.Length>4000?e.Message[..4000]:e.Message);}
            return result;
        },()=>DateTimeOffset.UtcNow-j.Created>TimeSpan.FromMinutes(30)||j.Created>DateTimeOffset.UtcNow.AddMinutes(2)
            ? new JobResult("declined","Срок начала задания истёк.") : null);
    }
    static async Task<string> RecheckPreparation(string? id,Action<string> progress){
        if(!Guid.TryParseExact(id,"N",out _))throw new InvalidDataException("Invalid station");
        progress("Проверка SSH и Wake-on-LAN в BIOS (только чтение)");
        var r=await StationPreparation.CaptureRecheck(Root,id!,CancellationToken.None);
        return PreparationSummary(r);
    }
    static string PreparationSummary(StationPreparationReport r){
        // The check reads local state. A host key alone cannot confirm remote access.
        var ssh=r.SshService switch {
            "running" when r.SshHost!=null=>"Служба SSH запущена. Ключ хоста есть в отчёте. Вход проверяется отдельно.",
            "running"=>"Служба SSH запущена, но ключ хоста не подтверждён.",
            "stopped"=>"Служба SSH остановлена.",
            "not-detected"=>"Служба SSH не обнаружена. Повторная проверка не устанавливает OpenSSH.",
            "other"=>"Служба SSH обнаружена, запуск не подтверждён.",
            _=>"Не удалось определить состояние службы SSH."
        };
        var wake=r.WakeOnLan switch {
            "manual-review"=>"MSI · проверьте Wake-on-LAN в BIOS вручную.",
            "manual-required"=>"Настройте Wake-on-LAN в BIOS при обслуживании.",
            "enabled"=>"Wake-on-LAN включён в BIOS. Пробуждение не проверялось.",
            _=>"Состояние Wake-on-LAN в BIOS неизвестно."
        };
        return $"{ssh} {wake}";
    }
    internal static string Browser(int mode,bool privacy=false,string? jobId=null,string? scope=null,Dictionary<string,int>? values=null){
        using var h=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        var paths=new List<(string Path,string Name,int Value)>{(@"SOFTWARE\Policies\Google\Chrome","IncognitoModeAvailability",mode),(@"SOFTWARE\Policies\Microsoft\Edge","InPrivateModeAvailability",mode)};
        if(scope!=null){
            paths=BrowserModes.Browsers.Where(b=>values?.ContainsKey(b.Key)??(scope=="all"||b.Key==scope)).Select(b=>(b.Path,b.Name,values?[b.Key]??mode)).ToList();
            if(paths.Count==0)throw new InvalidOperationException("Неизвестный браузер");
            if(values?.ContainsKey("firefox")??(scope is "all" or "firefox")){
                using var firefox=h.OpenSubKey(@"SOFTWARE\Policies\Mozilla\Firefox");
                var legacy=firefox?.GetValue("DisablePrivateBrowsing",null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                if(legacy!=null&&(legacy is not int n||n!=0||firefox!.GetValueKind("DisablePrivateBrowsing")!=RegistryValueKind.DWord))throw new IOException("Firefox: действует прежняя политика DisablePrivateBrowsing. Требуется проверка администратора; существующая политика не изменена.");
            }
        }
        if(privacy)foreach(var path in new[]{@"SOFTWARE\Policies\Google\Chrome",@"SOFTWARE\Policies\Microsoft\Edge"}){
            paths.Add((path,"SavingBrowserHistoryDisabled",1));
            foreach(var name in new[]{"PasswordManagerEnabled","AutofillAddressEnabled","AutofillCreditCardEnabled"})paths.Add((path,name,0));
        }
        var before=new List<(string Path,string Name,object? Value,RegistryValueKind Kind)>();
        var attempted=0;
        try{
            foreach(var (path,name,_) in paths){using var k=h.OpenSubKey(path,false);var old=k?.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames);if(scope!=null&&old!=null&&(old is not int||k!.GetValueKind(name)!=RegistryValueKind.DWord))throw new IOException("Неизвестный тип существующей политики: "+name);before.Add((path,name,old,old==null?RegistryValueKind.DWord:k!.GetValueKind(name)));}
            if(privacy){
                if(!Guid.TryParseExact(jobId,"N",out _))throw new InvalidOperationException("Некорректный ID резервной копии.");
                var backup=Path.Combine(Root,"journal",jobId+".browser-backup.json");
                using var stream=new FileStream(backup,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                JsonSerializer.Serialize(stream,before.Select(x=>new{x.Path,x.Name,x.Value,Kind=x.Kind.ToString()}));stream.Flush(true);
            }
            foreach(var (path,name,value) in paths){attempted++;using var k=h.CreateSubKey(path,true);k.SetValue(name,value,RegistryValueKind.DWord);if(k.GetValue(name) is not int v||v!=value)throw new IOException("Ошибка чтения после записи: "+path+"/"+name);}
        }catch(Exception e){var failures=new List<string>();foreach(var old in before.Take(attempted).Reverse()){try{using var k=h.CreateSubKey(old.Path,true);if(old.Value==null)k.DeleteValue(old.Name,false);else k.SetValue(old.Name,old.Value,old.Kind);}catch(Exception r){failures.Add(r.Message);}}throw new IOException(e.Message+(failures.Count==0?"; прежние значения восстановлены.":"; ошибка отката: "+string.Join("; ",failures)));}
        if(privacy)return "Chrome/Edge: записаны и прочитаны политики инкогнито, запрета истории, паролей и автозаполнения. Существующие данные не удалялись. Резервная копия прежних значений: "+jobId+".browser-backup.json. Проверьте chrome://policy и edge://policy после обычного перезапуска.";
        if(values!=null)return "Политики браузеров записаны и проверены.";
        if(scope!=null)return "Политика "+string.Join(", ",BrowserModes.Browsers.Where(b=>scope=="all"||b.Key==scope).Select(b=>b.Label))+" записана и прочитана: "+(mode==2?"принудительный приватный режим":"обычный режим с доступным инкогнито")+". Проверьте применение в браузере после штатного перезапуска. Данные не удалялись.";
        return $"Chrome/Edge: политика {mode} записана и прочитана. Проверьте chrome://policy и edge://policy после обычного перезапуска браузеров. История, пароли и автозаполнение не изменялись.";
    }
}
