using F5.Shared;

/// <summary>Детерминированные рекомендации по фактическим данным выбранной станции. Не выполняет ремонт.</summary>
internal static class StationRecommendations
{
    internal sealed record Recommendation(string Code,string Category,string Severity,string Evidence,string Action,DateTimeOffset? ObservedAt);
    /// <summary>Время расчёта и исходных измерений различаются. Отсутствие рекомендации не гарантирует наличие данных.</summary>
    internal sealed record Report(string StationId, DateTimeOffset EvaluatedAt, Recommendation[] Recommendations,
        DateTimeOffset? HardwareAt, DateTimeOffset? NetworkAt, DateTimeOffset? SoftwareAt);

    /// <summary>Формирует ограниченный отчёт; отсутствующие и устаревшие данные не считаются исправностью.</summary>
    /// <param name="station">Состояние зарегистрированной станции.</param>
    /// <param name="hardware">Последнее измерение и оценка оборудования.</param>
    /// <param name="software">Необязательное измерение программного обеспечения.</param>
    /// <param name="assessments">Оценки версий по действующим эталонам.</param>
    /// <param name="network">Сетевое измерение выбранной станции.</param>
    /// <param name="now">Единое время вычисления отчёта UTC.</param>
    /// <returns>До 64 рекомендаций, отсортированных по критичности; пустой отчёт не подтверждает полную исправность.</returns>
    internal static Report Evaluate(AgentView station,HardwareView hardware,PcSoftware? software,
        SoftwareAssessment[] assessments,NetworkTrafficStore.Station network,DateTimeOffset now)
    {
        var items=HardwareItems(station,hardware,now).ToList();
        void Add(string code,string category,string severity,string evidence,string action,DateTimeOffset? at=null)=>
            items.Add(new(code,category,severity,evidence,action,at));
        bool Fresh(DateTimeOffset? at,TimeSpan limit)=>at is {} t&&t<=now.AddMinutes(1)&&now-t<=limit;
        if(!station.ServiceOnline||!network.Fresh||!Fresh(network.Latest?.At,TimeSpan.FromSeconds(45)))
            Add("network-stale","network","info","Нет свежей сетевой телеметрии","Проверьте мониторинг Service и доступность сети.",network.Latest?.At);
        else
        {
            var sample=network.Latest!.Sample;
            if(sample.LocalIps.Length==0)Add("network-no-local-ip","network","warning","В отчёте нет локального IP","Проверьте сетевой адаптер, DHCP и VLAN; отсутствие адреса в отчёте не доказывает обрыв.",network.Latest.At);
            if(sample.ApplicationState=="unavailable")Add("network-process-unknown","network","info","Нет статистики трафика по приложениям","Проверьте доступность ETW; общий трафик не позволяет определить причину задержек.",network.Latest.At);
        }
        if(!station.ServiceOnline||software==null||!Fresh(software.At,TimeSpan.FromHours(1)))
            Add("software-stale","software","info","Нет актуальной инвентаризации ПО","Запросите проверку версий; не устанавливайте пакеты по устаревшим данным.",software?.At);
        else
        {
            foreach(var a in assessments.Where(a=>!a.Stale&&a.State is "update" or "newer" or "review").Take(15))
            {
                var action=a.State switch
                {
                    "update"=>"Сверьте совместимость, источник и эталон; запланируйте обновление на свободном ПК.",
                    "newer"=>"Проверьте канал выпуска и утверждённый эталон. Автоматический откат не требуется.",
                    _=>"Уточните версию и применимость каталога. Не считайте отсутствие сравнения уязвимостью."
                };
                Add("software-"+a.Key,"software",a.State=="update"?"warning":"info",
                    a.Key+": "+(a.State=="update"?"версия ниже эталона":a.State=="newer"?"версия выше эталона":"сравнение не подтверждено"),action,software.At);
            }
        }
        if(station.ServiceOnline&&!station.AdminPinConfigured)
            Add("admin-pin-not-configured","security","warning","PIN администратора не настроен","Проверьте политику локального доступа и настройте PIN через доверенный административный канал.",station.ServiceLastSeen);
        else if(station.ServiceOnline&&station.AdminPinConfigured&&!station.AdminPinReady)
            Add("admin-pin-not-ready","security","warning","Готовность локальной проверки PIN не подтверждена","Проверьте синхронизацию политики и связь с сервером.",station.ServiceLastSeen);
        if(station.ServiceOnline&&station.ServiceVersion is {} version&&version!=ReleaseVersion.Current)
            Add("service-version-differs","software","info","Версия Service отличается от версии сервера","Сверьте совместимость и назначение подписанного релиза; не обновляйте автоматически.",station.ServiceLastSeen);
        var ordered = items.OrderBy(x => x.Severity == "error" ? 0 : x.Severity == "warning" ? 1 : 2)
            .ThenBy(x => x.Category, StringComparer.Ordinal).ThenBy(x => x.Code, StringComparer.Ordinal).Take(64).ToArray();
        return new(station.Id, now, ordered, hardware.Latest?.At, network.Latest?.At, software?.At);
    }

