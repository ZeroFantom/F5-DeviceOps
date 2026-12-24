using F5.Shared;
using static RequestProtocol;

/// <summary>Регистрация одной станции и пакетная выдача учётных данных.</summary>
internal sealed class AdminEnrollmentEndpoints(Store store)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin)
    {
        admin.MapPost("/agents", PostAgents);
        admin.MapPost("/deployment/enroll", PostDeploymentEnroll);
    }

    /// <summary>Регистрация агента и выдача токена.</summary>
    IResult PostAgents(RegisterAgent req)
    {
        if (string.IsNullOrWhiteSpace(req.Name) || req.Name.Length > 80)
            return Results.BadRequest(new { error = "Укажите название ПК (до 80 символов)." });
        try
        {
            return Results.Ok(store.Create(req));
        }
        catch (InvalidDataException e)
        {
            return Results.Conflict(new { error = e.Message });
        }
    }

    /// <summary>Массовая регистрация 1–100 ПК с однократной выдачей токенов.</summary>
    IResult PostDeploymentEnroll(EnrollmentRow[] rows)
    {
        if (rows is null || rows.Length is < 1 or > 100 || rows.Any(r => r is null || r.Machine is null ||
            !System.Text.RegularExpressions.Regex.IsMatch(r.Machine, @"\A[a-zA-Z0-9][a-zA-Z0-9-]{0,14}\z") ||
            string.IsNullOrWhiteSpace(r.Name) || r.Name.Length > 80) || rows.Select(r =>
            r.Machine).Distinct(StringComparer.OrdinalIgnoreCase).Count() != rows.Length)
            return Results.BadRequest(new { error = "Некорректные или повторяющиеся имена Windows, ПК или клуба (1–100)." });
        try
        {
            return Results.Ok(store.CreateBatch(rows));
        }
        catch (InvalidDataException e)
        {
            return Results.Conflict(new { error = e.Message });
        }
    }
}
