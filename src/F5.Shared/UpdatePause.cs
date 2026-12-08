namespace F5.Shared;
public record UpdatePause(string Id,DateTimeOffset ExpiresAt){
    public const string FileName=".f5-update-pause.json";
    public bool Valid(DateTimeOffset now)=>Guid.TryParseExact(Id,"N",out _)&&ExpiresAt>now&&ExpiresAt<=now.AddMinutes(3);
}
