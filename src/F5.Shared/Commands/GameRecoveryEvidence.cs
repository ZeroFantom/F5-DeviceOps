namespace F5.Shared;

/// <summary>Отдельное свидетельство сотрудника, не автоматический результат лаунчера.</summary>
public record GameRecoveryReview(string Outcome, string Note, string Actor, DateTimeOffset At);

/// <summary>Итог ручной проверки игры с обязательным комментарием и подтверждением сотрудника.</summary>
public record GameRecoveryReviewRequest(string Outcome, string Note, bool Confirm);

/// <summary>Правила фиксации результата после доставки задания по восстановлению или обновлению игры.</summary>
public static class GameRecoveryEvidence
{
    /// <summary>Определяет, было ли задание передано станции и осталась ли проверка без ответа сотрудника.</summary>
    public static bool NeedsReview(Job job) =>
        GameRecovery.Guide(job.Kind) != null && job.GameReview == null && (job.GameDeliveredAt != null ||
        job.GameMaintenanceWindowId != null && job.State is ("delivered" or "completed" or "failed" or "expired"));

    /// <summary>Разрешает зафиксировать проверку только по завершённому заданию без прежнего заключения.</summary>
    public static bool CanReview(Job job) =>
        NeedsReview(job) && job.State is ("completed" or "failed" or "declined" or "cancelled" or "expired");

    /// <summary>Проверяет допустимый итог, явное подтверждение и непустую заметку ограниченной длины.</summary>
    public static bool Valid(GameRecoveryReviewRequest? request) =>
        request != null && request.Confirm &&
        request.Outcome is ("verified-working" or "verified-failed" or "stopped-unverified") &&
        !string.IsNullOrWhiteSpace(request.Note) && request.Note.Trim().Length <= 500 && !request.Note.Any(char.IsControl);

    /// <summary>Проверяет переходы между очередью, доставкой, завершением и ручным подтверждением.</summary>
    public static void SelfTest()
    {
        var now = DateTimeOffset.UtcNow;
        var j = new Job("fixture", "game-recovery-pubg", now, GameMaintenanceWindowId: "window");
        if (NeedsReview(j) || CanReview(j) || CanReview(j with { State = "cancelled" }))
            throw new InvalidOperationException("Queued recovery must not require review");
        j = j with
        {
            State = "delivered",
            GameDeliveredAt = now
        };
        if (!NeedsReview(j) || CanReview(j) || !CanReview(j with { State = "cancelled" }))
            throw new InvalidOperationException("Delivered recovery must await terminal state");
        j = j with
        {
            State = "completed"
        };
        if (!CanReview(j) || !NeedsReview(j with { State = "expired" }) ||
            NeedsReview(j with { GameReview = new("verified-working", "checked", "fixture", now) }) ||
            !Valid(new("stopped-unverified", "Проверка остановлена", true)) || Valid(new("verified-working", " ", true)) ||
            Valid(new("verified-working", "checked", false)) || Valid(new("unknown", "checked", true)))
            throw new InvalidOperationException("Recovery review evidence policy failed");
    }
}
