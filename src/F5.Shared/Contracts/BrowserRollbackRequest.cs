namespace F5.Shared;

/// <summary>Ссылка на выбранную резервную копию браузера и подтверждение восстановления.</summary>
public record BrowserRollbackRequest(string BackupId, bool Confirm);
