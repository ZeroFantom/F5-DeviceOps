namespace F5.Shared;
/// <summary>Показатели одного графического адаптера с версией драйвера и объёмом видеопамяти в МиБ.</summary>
public record GpuMetric(string Name,string Driver,string? Bus,double? Temperature,double? Load,double? UsedMiB,double? TotalMiB);
/// <summary>Состояние физического диска и доступные счётчики температуры, износа и наработки.</summary>
public record DiskMetric(string Name,string Health,double? Temperature,double? Wear,long? PowerOnHours=null);
/// <summary>Общая и свободная ёмкость логического тома.</summary>
public record VolumeMetric(string Name,long Total,long Free);
/// <summary>Название программы и обнаруженная при опросе версия.</summary>
public record SoftwareMetric(string Name,string? Version);
/// <summary>Число одновременно работающих процессов с одинаковым именем.</summary>
public record ProcessMetric(string Name,int Count);
/// <summary>Модель процессора с числом физических ядер и логических потоков.</summary>
public record CpuPart(string Model,int? Cores,int? Threads);
/// <summary>Характеристики модуля оперативной памяти и его положение на плате.</summary>
public record RamPart(string? Slot,string? Manufacturer,string? PartNumber,long? Capacity,int? ConfiguredSpeed);
/// <summary>Модель накопителя, тип подключения, носитель и ёмкость для инвентаризации.</summary>
public record StoragePart(string Model,string? Bus,string? Media,long? Capacity);
/// <summary>Модель сетевого адаптера в составе оборудования станции.</summary>
public record NetworkPart(string Model);
/// <summary>Состав станции по категориям комплектующих для сравнения с эталоном.</summary>
public record HardwareParts(CpuPart[]? Processors,RamPart[]? Memory,StoragePart[]? Storage,NetworkPart[]? Network);
/// <summary>Версия драйвера для конкретной модели видеоадаптера.</summary>
public record DisplayDriver(string Model,string Version);
/// <summary>Выбранная схема питания Windows и список версий видеодрайверов на момент проверки.</summary>
public record ConfigurationSample(string? PowerScheme,string? PowerSchemeName,DisplayDriver[]? DisplayDrivers);
/// <summary>Снимок датчиков и конфигурации ПК с отдельной отметкой свежести подробной инвентаризации.</summary>
public record HardwareSample(string? Cpu,double? CpuLoad,double? CpuTemperature,long? RamTotal,long? RamFree,string? Board,string? Bios,string? Windows,GpuMetric[] Gpus,DiskMetric[] Disks,VolumeMetric[] Volumes,string[] Warnings,SoftwareMetric[]? Software=null,ProcessMetric[]? Processes=null,DateTimeOffset? DetailedAt=null,bool? FreshDetail=null,MonitorIdentity[]? Monitors=null,WindowsEventHealth? EventHealth=null,HardwareParts? Parts=null,long? UptimeSeconds=null,ConfigurationSample? Configuration=null,PowerNic[]? WiredAdapters=null,ManageabilityHints? Manageability=null,StationPreparationReport? Preparation=null,StationPreparationReport? PreparationRecheck=null,bool? PreparationSupported=null,bool? PreparationAutomatic=null);
/// <summary>Проводной интерфейс и его MAC-адрес для выбора цели Wake-on-LAN.</summary>
public record PowerNic(string Name,string Mac);
/// <summary>Признаки Windows, не подтверждение SKU, конфигурации или доступности Intel AMT.</summary>
public record ManageabilityHints(bool? MeiDetected,string LmsState);
/// <summary>Точка истории нагрузки и температур с оценкой состояния, полнотой данных и версией расчёта.</summary>
public record HardwarePoint(DateTimeOffset At,double? CpuLoad,double? CpuTemperature,double? RamLoad,double? GpuLoad,double? GpuTemperature,int? HealthScore=null,int? HealthCoverage=null,int? HealthRevision=null);
/// <summary>Полный снимок оборудования с отметкой времени измерения.</summary>
public record HardwareReading(DateTimeOffset At,HardwareSample Sample);
/// <summary>Название модели и код монитора для сопоставления с текущим режимом экрана.</summary>
public record MonitorIdentity(string Model,string Code,int? WidthCm=null,int? HeightCm=null);
/// <summary>Активное разрешение экрана, частота в герцах и признак основного дисплея.</summary>
public record DisplayMode(string Name,string? Code,int Width,int Height,int? Hertz,bool Primary);
/// <summary>Последний перечень устройств и экранов с доступностью станции и причиной ошибки опроса.</summary>
public record StationInventory(DateTimeOffset? At,Device[] Devices,DisplayMode[] Displays,bool Online,string? Error);
/// <summary>Вклад отдельного показателя в оценку состояния ПК с весом, полнотой измерений и пояснением.</summary>
public record HealthFactor(string Key,string Label,int Weight,int? Score,int Coverage,string Detail);
/// <summary>Сводная оценка состояния станции и расшифровка по отдельным факторам.</summary>
public record StationHealth(int? Score,int Coverage,string State,HealthFactor[] Factors);
/// <summary>Краткая оценка для списка станций с указанием полноты и времени замера.</summary>
public record HealthSummary(int? Score,int Coverage,string State,DateTimeOffset? MeasuredAt);
/// <summary>Данные карточки станции, включая историю измерений, расхождения с эталонами и рекомендации.</summary>
public record HardwareView(HardwareReading? Latest,HardwarePoint[] History,StationInventory? Inventory=null,StationHealth? Health=null,PeripheralComparison? PeripheralBaseline=null,ComponentComparison? ComponentBaseline=null,EquipmentHistoryEvent[]? EquipmentHistory=null,EquipmentUsage? Usage=null,MaintenanceReport? Maintenance=null,RestartEvidenceView[]? RestartHistory=null);
/// <summary>Рекомендация по обслуживанию с наблюдаемым признаком, уровнем важности и временем обнаружения.</summary>
public record MaintenanceSignal(string Code,string Severity,string Evidence,string Action,DateTimeOffset At);
/// <summary>Суточная сводка температур CPU и GPU с независимым числом замеров каждого датчика.</summary>
public record MaintenanceDay(DateTimeOffset At,double? CpuTemperature,int CpuSamples,double? GpuTemperature,int GpuSamples);
/// <summary>Набор дневных наблюдений и сформированных по ним рекомендаций на дату расчёта.</summary>
public record MaintenanceReport(DateTimeOffset EvaluatedAt,MaintenanceDay[] Days,MaintenanceSignal[] Signals);
/// <summary>Статистика наблюдения за нагрузкой и нагревом с раздельным учётом времени доступности датчиков.</summary>
public record EquipmentUsage(DateTimeOffset FirstAt,DateTimeOffset LastAt,long ObservedSeconds,long CpuMeasuredSeconds,long CpuHighSeconds,long GpuMeasuredSeconds,long GpuHighSeconds,double? CpuPeakTemperature,double? GpuPeakTemperature,long? LastUptimeSeconds,long Observations);
/// <summary>Сводка категории событий Windows за сутки и неделю с признаком ограничения выборки.</summary>
public record WindowsEventGroup(string Key,int? Count24h,int? Count7d,DateTimeOffset? Latest,bool Capped);
/// <summary>Границы доступного журнала Windows, сводка событий и отдельные записи о перезапусках.</summary>
public record WindowsEventHealth(DateTimeOffset At,DateTimeOffset? Oldest,WindowsEventGroup[] Groups,RestartEvidence[]? RestartEvents=null,bool? RestartEventsCapped=null);
/// <summary>Структурированное свидетельство Windows, не установленная причина инцидента.</summary>
public record RestartEvidence(long RecordId,DateTimeOffset At,string Provider,int EventId,string? Process=null,string? JobId=null,
    uint? BugCheckCode=null,uint? ReasonCode=null,DateTimeOffset? BootAt=null,
    int? EventProcessId=null,int? WmiClientPid=null,string? WmiClientProcess=null);
