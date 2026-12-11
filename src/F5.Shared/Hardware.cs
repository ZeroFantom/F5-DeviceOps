namespace F5.Shared;
public record GpuMetric(string Name,string Driver,string? Bus,double? Temperature,double? Load,double? UsedMiB,double? TotalMiB);
public record DiskMetric(string Name,string Health,double? Temperature,double? Wear,long? PowerOnHours=null);
public record VolumeMetric(string Name,long Total,long Free);
public record SoftwareMetric(string Name,string? Version);
public record ProcessMetric(string Name,int Count);
public record CpuPart(string Model,int? Cores,int? Threads);
public record RamPart(string? Slot,string? Manufacturer,string? PartNumber,long? Capacity,int? ConfiguredSpeed);
public record StoragePart(string Model,string? Bus,string? Media,long? Capacity);
public record NetworkPart(string Model);
public record HardwareParts(CpuPart[]? Processors,RamPart[]? Memory,StoragePart[]? Storage,NetworkPart[]? Network);
public record DisplayDriver(string Model,string Version);
public record ConfigurationSample(string? PowerScheme,string? PowerSchemeName,DisplayDriver[]? DisplayDrivers);
public record HardwareSample(string? Cpu,double? CpuLoad,double? CpuTemperature,long? RamTotal,long? RamFree,string? Board,string? Bios,string? Windows,GpuMetric[] Gpus,DiskMetric[] Disks,VolumeMetric[] Volumes,string[] Warnings,SoftwareMetric[]? Software=null,ProcessMetric[]? Processes=null,DateTimeOffset? DetailedAt=null,bool? FreshDetail=null,MonitorIdentity[]? Monitors=null,WindowsEventHealth? EventHealth=null,HardwareParts? Parts=null,long? UptimeSeconds=null,ConfigurationSample? Configuration=null,PowerNic[]? WiredAdapters=null,ManageabilityHints? Manageability=null,StationPreparationReport? Preparation=null,StationPreparationReport? PreparationRecheck=null,bool? PreparationSupported=null);
public record PowerNic(string Name,string Mac);
/// <summary>Признаки Windows, не подтверждение SKU, конфигурации или доступности Intel AMT.</summary>
public record ManageabilityHints(bool? MeiDetected,string LmsState);
public record HardwarePoint(DateTimeOffset At,double? CpuLoad,double? CpuTemperature,double? RamLoad,double? GpuLoad,double? GpuTemperature,int? HealthScore=null,int? HealthCoverage=null,int? HealthRevision=null);
public record HardwareReading(DateTimeOffset At,HardwareSample Sample);
public record MonitorIdentity(string Model,string Code);
public record DisplayMode(string Name,string? Code,int Width,int Height,int? Hertz,bool Primary);
public record StationInventory(DateTimeOffset? At,Device[] Devices,DisplayMode[] Displays,bool Online,string? Error);
public record HealthFactor(string Key,string Label,int Weight,int? Score,int Coverage,string Detail);
public record StationHealth(int? Score,int Coverage,string State,HealthFactor[] Factors);
public record HealthSummary(int? Score,int Coverage,string State,DateTimeOffset? MeasuredAt);
public record HardwareView(HardwareReading? Latest,HardwarePoint[] History,StationInventory? Inventory=null,StationHealth? Health=null,PeripheralComparison? PeripheralBaseline=null,ComponentComparison? ComponentBaseline=null,EquipmentHistoryEvent[]? EquipmentHistory=null,EquipmentUsage? Usage=null,MaintenanceReport? Maintenance=null,RestartEvidenceView[]? RestartHistory=null);
public record MaintenanceSignal(string Code,string Severity,string Evidence,string Action,DateTimeOffset At);
public record MaintenanceDay(DateTimeOffset At,double? CpuTemperature,int CpuSamples,double? GpuTemperature,int GpuSamples);
public record MaintenanceReport(DateTimeOffset EvaluatedAt,MaintenanceDay[] Days,MaintenanceSignal[] Signals);
public record EquipmentUsage(DateTimeOffset FirstAt,DateTimeOffset LastAt,long ObservedSeconds,long CpuMeasuredSeconds,long CpuHighSeconds,long GpuMeasuredSeconds,long GpuHighSeconds,double? CpuPeakTemperature,double? GpuPeakTemperature,long? LastUptimeSeconds,long Observations);
public record WindowsEventGroup(string Key,int? Count24h,int? Count7d,DateTimeOffset? Latest,bool Capped);
public record WindowsEventHealth(DateTimeOffset At,DateTimeOffset? Oldest,WindowsEventGroup[] Groups,RestartEvidence[]? RestartEvents=null,bool? RestartEventsCapped=null);
/// <summary>Структурированное свидетельство Windows, не установленная причина инцидента.</summary>
public record RestartEvidence(long RecordId,DateTimeOffset At,string Provider,int EventId,string? Process=null,string? JobId=null,uint? BugCheckCode=null);
public record RestartEvidenceBatch(DateTimeOffset At,RestartEvidence[] Events);
public record RestartEvidenceView(RestartEvidence Evidence,string? Origin=null,string? Actor=null,string? JobState=null,string? RestartConsent=null,string? RestartReason=null,string? JobResult=null,IncidentSessionObservation? SessionObservation=null);
/// <summary>Ближайшее положительное наблюдение биллинга, не доказательство момента прерывания сессии.</summary>
public record IncidentSessionObservation(string Provider,string ExternalStationId,string ExternalSessionId,DateTimeOffset FirstSeen,DateTimeOffset LastSeen,string Relation);

public record PeripheralModel(string Class,string Name);
public record PeripheralBaseline(DateTimeOffset CapturedAt,DateTimeOffset InventoryAt,PeripheralModel[] Models);
public record PeripheralComparison(string State,DateTimeOffset? CapturedAt,DateTimeOffset? InventoryAt,PeripheralModel[] Expected,PeripheralModel[] Missing,PeripheralModel[] Added);
public record PeripheralCaptureRequest(bool Confirm,DateTimeOffset InventoryAt);

public record ComponentModel(string Key,string[] Values);
public record ComponentBaseline(DateTimeOffset CapturedAt,DateTimeOffset ReadingAt,ComponentModel[] Models);
public record ComponentDifference(string Key,string State,string[] Expected,string[] Current);
public record ComponentComparison(string State,DateTimeOffset? CapturedAt,DateTimeOffset? ReadingAt,ComponentDifference[] Categories);
public record ComponentCaptureRequest(bool Confirm,DateTimeOffset ReadingAt);

public record EquipmentHistoryEvent(DateTimeOffset At,string Scope,string Kind,string[] Details);

public record EquipmentCategory(string Key,string State);
public record EquipmentSummary(string State,EquipmentCategory[] Categories);
