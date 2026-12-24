namespace F5.Shared;
public record UpdatePause(string Id,DateTimeOffset ExpiresAt,bool Installer=false){
    public const string FileName=".f5-update-pause.json";
    // Only the admin-writable installation directory can carry an explicit setup request.
    public bool AllowsExit(bool managed,bool unlocked,bool idle,bool activeTransfer)=>
        !activeTransfer&&(Installer||managed&&!unlocked&&idle);
    public bool Valid(DateTimeOffset now)=>Guid.TryParseExact(Id,"N",out _)&&ExpiresAt>now&&ExpiresAt<=now.AddMinutes(3);
}
