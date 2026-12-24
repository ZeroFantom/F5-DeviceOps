namespace F5.Shared;
/// <summary>Read-only observation of local Updater files, not proof of an executing task.</summary>
public sealed record UpdaterObservation(string? Version,string State,string? Target=null){
    /// <summary>Проверяет корректность полученных сведений о состоянии обновляющего компонента.</summary>
    public static bool Valid(UpdaterObservation? v){
        if(v==null||v.Version!=null&&!ReleaseVersion.UpdateCompatible(v.Version)||v.Target!=null&&!ReleaseVersion.UpdateCompatible(v.Target))return false;
        bool newer=v.Version!=null&&v.Target!=null&&System.Version.Parse(v.Target)>System.Version.Parse(v.Version);
        return v.State switch{
            "missing"=>v.Version==null&&v.Target==null,
            "unconfirmed" or "recovery-required"=>v.Target==null,
            "idle"=>v.Version!=null&&v.Target==null,
            "staged" or "attempt-pending" or "rolled-back"=>newer,
            "completed"=>v.Version!=null&&v.Target==v.Version,
            _=>false
        };
    }
    /// <summary>Проверяет допустимые и противоречивые сведения об установленной версии.</summary>
    public static void SelfTest(){
        if(!Valid(new("1.1.3","staged","1.1.4"))||!Valid(new("1.1.4","completed","1.1.4"))||
           !Valid(new("1.1.3","rolled-back","1.1.4"))||!Valid(new(null,"recovery-required"))||
           Valid(new("1.1.3","completed","1.1.4"))||Valid(new("1.1.4","staged","1.1.3"))||
           Valid(new(null,"idle"))||Valid(new("2.0.0","idle"))||Valid(new("1.1.3","arbitrary")))
            throw new InvalidOperationException("Updater observation contract");
    }
}