    // The fleet and station reports share these rules; no software/network requests in fleet maintenance.
    internal static Recommendation[] HardwareItems(AgentView station,HardwareView hardware,DateTimeOffset now){
        var items=new List<Recommendation>();
        void Add(string code,string category,string severity,string evidence,string action,DateTimeOffset? at=null)=>
            items.Add(new(code,category,severity,evidence,action,at));
        bool Fresh(DateTimeOffset? at,TimeSpan limit)=>at is {} t&&t<=now.AddMinutes(1)&&now-t<=limit;
        var reading=hardware.Latest;
        if(!station.Online)Add("agent-offline","availability","warning","Agent не на связи","Проверьте питание, сеть и запуск агента; не перезапускайте занятый ПК.",station.LastSeen);
        if(!station.ServiceOnline)Add("service-offline","availability","warning","Service не на связи","Проверьте состояние службы Windows и её журнал; убедитесь, что нет активного обслуживания.",station.ServiceLastSeen);
        if(!station.ServiceOnline||!Fresh(reading?.At,TimeSpan.FromMinutes(3)))
            Add("hardware-stale","hardware","info","Нет актуального измерения оборудования","Дождитесь свежего отчёта Service; не считайте станцию исправной.",reading?.At);
        else
        {
            foreach(var factor in hardware.Health?.Factors??[])
            {
                if(factor.Score is not {} score||score>=85)continue;
                var rule=factor.Key switch
                {
                    "cpu-temp"=>("CPU: повышенная температура","Сверьте температуру с паспортным пределом CPU, нагрузкой, вентиляторами и охлаждением."),
                    "gpu-temp"=>("GPU: повышенная температура","Сверьте температуру с моделью GPU, нагрузкой и охлаждением."),
                    "disk"=>("Windows сообщает о состоянии накопителя","Сохраните важные данные, проверьте SMART и диагностику производителя."),
                    "wear"=>("Повышенный износ накопителя","Проверьте SMART и ресурс записи, подготовьте резервное копирование и план замены."),
                    "space"=>("Мало свободного места","Проверьте тома, согласуйте очистку или перенос данных; не удаляйте игры автоматически."),
                    "ram"=>("Мало доступной оперативной памяти","Проверьте потребление памяти и фоновые процессы. Это не доказательство неисправности RAM."),
                    "peripheral"=>("Windows сообщает о проблеме устройства","Проверьте подключение, драйвер и физическое состояние периферии."),
                    "windows"=>("Результат диагностики Windows требует внимания","Откройте последнее диагностическое задание и проверьте обнаруженные признаки."),
                    "integrity"=>("Проверка целостности Windows требует внимания","Проверьте результаты DISM/SFC. Ремонт выполняйте только в окно обслуживания."),
                    "chkdsk"=>("Проверка файловой системы требует внимания","Проверьте результат CHKDSK и резервную копию перед исправлением."),
                    "boot"=>("Диагностика загрузки требует внимания","Проверьте BCD, EFI и WinRE с учётом конфигурации; не меняйте прошивку автоматически."),
                    "events"=>("Системные события Windows требуют внимания","Проверьте повторяемость WHEA, Display, дисковых событий и Kernel-Power; причины не определяются одним событием."),
                    _=>("Диагностика требует внимания","Откройте исходную диагностику и проверьте результат вручную.")
                };
                Add("health-"+factor.Key,"hardware",score<=25?"error":"warning",rule.Item1,rule.Item2,reading!.At);
            }
            if(hardware.Health?.Score==null)Add("health-incomplete","hardware","info","Недостаточное покрытие индекса здоровья","Проверьте отсутствующие датчики и результаты диагностических заданий.",reading!.At);
        }
        foreach(var signal in hardware.Maintenance?.Signals??[])
            Add(signal.Code,"hardware",signal.Severity,signal.Evidence,signal.Action,signal.At);
        if(station.Online&&hardware.PeripheralBaseline?.State=="changed")
            Add("peripheral-baseline-changed","hardware","warning","Периферия отличается от сохранённого эталона","Сверьте фактические модели и согласованные замены; не считайте отличие кражей.",hardware.PeripheralBaseline.InventoryAt);
        if(station.ServiceOnline&&hardware.ComponentBaseline?.State=="changed")
            Add("component-baseline-changed","hardware","warning","Компоненты отличаются от эталона","Проверьте инвентаризацию и согласованные изменения оборудования.",hardware.ComponentBaseline.ReadingAt);
        return items.ToArray();
    }
    /// <summary>Проверяет свежесть, безопасность рекомендаций, отказ от ложных выводов и порядок критичности.</summary>
    internal static void SelfTest()
    {
        var now=DateTimeOffset.UtcNow;var id=Guid.NewGuid().ToString("N");
        var pc=new AgentView(id,"PC","Club",now,null,[],true,ServiceOnline:true,ServiceLastSeen:now,
            ServiceVersion:ReleaseVersion.Current,AdminPinConfigured:true,AdminPinReady:true);
        var sample=new HardwareSample("CPU",100,70,100,50,null,null,null,[new("GPU","",null,70,100,null,null)],
            [new("Disk","Healthy",40,10)],[new("C:",100L*1073741824,50L*1073741824)],[],DetailedAt:now);
        HardwareView Hardware(HardwareSample value,DateTimeOffset at)=>new(new(at,value),[],Health:HealthAssessment.Evaluate(new(at,value),null,now));
        var network=new NetworkTrafficStore.Station(id,"PC",true,new(now,null,new(["192.168.1.2"],100,0,[],"estimated")),[],null,null);
        var normal=Evaluate(pc,Hardware(sample,now),null,[],network,now);
        if (normal.HardwareAt != now || normal.NetworkAt != now || normal.SoftwareAt != null ||
            !normal.Recommendations.Any(x => x.Code == "software-stale"))
            throw new InvalidOperationException("Missing software report treated as a fresh sample");
        var disconnected = Evaluate(pc with { ServiceOnline = false }, Hardware(sample, now), null, [], network, now);
        if (disconnected.NetworkAt != now || !disconnected.Recommendations.Any(x => x.Code == "network-stale"))
            throw new InvalidOperationException("A previous network measurement cannot prove the disconnected service is healthy");
        if(normal.Recommendations.Any(x=>x.Category=="hardware"&&x.Severity!="info"||x.Category=="network"||x.Category=="security"))
            throw new InvalidOperationException("Normal load produced a repair recommendation");
        var bad=Evaluate(pc with{AdminPinConfigured=false},Hardware(sample with{Disks=[new("Disk","Unhealthy",40,10)]},now),null,[],network,now);
        if(bad.Recommendations.First().Code!="health-disk"||!bad.Recommendations.Any(x=>x.Code=="admin-pin-not-configured"))
            throw new InvalidOperationException("Critical disk or PIN recommendation missing");
        var stale=Evaluate(pc with{ServiceOnline=false},Hardware(sample with{Disks=[new("Disk","Unhealthy",40,10)]},now.AddMinutes(-4)),null,[],network with{Fresh=false},now);
        if(stale.Recommendations.Any(x=>x.Code=="health-disk")||!stale.Recommendations.Any(x=>x.Code=="hardware-stale")||
            !stale.Recommendations.Any(x=>x.Code=="network-stale"))throw new InvalidOperationException("Stale evidence accepted");
    }
}
