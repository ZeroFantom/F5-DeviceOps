using F5.Shared;

namespace F5.AgentInternal;

/// <summary>Проверяет преобразование значений редактора в переносимый профиль и ошибки формата.</summary>
internal static class GameProfileTests
{
    /// <summary>Не читает установленные игры и не применяет настройки экрана, мыши или профиля Windows.</summary>
    internal static void Run()
    {
        var draft = new GameProfileDraft("cs2", "native", "1280", "960", "0", "800", "1000", "10", "1,5", "valorant", "800");
        var profile = GameProfileViewModel.Profile(draft);
        var vm = new GameProfileViewModel();
        vm.Update(draft);
        if (profile.Sensitivity != 1.5 || GuestGameHubCatalog.Import(GuestGameHubCatalog.Export(profile)) != profile ||
            !vm.Calculation.Contains("1200") || !vm.Calculation.Contains("0.4714"))
            throw new InvalidOperationException("Game profile editor conversion");
        vm.Update(draft with { TargetDpi = "0" });
        if (!vm.Calculation.Contains("Целевая мышь") ||
            GameProfileViewModel.Profile(draft with { TargetDpi = "0" }) != profile)
            throw new InvalidOperationException("Target DPI must affect only the calculator");
        foreach (var invalid in new[] { draft with { Height = "42" }, draft with { Dpi = "0" },
                     draft with { Polling = "501" }, draft with { Game = "?" }, draft with { Sensitivity = "NaN" } })
        {
            try { GameProfileViewModel.Profile(invalid); }
            catch (GameProfileFieldException) { continue; }
            throw new InvalidOperationException("Invalid guest profile accepted");
        }
        Console.WriteLine("PASS: game profile fields, shared validation, sensitivity and transfer roundtrip");
    }
}
