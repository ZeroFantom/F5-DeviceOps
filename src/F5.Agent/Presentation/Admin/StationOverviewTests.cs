using F5.Shared;

namespace F5.AgentInternal;

/// <summary>Проверки обзора для рабочего, пустого и недоступного снимка станции.</summary>
internal static class StationOverviewTests
{
    /// <summary>Проверяет группировку, повторную публикацию и отсутствие внутренних сведений в буфере обмена.</summary>
    internal static void Run()
    {
        var vm = new StationOverviewViewModel();
        vm.Update(default);
        if (vm.Devices != "—" || vm.Peripherals.Count == 0 || vm.Peripherals.Any(p => p.Detected))
            throw new InvalidOperationException("Initial station overview");

        var snapshot = new Snapshot("lab", "Windows", [
            new("MEDIA", "A", ""), new("AudioEndpoint", "B", ""), new("media", "C", ""), new("Mouse", "M", "")
        ], null);
        var status = new StationStatus("https://internal.invalid:5101", true, null, default, snapshot, "private job", true);
        vm.Update(status);
        var groups = vm.Peripherals;
        if (vm.Endpoint != "internal.invalid:5101" || vm.Devices != "4" || groups.Count(p => p.Detected) != 2 ||
            !groups.Any(p => p.Text == "A · B +1"))
            throw new InvalidOperationException("Station inventory grouping");
        vm.Update(status);
        if (!ReferenceEquals(groups, vm.Peripherals))
            throw new InvalidOperationException("Repeated inventory projection");
        var summary = vm.Summary("lab", "test");
        if (summary.Contains(vm.Endpoint) || summary.Contains(vm.Activity) || summary.Contains(vm.Pin))
            throw new InvalidOperationException("Private station summary");
        vm.Update(status with { Inventory = snapshot with { InventoryError = "missing" } });
        if (vm.Devices != "—" || vm.Peripherals.Any(p => p.Text != "Нет данных"))
            throw new InvalidOperationException("Partial inventory misreported as complete");
        Console.WriteLine("PASS: station overview, device grouping, projection stability and summary privacy");
    }
}
