using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
namespace F5.Shared;

// Written by the service inside its protected installation queue. No file paths,
// command lines, credentials, user input or application profiles cross this boundary.
/// <summary>Предложение службе обслужить конкретное задание установщика в заданном клиентском процессе.</summary>
public sealed record ManagedInstallerOffer(string Id,string Kind,uint Client,DateTimeOffset Expires){
    /// <summary>Имя файла с предложением службе продолжить установку.</summary>
    public const string FileName="managed-installer.json";
    /// <summary>Определяет, обслуживается ли этот продукт через управляемую установку.</summary>
    public static bool Vendor(string kind)=>kind is CommandId.UpdateNvidiaDriver or CommandId.UpdateNvidiaApp or CommandId.UpdateGhub;
    /// <summary>Проверяет источник и подтверждения задания до выдачи разрешения установщику.</summary>
    public static bool Approved(Job? job)=>job is {Origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin,State:"delivered",CancelRequested:false,Color:null}
        &&Guid.TryParseExact(job.Id,"N",out _)&&Vendor(job.Kind)&&
        (job.Kind!=CommandId.UpdateNvidiaApp||job.ConfirmNvidiaAppTerms);
    /// <summary>Сопоставляет запрос исполнителя с идентификатором клиента и проверяет срок предложения.</summary>
    public bool Matches(WorkerDemand? demand,uint client,DateTimeOffset now)=>
        client!=0&&Client==client&&Vendor(Kind)&&Expires>now&&Expires<=now.AddSeconds(30)&&
        demand!=null&&demand.Kind==Kind&&demand.Matches(Id,now)&&Expires<=demand.Expires;
}