/// <summary>Пакет наблюдений о перезагрузках, собранных за один опрос журнала Windows.</summary>
public record RestartEvidenceBatch(DateTimeOffset At,RestartEvidence[] Events);
/// <summary>Событие перезагрузки с доступными сведениями о связанном задании, операторе и согласии.</summary>
public record RestartEvidenceView(RestartEvidence Evidence,string? Origin=null,string? Actor=null,string? JobState=null,string? RestartConsent=null,string? RestartReason=null,string? JobResult=null);

/// <summary>Тип и имя модели устройства для сравнения периферии между инвентаризациями.</summary>
public record PeripheralModel(string Class,string Name);
/// <summary>Ожидаемые устройства станции с датами исходной описи и фиксации эталона.</summary>
public record PeripheralBaseline(DateTimeOffset CapturedAt,DateTimeOffset InventoryAt,PeripheralModel[] Models);
/// <summary>Сопоставление ожидаемой периферии с текущей описью, включая пропавшие и новые устройства.</summary>
public record PeripheralComparison(string State,DateTimeOffset? CapturedAt,DateTimeOffset? InventoryAt,PeripheralModel[] Expected,PeripheralModel[] Missing,PeripheralModel[] Added);
/// <summary>Подтверждение записи эталона периферии для конкретной версии описи.</summary>
public record PeripheralCaptureRequest(bool Confirm,DateTimeOffset InventoryAt);

/// <summary>Значения одной категории комплектующих в эталонной конфигурации ПК.</summary>
public record ComponentModel(string Key,string[] Values);
/// <summary>Состав комплектующих на момент фиксации эталона с привязкой к исходному замеру.</summary>
public record ComponentBaseline(DateTimeOffset CapturedAt,DateTimeOffset ReadingAt,ComponentModel[] Models);
/// <summary>Ожидаемые и фактические значения одной категории комплектующих с итогом сравнения.</summary>
public record ComponentDifference(string Key,string State,string[] Expected,string[] Current);
/// <summary>Итог сверки комплектующих с эталоном и детализация расхождений по категориям.</summary>
public record ComponentComparison(string State,DateTimeOffset? CapturedAt,DateTimeOffset? ReadingAt,ComponentDifference[] Categories);
/// <summary>Подтверждение создания эталона комплектующих из выбранного замера.</summary>
public record ComponentCaptureRequest(bool Confirm,DateTimeOffset ReadingAt);

/// <summary>Запись истории оборудования с областью изменения и перечнем затронутых позиций.</summary>
public record EquipmentHistoryEvent(DateTimeOffset At,string Scope,string Kind,string[] Details);

/// <summary>Результат проверки одной категории оборудования в сводке станции.</summary>
public record EquipmentCategory(string Key,string State);
/// <summary>Общий статус оборудования и перечень результатов по категориям.</summary>
public record EquipmentSummary(string State,EquipmentCategory[] Categories);
