namespace F5.Shared;

/// <summary>Состояние сетевого адаптера с текущей скоростью и доступными режимами линии.</summary>
public sealed record StationAdapter(
    Guid Id,
    string Name,
    string Description,
    bool Enabled,
    bool Connected,
    int? LinkMbps = null,
    int[]? LinkOptions = null)
{
    /// <summary>Сверяет текущий режим с уникальными значениями списка, где ноль означает автоматическое согласование.</summary>
    public bool ValidLink() =>
        LinkOptions == null ? LinkMbps == null : LinkOptions is { Length: >= 2 and <= 4 } && LinkOptions.Contains(0) &&
        LinkOptions.Contains(LinkMbps ?? -1) && LinkOptions.All(x =>
        x is 0 or 10 or 100 or 1000) && LinkOptions.Distinct().Count() == LinkOptions.Length;
}

/// <summary>Подтверждённое изменение лимита трафика или параметров указанного сетевого адаптера.</summary>
public sealed record NetworkAction(string Action, Guid? AdapterId, int Mbps, bool Confirm)
{
    /// <summary>Проверяет сочетание операции, обязательности адаптера, скорости и согласия оператора.</summary>
    public bool Valid() => Confirm && (Action switch
    {
        "limit" => AdapterId == null && Mbps is >= 0 and <= 10000,
        "link" => AdapterId.HasValue && AdapterId != Guid.Empty && Mbps is 0 or 10 or 100 or 1000,
        "enable" or "disable" or "restart" => AdapterId.HasValue && AdapterId != Guid.Empty && Mbps == 0,
        _ => false
    });
}

/// <summary>Сетевая команда с уникальным идентификатором и временем окончания действия.</summary>
public sealed record NetworkCommand(Guid Id, NetworkAction Request, DateTimeOffset Expires);

/// <summary>Ответ станции, связывающий результат операции с идентификатором сетевой команды.</summary>
public sealed record NetworkOutcome(Guid Id, bool Success, string Message);

/// <summary>Последний список адаптеров, общий лимит исходящего трафика и результат предыдущей команды.</summary>
public sealed record StationNetwork(StationAdapter[] Adapters, int? UploadLimitMbps, NetworkOutcome? Result)
{
    /// <summary>Проверяет уникальность адаптеров, корректность их режимов и границы полей отчёта.</summary>
    public bool Valid() => Adapters is { Length: <= 128 } && Adapters.All(x =>
        x != null && x.Id != Guid.Empty && x.ValidLink() && x.Name is { Length: > 0 and <= 256 } &&
        !x.Name.Any(char.IsControl) && x.Description is { Length: <= 512 } && !x.Description.Any(char.IsControl)) &&
        Adapters.Select(x => x.Id).Distinct().Count() == Adapters.Length && UploadLimitMbps is null or >= 0 and <= 10000 &&
        (Result == null || Result.Id != Guid.Empty && Result.Message is { Length: > 0 and <= 512 });
    /// <summary>Проверяет результат команды по фактическому свежему отчёту станции.</summary>
    public bool Confirms(NetworkAction request) => request.Valid() && (request.Action switch
    {
        "limit" => UploadLimitMbps == request.Mbps,
        "link" => Adapters.Any(a => a.Id == request.AdapterId && a.Enabled && a.LinkMbps == request.Mbps),
        "disable" => Adapters.Any(a => a.Id == request.AdapterId && !a.Enabled),
        "enable" or "restart" => Adapters.Any(a => a.Id == request.AdapterId && a.Enabled),
        _ => false
    });

    // Recheck the target on every delivery. An adapter may have disappeared
    // or changed state since this station's previous report.
    /// <summary>Повторно проверяет наличие адаптера и возможность выполнить действие при его текущем состоянии.</summary>
    public bool Supports(NetworkAction request) =>
        request.Valid() && (request.Action == "limit" ? UploadLimitMbps.HasValue : Adapters.Any(a =>
        a.Id == request.AdapterId && a.Enabled != (request.Action == "enable") && (request.Action != "link" ||
        a.LinkOptions?.Contains(request.Mbps) == true)));
}
