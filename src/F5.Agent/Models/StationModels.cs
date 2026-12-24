using F5.Shared;

/// <summary>Локальная регистрация станции. Значения Token и TlsPin не предназначены для сводок и журнала.</summary>
internal sealed record Settings(string Server,string Id,string Token,string? TlsPin=null);


/// <summary>Снимок программ вместе с рассчитанными рекомендациями для локального просмотра.</summary>
internal sealed record LocalSoftware(PcSoftware? Sample,SoftwareAssessment[]? Assessments=null);
