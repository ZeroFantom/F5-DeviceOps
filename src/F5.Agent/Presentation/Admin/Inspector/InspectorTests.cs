using F5.Shared;

namespace F5.AgentInternal;

/// <summary>Без окон проверяет выбор и сброс подтверждения при фильтрации локального списка процессов.</summary>
internal static class InspectorTests
{
    /// <summary>Проверяет границы страниц, сортировку, смену снимка и обновление состояния команд.</summary>
    internal static void Run()
    {
        static void Assert(bool valid, string operation)
        {
            if (!valid) throw new InvalidOperationException("Inspector: " + operation);
        }
        var rows = Enumerable.Range(1, 105)
            .Select(i => new LiveProcess(i, "Process " + i, "1", i * 1024L, i % 2 == 0)).ToArray();
        InspectorQuery.Page<LiveProcess> Q(string query, InspectorOrder order, int page, int size, bool close = false) =>
            InspectorQuery.Read(rows, x => $"{x.Name} {x.Pid}", x => x.Name, x => !close || x.CanClose,
                query, order, x => x.MemoryBytes, page, size);

        Assert(Q("", InspectorOrder.MetricDescending, 0, 25).Items[0].Pid == 105, "numeric sorting");
        Assert(Q("", InspectorOrder.MetricAscending, 4, 25).Items.Length == 5, "partial page");
        Assert(Q("", InspectorOrder.MetricAscending, 99, 25).Index == 4, "page clamp");
        Assert(Q("105", 0, 0, 25).Items.Single().Pid == 105, "query");
        Assert(Q("not found", 0, 10, 25).Total == 0, "empty query result");
        Assert(Q("", 0, 0, 100, true).Total == 52 && rows[0].Pid == 1, "source preservation");

        var vm = new InspectorViewModel<LiveProcess>(x => x.Name, x => x.Name, x => x.CanClose ? "A" : "B");
        var notifications = new List<string>();
        vm.PropertyChanging += (_, e) => notifications.Add("before:" + e.PropertyName);
        vm.PropertyChanged += (_, e) => notifications.Add("after:" + e.PropertyName);
        Assert(!vm.Next.CanExecute(null) && !vm.Previous.CanExecute(null), "empty navigation");
        vm.SetItems(rows);
        vm.Filter("", 1, InspectorOrder.Original, 10);
        vm.Select(0);
        Assert(vm.Selected == rows[1] && vm.Next.CanExecute(null), "filtered selection");
        Assert(notifications.TakeLast(2).SequenceEqual(["before:Selected", "after:Selected"]), "notification order");
        vm.Next.Execute(null);
        Assert(vm.Selected == null && vm.Previous.CanExecute(null), "stale selection after navigation");
        vm.Select(0);
        Assert(vm.Selected == rows[21], "second page selection");
        vm.SetItems([rows[0]]);
        Assert(vm.Selected == null && vm.CategoryIndex == 0 && !vm.Next.CanExecute(null), "changed snapshot");
        vm.Clear();
        vm.Select(0);
        Assert(vm.Rows.Length == 0 && vm.Selected == null, "lock");
        Console.WriteLine("PASS: inspector filtering, numeric ordering, page clamp, commands and source preservation");
    }
}
