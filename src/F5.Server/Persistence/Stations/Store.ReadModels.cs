using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Security.Cryptography;
using F5.Shared;

sealed partial class Store {

    /// <summary>Сравнивает поля снимка, влияющие на обновление панели.</summary>
    static bool SameSnapshot(Snapshot? a,Snapshot b)=>a!=null&&a.Machine==b.Machine&&a.Os==b.Os&&a.InventoryError==b.InventoryError&&a.AgentVersion==b.AgentVersion&&a.MaintenanceAllowed==b.MaintenanceAllowed&&a.Elevated==b.Elevated&&a.Devices.SequenceEqual(b.Devices)&&a.InventoryAt==b.InventoryAt&&a.GameRecoveryReady==b.GameRecoveryReady&&a.TargetGameUpdateReady==b.TargetGameUpdateReady&&a.LinuxLightingCommands==b.LinuxLightingCommands&&a.PeripheralHealthReady==b.PeripheralHealthReady&&a.Ai==b.Ai&&
        a.ViceLinkMenu==b.ViceLinkMenu&&
        a.ElfInstance==b.ElfInstance&&(a.MinecraftVersions??[]).SequenceEqual(b.MinecraftVersions??[])&&
        a.Rgb?.At==b.Rgb?.At&&a.Rgb?.GhubSettings==b.Rgb?.GhubSettings&&
        a.Rgb?.Mouse==b.Rgb?.Mouse&&a.Rgb?.Keyboard==b.Rgb?.Keyboard&&
        (a.Rgb?.Processes??[]).SequenceEqual(b.Rgb?.Processes??[])&&(a.Displays??[]).SequenceEqual(b.Displays??[]);

    /// <summary>Формирует компактный признак смены сетевого статуса для SignalR.</summary>
    public string OnlineSignature(){lock(gate){var now=DateTimeOffset.UtcNow;return string.Join(";",records.Select(a=>a.Id+":"+(a.LastSeen is {} t&&now-t<TimeSpan.FromSeconds(45)?"1":"0")+(ServiceOnline(a)?"1":"0")));}}

    /// <summary>Возвращает целевые цвета станции при разрешённом обслуживании.</summary>
    public RgbTargets? Colors(string id){
        lock(gate){var a=FindStation(id);return a is {RemoteCommands:true} or {Snapshot.MaintenanceAllowed:true}?a.DesiredRgb:null;}
    }

    /// <summary>Сбрасывает сохранённые цели подсветки.</summary>
    public bool ClearColors(string id){
        lock(gate){
            var a=FindStation(id);
            if(a==null||PolicyPending(a,k=>k.StartsWith("rgb-",StringComparison.Ordinal))||a.Jobs.Any(j=>j.Kind.StartsWith("rgb-")&&j.State is "queued" or "delivered"))return false;
            Save(a with{DesiredRgb=null});Changed?.Invoke();return true;
        }
    }

    /// <summary>Исключает неоднозначное имя при обращении к станции.</summary>
    internal bool UniqueStation(string id,string name){
        lock(gate)return records.Where(r=>string.Equals(r.Name,name,StringComparison.OrdinalIgnoreCase)).Select(r=>r.Id).SequenceEqual([id]);
    }

    /// <summary>Сопоставляет запись с именем компьютера Windows.</summary>
    internal bool StationMachine(string id,string machine){
        lock(gate){
            var record=FindStation(id);
            return record!=null&&string.Equals(record.Snapshot?.Machine??record.Name,machine,StringComparison.OrdinalIgnoreCase);
        }
    }
    // LAN refresh needs only names. Avoid collecting job histories or expiring jobs here.

    /// <summary>Выбирает только идентификаторы и названия для сетевого обнаружения.</summary>
    internal (string Id,string Name)[] LanStations(){lock(gate)return records.Select(a=>(a.Id,a.Name)).ToArray();}

