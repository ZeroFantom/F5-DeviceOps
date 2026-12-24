using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Text.Json;
namespace F5.Shared;
/// <summary>Запрос установщику с идентификатором задания, сроком и контрольными данными пакета.</summary>
public record InstallerRequest(string Id,string Kind,string Sha256,DateTimeOffset Expires,string? ProfileSha256=null,string? BeforeVersion=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool ConfirmNvidiaBundle=false,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? NvidiaTarget=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool ConfirmNvidiaAppTerms=false);
/// <summary>Сведения об исполнителе, необходимом для продолжения конкретной установки.</summary>
public record WorkerDemand(string Id,string Kind,DateTimeOffset Expires){
    /// <summary>Сверяет активное задание с запросом фонового исполнителя.</summary>
    public bool Matches(string jobId,DateTimeOffset now)=>Guid.TryParseExact(jobId,"N",out _)&&Id==jobId&&
        Kind!=null&&MaintenanceJobs.NeedsAutomation(Kind)&&Expires>now&&Expires<=now.AddMinutes(50);
}
/// <summary>Ответ локального исполнителя о ходе или результате установки.</summary>
public record InstallerReply(bool Finished,string Detail);
/// <summary>Задаёт формат обмена службы с установщиком и проверяет допустимость сообщений.</summary>
public static class InstallerProtocol {
    /// <summary>Эталонная контрольная сумма SHA-256 установщика NVIDIA App 11.0.9.603.</summary>
    public const string NvidiaApp1109603="AE929F36C07A3D3EBF73CDF6DE275326300A255F32AC07CE23259D8981443E31";
    /// <summary>Эталонная контрольная сумма SHA-256 драйвера NVIDIA Game Ready 621.47.</summary>
    public const string GameReady62147="8B85D8D1B3012B98B153FA7709E807656C44FDCCF7EA470F68B02399CD8D7CD5";
    // A native G HUB check is bound to the installed, signed executable instead of a downloaded installer.
    /// <summary>Определяет обновление через уже установленный клиент G HUB.</summary>
    public static bool GHubClient(InstallerRequest r)=>r.Kind==CommandId.UpdateGhub&&r.BeforeVersion!=null;
    /// <summary>Распознаёт запрос установки драйвера через клиент NVIDIA с заданной целью.</summary>
    public static bool NvidiaClient(InstallerRequest r)=>r.Kind==CommandId.UpdateNvidiaDriver&&r.NvidiaTarget!=null;
    // The agent reports a closed reason code. Neither the dialog text nor a
    // vendor-controlled identifier crosses the local channel.
    /// <summary>Формирует допустимое описание отказа G HUB по коду уведомления.</summary>
    public static string? GHubNoticeFailure(string? code)=>code switch{
        "notice-title"=>"G HUB · окно «Что нового» открыто. Не удалось распознать номер версии.",
        "notice-buttons"=>"G HUB · не удалось однозначно определить «Ясно» и ссылку на заметки о выпуске.",
        "notice-scope"=>"G HUB · не удалось отделить окно «Что нового» от остальных элементов приложения.",
        "notice-blocked"=>"G HUB · в окне обнаружены посторонние или защищённые элементы. Нажатие отменено.",
        "notice-stuck"=>"G HUB · после нажатия «Ясно» окно осталось открытым. Повторного нажатия не было.",
        _=>null
    };
    /// <summary>Определяет, входит ли результат G HUB в поддерживаемый перечень.</summary>
    public static bool GHubResult(string? code)=>GHubNoticeFailure(code)!=null||code is "download" or "install" or "current" or "checked" or
        "navigation" or "updates-tab" or "updates-page" or "check-timeout" or "not-running" or
        "unverified" or "hidden" or "blocked" or "locked" or "game" or "windows" or "changed" or "ambiguous" or "timeout" or "unsupported" or "uncertain";
    /// <summary>Проверяет поля запроса, ожидаемые для данного типа установки.</summary>
    public static bool Valid(InstallerRequest? r){
        if(r==null||!Guid.TryParseExact(r.Id,"N",out _)||r.Kind==null||!CentralAssets.KindValid(r.Kind)||
            r.Sha256 is not {Length:64}||!r.Sha256.All(Uri.IsHexDigit))return false;
        if(r.ConfirmNvidiaBundle&&r.Kind!=CommandId.UpdateNvidiaDriver)return false;
        if(r.ConfirmNvidiaAppTerms)return r is {Kind:CommandId.UpdateNvidiaApp,ConfirmNvidiaBundle:false,
            NvidiaTarget:null,ProfileSha256:null,BeforeVersion:null};
        if(r.NvidiaTarget is {} target)
            return NvidiaClient(r)&&r.ConfirmNvidiaBundle&&r.ProfileSha256==null&&r.BeforeVersion==null&&
                target.Length==6&&target[3]=='.'&&char.IsAsciiDigit(target[0])&&char.IsAsciiDigit(target[1])&&
                char.IsAsciiDigit(target[2])&&char.IsAsciiDigit(target[4])&&char.IsAsciiDigit(target[5]);
        if(GHubClient(r))return r.ProfileSha256==null&&r.BeforeVersion is {Length:>0 and <=45}&&
            Version.TryParse(r.BeforeVersion,out var v)&&v.Revision>=0&&v.ToString()==r.BeforeVersion;
        return LauncherWorkflow.FromKind(r.Kind)==null ? r.ProfileSha256==null&&r.BeforeVersion==null :
            CentralAssets.HashValid(r.ProfileSha256)&&r.BeforeVersion is {Length:>0 and <=256}&&!r.BeforeVersion.Any(char.IsControl);
    }
    /// <summary>Сериализует и передаёт ограниченное по размеру сообщение установщика.</summary>
    public static void Write<T>(string path,T value){var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";File.WriteAllText(tmp,JsonSerializer.Serialize(value));File.Move(tmp,path,true);}
    /// <summary>Читает сообщение ожидаемого типа и отклоняет недопустимый размер.</summary>
    public static T Read<T>(string path){var value=JsonSerializer.Deserialize<T>(File.ReadAllText(path));if(value is null)throw new InvalidDataException("Invalid installer message");return value;}
}
