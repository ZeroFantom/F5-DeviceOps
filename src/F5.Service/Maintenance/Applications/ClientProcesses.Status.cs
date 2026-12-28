using System.ComponentModel;

/// <summary>Читает признаки занятых установщиков без подготовки или завершения клиентов.</summary>
internal static partial class ClientProcesses
{
    internal static string InstallationStatus()
    {
        var faceit = FaceitRepair.Block(FaceitRepair.Inspect()) ?? "Игра и установщик не обнаружены.";
        var result = "FACEIT · " + faceit;
        foreach (var (key, name) in new[] { ("ghub", "G HUB"), ("msi", "MSI Center"), ("nvidia-app", "NVIDIA App") })
        {
            string status;
            try { CheckInstallers(key, Current()); status = "признаков установки нет"; }
            catch (InvalidOperationException e) when (e.Message == Updating) { status = "возможна установка, дождитесь завершения"; }
            catch (Exception e) when (e is InvalidOperationException or Win32Exception or IOException or UnauthorizedAccessException)
            { status = "состояние неизвестно"; }
            result += $" {name} · {status}.";
        }
        return result + " Это проверка процессов. Версии сверяйте по описи.";
    }
}
