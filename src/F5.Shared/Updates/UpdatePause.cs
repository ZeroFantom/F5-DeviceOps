namespace F5.Shared;
/// <summary>Краткосрочный запрос приостановки агента для замены компонентов станции.</summary>
public record UpdatePause(string Id,DateTimeOffset ExpiresAt,bool Installer=false){
    /// <summary>Имя файла запроса на приостановку агента при обновлении.</summary>
    public const string FileName=".f5-update-pause.json";
    // Only the admin-writable installation directory can carry an explicit setup request.
    /// <summary>Проверяет, разрешено ли закрыть агент с учётом активных передач и типа установки.</summary>
    public bool AllowsExit(bool managed,bool unlocked,bool idle,bool activeTransfer)=>
        !activeTransfer&&(Installer||managed&&!unlocked&&idle);
    /// <summary>Проверяет формат идентификатора и границы срока действия запроса.</summary>
    public bool Valid(DateTimeOffset now)=>Guid.TryParseExact(Id,"N",out _)&&ExpiresAt>now&&ExpiresAt<=now.AddMinutes(3);
}
