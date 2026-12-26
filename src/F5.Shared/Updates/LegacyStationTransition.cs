namespace F5.Shared;

/// <summary>Одноразовый контекст отдельной миграции старых Agent, Service и Updater. Не даёт допуска обычным каналам обновления.</summary>
public sealed record LegacyTransitionPermit(string Station,string Attempt,string Previous,string PreviousUpdater,string Version,string KitSha256,
    UpdatePersistenceContext Context,UwfHistoryEvidence History,DateTimeOffset Until)
{
    static bool Id(string? id)=>Guid.TryParseExact(id,"N",out var g)&&g!=Guid.Empty&&g.ToString("N")==id;
    static bool Old(string v,string target)=>ReleaseVersion.UpdateCompatible(v)&&System.Version.Parse(v)<System.Version.Parse(target);
    /// <summary>Сверяет точные версии, ключ попытки, состояние загрузки и короткий срок действия.</summary>
    public bool Valid(DateTimeOffset now)=>Id(Station)&&Id(Attempt)&&Version==ReleaseVersion.Current&&
        Old(Previous,Version)&&Old(PreviousUpdater,Version)&&KitSha256 is {Length:64}&&KitSha256.All(Uri.IsHexDigit)&&
        Context!=null&&Context.Valid()&&History is {State:"likely-unprotected"}&&History.Valid(Context,now)&&
        Until>now&&Until<=now.AddMinutes(3);
    /// <summary>Новое локальное наблюдение должно независимо подтвердить ту же загрузку и намерение отключения.</summary>
    public bool Corroborates(UpdatePersistenceContext? context,UwfHistoryEvidence? history,bool noUser,DateTimeOffset now)=>
        Valid(now)&&noUser&&Context.Matches(context)&&history is {State:"likely-unprotected"}&&history.Valid(context,now)&&
        History.BootAt?.ToUnixTimeMilliseconds()==history.BootAt?.ToUnixTimeMilliseconds()&&
        History.TransitionAt?.ToUnixTimeMilliseconds()==history.TransitionAt?.ToUnixTimeMilliseconds();
}
/// <summary>Аутентифицированная одноразовая сверка нового локального помощника перед подготовкой и заменой.</summary>
public sealed record LegacyTransitionCheck(string Attempt,string Phase,string Previous,string PreviousUpdater,string Version,string KitSha256,
    UpdatePersistenceContext Context,UwfHistoryEvidence History,bool NoUser);