    /// <summary>Распознаёт зарезервированное имя компьютера сервера.</summary>
    static bool ServerName(string name)=>string.Equals(name,BootstrapPairing.LocalStationName,StringComparison.OrdinalIgnoreCase);
    /// <summary>Возвращает снимок списка станций с актуализацией истёкших заданий.</summary>
    /// <returns>Представления станций без хешей токенов регистрации.</returns>
    public AgentView[] Views() {
        lock(gate){
            for(var i=0;i<records.Count;i++)ExpiredCopy(records[i]);
            return records.Select(a=>{
                var badges=NetworkTraffic?.Badges(a.Id);
                var service=ServiceOnline(a);
                return new AgentView(a.Id,a.Name,a.Club,a.LastSeen,a.Snapshot,a.Jobs.ToArray(),
                    a.LastSeen is {} t && DateTimeOffset.UtcNow-t < TimeSpan.FromSeconds(45),service,a.ServiceLastSeen,
                    a.ServiceVersion,service&&a.AutomationReady,service&&a.FirmwareRestartReady,service&&a.FixesReady,
                    service&&a.ApexNetworkReady,service&&a.ZapretStageReady,service&&a.WarpFallbackReady,PinConfigured(a),
                    a.LastSeen is {} pinSeen&&DateTimeOffset.UtcNow-pinSeen<TimeSpan.FromSeconds(45)&&a.PinProtection,
                    a.LastSeen is {} toolSeen&&DateTimeOffset.UtcNow-toolSeen<TimeSpan.FromSeconds(45)&&a.StationTools,
                    service&&a.WindowsHealthReady,service&&a.WindowsServicingReady,service&&a.StorageHealthReady,
                    BootHealthReady:service&&a.BootHealthReady,GameNetworkReady:service&&a.GameNetworkReady,
                    BrowserRollbackReady:service&&a.BrowserRollbackReady,
                    LauncherWorkflowReady:service&&a.LauncherWorkflowReady,BrowserModes:service?a.BrowserModes:null,
                    Updater:service&&UpdaterObservation.Valid(a.Updater)?a.Updater:null,DesiredRgb:a.DesiredRgb,
                    RemoteCommands:a.RemoteCommands,AutomationStatus:service?a.AutomationStatus:null,
                    AppsStatus:service?a.AppsStatus:null,LauncherOpenReady:service&&a.LauncherOpenReady,DesktopAppsReady:service&&a.DesktopAppsReady,NetworkIssues:service?a.NetworkIssues:null,
                    ZapretAllowed:badges?.CountryCode=="RU",PolicyBrowsers:PolicyBrowserKeys(a),
                    PolicyRgbReady:PolicyRgbReady(a),NetworkBadges:badges,
                    ServerHost:a.ServerHost&&ServerName(a.Snapshot?.Machine??a.Name),
                    AgentImageState:service?a.AgentImageState:null,
                    RobloxLaunchReady:ManagedBlock(a,RobloxLaunch.Command)==null,
                    ServiceScmState:a.LastSeen is {} localSeen&&DateTimeOffset.UtcNow-localSeen<TimeSpan.FromSeconds(45)?a.ServiceScmState:null);
            }).ToArray();
        }
    }
    // Updater and deployment checks do not materialize the full fleet or copy its histories.

    /// <summary>Учитывает незавершённые задания при проверке занятости станции.</summary>
    public bool PcBusy(string id){lock(gate){var a=FindStation(id);return a==null||ExpiredCopy(a).Jobs.Any(j=>j.State is "queued" or "delivered");}}

    /// <summary>Проверяет условия автоматического обновления станции.</summary>
    internal bool AutomaticUpdateCandidate(string id){
        lock(gate){
            var pc=FindStation(id);
            return pc!=null && ServiceOnline(pc) && ReleaseVersion.StableV1(pc.ServiceVersion)
                && Version.Parse(pc.ServiceVersion!)<Version.Parse(ReleaseVersion.Current)
                && (pc.Snapshot?.AgentVersion==null || pc.Snapshot.AgentVersion==pc.ServiceVersion);
        }
    }

    /// <summary>Проверяет доступность службы и при необходимости её версию.</summary>
    public bool PcServiceOnline(string id,string? version=null){lock(gate){var a=FindStation(id);return a!=null&&ServiceOnline(a)&&(version==null||a.ServiceVersion==version);}}
    // A queued after-game operation must not pause guest actions or open a progress sheet.

    /// <summary>Возвращает активное задание службы для отображения в агенте.</summary>
    public Job? ActiveServiceJob(string id){lock(gate){var a=FindStation(id);return a?.Jobs.FirstOrDefault(j=>MaintenanceJobs.Privileged(j.Kind)&&(j.State=="delivered"||j.State=="queued"&&!j.WaitForDesktop));}}
    // A quick Service scan may finish entirely between two Agent heartbeats.
    // Send one stable refresh ID, even when the job has already left the queue.

    /// <summary>Оценивает необходимость повторной настройки освещения.</summary>
    internal string? RgbRefresh(string id){
        lock(gate){
            var since=DateTimeOffset.UtcNow.AddMinutes(-2);
            return FindStation(id)?.Jobs
                .Where(j=>j.Kind is CommandId.UpdateSoftwareScan or CommandId.UpdateRgbSdk&&
                    j.State=="completed"&&(j.Updated??j.Created)>=since)
                .MaxBy(j=>j.Updated??j.Created)?.Id;
        }
    }

    /// <summary>Проверяет наличие хотя бы одного снимка от агента.</summary>
    public bool HasSnapshot(string id){lock(gate)return records.Any(a=>a.Id==id&&a.Snapshot!=null);}

    /// <summary>Проверяет регистрацию станции по идентификатору.</summary>
    public bool Exists(string id){lock(gate)return records.Any(a=>a.Id==id);}

