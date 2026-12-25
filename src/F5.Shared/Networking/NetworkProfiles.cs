using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
namespace F5.Shared;

// The order is advisory and never contains launch arguments, URLs or workstation paths.
/// <summary>Результат проверки сетевого профиля для одной цели подключения.</summary>
public sealed record AltCheck(string Profile,string Target,bool Ok,bool External,DateTimeOffset At){
    /// <summary>Ревизия каталога, с которой должны совпадать подсказки о сетевых профилях.</summary>
    public const string Catalog="2.0.0";
    /// <summary>Допустимые обозначения профилей ALT в порядке перебора.</summary>
    public static readonly IReadOnlyList<string> Profiles=Array.AsReadOnly(Enumerable.Range(1,14).Select(i=>i==1?"ALT":"ALT"+i).ToArray());
    /// <summary>Проверяет, поддерживается ли указанная цель проверки.</summary>
    public static bool Goal(string? target)=>target is "discord" or "youtube" or "warp";
    /// <summary>Проверяет допустимость профиля и свежесть наблюдения.</summary>
    public static bool Valid(AltCheck? check,DateTimeOffset now)=>check!=null&&Profiles.Contains(check.Profile)&&Goal(check.Target)&&
        check.At>=now.AddMinutes(-3)&&check.At<=now.AddSeconds(15);
}
/// <summary>Подсказки о ранее работавших профилях с указанием ревизии каталога.</summary>
public sealed record AltHints(string Catalog,string[] Discord,string[] Youtube,string[] Warp){
    /// <summary>Возвращает кандидатов только для цели и совместимой ревизии каталога.</summary>
    public IEnumerable<string> For(string target)=>Catalog!=AltCheck.Catalog?[]:
        (target switch{"discord"=>Discord,"youtube"=>Youtube,"warp"=>Warp,_=>null}??[]).Take(14).Where(AltCheck.Profiles.Contains).Distinct();
}
/// <summary>Запрос гостя на подключение или получение статуса задания.</summary>
public sealed record GuestConnectionRequest(string? Target=null,string? JobId=null,string? RequestId=null,bool Confirm=false);
/// <summary>Состояние гостевого сетевого задания и пояснение для интерфейса.</summary>
public sealed record GuestConnectionStatus(string JobId,string State,string Message);
/// <summary>Правила преобразования целей гостя в разрешённые сетевые задания.</summary>
public static class GuestConnection {
    /// <summary>Метка происхождения сетевого задания из гостевого профиля.</summary>
    public const string Origin="guest-profile";
    /// <summary>Находит команду для выбранной гостем цели подключения.</summary>
    public static string? Command(string? target)=>target switch{
        "zapret" or "discord" or "youtube"=>CommandId.FixApexNetwork,"warp" or "zapret-warp"=>CommandId.FixApexWarp,_=>null};
    /// <summary>Сверяет происхождение задания и соответствие команды заявленной цели.</summary>
    public static bool Valid(Job j)=>j.Origin==Origin&&Command(j.Actor) is {} kind&&kind==j.Kind&&j.Color==null;
}