    /// <summary>Проверяет возможности запуска приложения по данным Agent и Service.</summary>
    static bool AppReady(AgentRecord a,string kind)=>DesktopApps.LocalGame(kind)||StationAppChecks.Includes(kind)
        ?a.ServiceVersion==ReleaseVersion.Current&&a.Snapshot?.AgentVersion==ReleaseVersion.Current&&a.DesktopAppsReady
        :kind==DesktopApps.Stop
        ?a.AppsStatus!="paused"&&(a.ServiceVersion==ReleaseVersion.Current||a.DesktopAppsReady)
        :a.DesktopAppsReady||a.LauncherOpenReady&&DesktopApps.OpenOnly(kind);

    /// <summary>Определяет доступность службы по времени последнего опроса.</summary>
    static bool ServiceOnline(AgentRecord a) => a.ServiceLastSeen is {} t && DateTimeOffset.UtcNow-t<TimeSpan.FromSeconds(45);

    /// <summary>Читает состояние задания только в пределах указанного клуба.</summary>
    public Job? JobStatus(string id,string job,string club){lock(gate){var a=records.Find(x=>x.Id==id&&string.Equals(x.Club,club,StringComparison.OrdinalIgnoreCase));return a==null?null:ExpiredCopy(a).Jobs.FirstOrDefault(j=>j.Id==job);}}

    /// <summary>Формирует список подключённых станций одного клуба.</summary>
    internal (string Id,string Name)[] ClubOnline(string club){
        lock(gate){
            var now=DateTimeOffset.UtcNow;
            return records.Where(a=>a.Club.Equals(club,StringComparison.OrdinalIgnoreCase)&&a.LastSeen is {} t&&now-t<TimeSpan.FromSeconds(45))
                .Select(a=>(a.Id,a.Name)).ToArray();
        }
    }

    /// <summary>Собирает идентификаторы зарегистрированных станций клуба.</summary>
    internal HashSet<string> ClubStationIds(string club){lock(gate)return records.Where(a=>a.Club==club).Select(a=>a.Id).ToHashSet(StringComparer.Ordinal);}

    /// <summary>Возвращает клуб зарегистрированной станции.</summary>
    public string? ClubOf(string id){lock(gate)return FindStation(id)?.Club;}

    /// <summary>Проверяет версии обоих компонентов, принадлежность клубу и активность интерактивного агента.</summary>
    internal bool ConsoleInternetReady(string id,string club){
        lock(gate)return FindStation(id) is {} pc && pc.Club==club && !records.Any(a=>a.Club!=club) &&
            CurrentConsoleAgent(pc) && ServiceOnline(pc) && pc.ServiceVersion==ReleaseVersion.Current &&
            pc.FixesReady && pc.ApexNetworkReady && ZapretAllowed(id);
    }

    static bool CurrentConsoleAgent(AgentRecord station)=>!LinuxStation(station) &&
        station.Snapshot?.AgentVersion==ReleaseVersion.Current && station.LastSeen is {} seen &&
        DateTimeOffset.UtcNow-seen<TimeSpan.FromSeconds(45);

    /// <summary>Проверяет, связан ли сетевой пакет с действующей командой.</summary>
    internal bool ActiveNetworkJob(string id,string jobId,string product){
        lock(gate){
            var station=FindStation(id);
            return station!=null&&ExpiredCopy(station).Jobs.Any(j=>j.Id==jobId&&j.State=="delivered"&&
                !GuestConnection.IsGuest(j.Origin)&&NetworkInstaller.InScope(j.Kind,product)&&(!MaintenanceJobs.StartsZapret(j.Kind)||ZapretAllowed(id)));
        }
    }

    /// <summary>Находит активную установку для запроса файла по заданию.</summary>
    public string? ActiveInstall(string id,string jobId){lock(gate){var a=FindStation(id);return a?.Jobs.FirstOrDefault(j=>j.Id==jobId&&j.State=="delivered"&&CentralAssets.KindValid(j.Kind))?.Kind;}}

    /// <summary>Возвращает только свежий снимок для решения о подсветке.</summary>
    internal Snapshot? RgbSnapshot(string id){lock(gate){var a=FindStation(id);return a?.LastSeen is {} t&&DateTimeOffset.UtcNow-t<TimeSpan.FromSeconds(45)?a.Snapshot:null;}}

    /// <summary>Собирает инвентаризацию и историю для оценки состояния станции.</summary>
    internal (StationInventory? Inventory,Job[] Jobs) HealthContext(string id){lock(gate){var a=FindStation(id);if(a==null)return (null,[]);var s=a.Snapshot;return (s==null?null:new(s.InventoryAt,s.Devices,s.Displays??[],a.LastSeen is {} t&&DateTimeOffset.UtcNow-t<TimeSpan.FromSeconds(45),s.InventoryError),a.Jobs.ToArray());}}
}
