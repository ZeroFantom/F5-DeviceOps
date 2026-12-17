#if F5_LINUX_UNIFIED
using System.Security.Cryptography;
using F5.Shared;
using Agent = F5.LinuxAgent;

internal sealed class LinuxHost(bool withAgent, CancellationToken stop, Action<string, string?, Agent.Options?>? render) {
    readonly SemaphoreSlim renew = new(0, 1);
    volatile InitializationEndpoints? wizard;
    internal bool CanCopy(string code) => wizard?.CanCopy(code) == true;
    internal bool Desktop => render != null;
    internal void Renew() {
        if (renew.CurrentCount == 0) renew.Release();
    }
    internal void Fail(string stage) {
        var hint = stage switch {
            "data-directory" => "Закройте второй экземпляр F5. Проверьте личный каталог данных и права 0700.",
            "admin-key" => "Проверьте доступ к admin.key и настройку F5_ADMIN_KEY.",
            "listen-or-run" => "Проверьте, свободен ли порт 5275.",
            _ => "Проверьте журнал запуска F5 и права на каталог данных."
        };
        render?.Invoke($"Ошибка запуска сервера ({stage}). {hint}", null, null);
    }

    internal async Task Serve(WebApplication app, Store store, AutomaticLocalHttps? lan, InitializationGate gate, InitializationEndpoints setup) {
        await using var lifetime = app;
        try {
            await app.StartAsync(stop);
            using var running = CancellationTokenSource.CreateLinkedTokenSource(stop, app.Lifetime.ApplicationStopping);
            var observer = Observe(app, store, lan, gate, setup, running.Token);
            try { await app.WaitForShutdownAsync(stop); }
            finally {
                running.Cancel();
                await observer;
            }
        } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    async Task Observe(WebApplication app, Store store, AutomaticLocalHttps? lan, InitializationGate gate, InitializationEndpoints setup, CancellationToken ct) {
        try {
            if (Desktop && !app.Urls.Contains($"http://127.0.0.1:{AutomaticLocalHttps.Port}"))
                throw new Agent.AgentError("Локальная панель на порту 5275 недоступна. Проверьте параметры запуска сервера.");
            if (lan == null && (withAgent || !gate.Ready))
                throw new Agent.AgentError("Для автоматического HTTPS нужен частный IPv4. Проверьте сеть и перезапустите F5.");
            if (Desktop) wizard = setup;
            bool issue = Desktop;
            while (!gate.Ready) {
                if (gate.Damaged) throw new Agent.AgentError("Повреждена квитанция настройки. Требуется локальное восстановление сервера.");
                if (issue) {
                    string code;
                    try { code = await setup.IssueLocalCode(ct); }
                    catch (InvalidOperationException) when (gate.Ready) { break; }
                    render?.Invoke("Завершите настройку на этом компьютере", code, null);
                }
                issue = await renew.WaitAsync(500, ct);
            }
            wizard = null;
            ct.ThrowIfCancellationRequested();
            Agent.Options? options = withAgent
                ? new Agent.Options(Headless: !Desktop) { Local = (state, saved) => store.LocalStation(state, saved, lan!) }
                : null;
            if (Desktop) {
                render!("Сервер работает", null, options);
                return;
            }
            if (options == null) return;
            string? last = null;
            await Agent.Program.Connect(options, new Agent.Events((status, _) => {
                if (last == status) return;
                last = status;
                Console.WriteLine($"F5 Agent · {status}");
            }, _ => { }), ct);
        } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e) {
            // An agent error must not terminate the local web panel or change its enrollment.
            var message = "Ошибка подключения. " + Agent.Program.Explain(e);
            Console.Error.WriteLine(message);
            render?.Invoke(message, null, null);
        } finally { wizard = null; }
    }
}

sealed partial class Store {
    // No HTTP entry point or bootstrap invitation is involved. Only this process can
    // request its own local agent credential after the operator has completed setup.
    internal Agent.Credentials LocalStation(Agent.StationState state, Agent.Credentials? existing, AutomaticLocalHttps lan) {
        lock (gate) {
            var machine = BootstrapPairing.LocalStationName;
            if (!BootstrapPairing.OwnLanAddress(lan.Address) || !BootstrapPairing.StationName(machine))
                throw new Agent.AgentError("Проверьте сетевой адрес и имя компьютера сервера.");
            var club = RequireClub();
            var staged = existing == null ? state.ReadStaged() : null;
            var value = existing ?? staged ?? new Agent.Credentials(lan.Origin, Guid.NewGuid().ToString("N"),
                Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), lan.Pin, machine);
            var record = records.Find(a => a.Id == value.Id);
            if (value.Machine != machine || value.TlsPin != lan.Pin ||
                (record == null ? existing != null : !record.ServerHost || record.Club != club ||
                    !StationMachine(value.Id, machine) || !Auth(value.Id, value.Token)))
                throw new Agent.AgentError("Сохранённая регистрация не соответствует этому серверу. Проверьте каталог данных и станцию в панели. Регистрация сохранена без изменений.");
            if (record == null) {
                if (records.Any(a => a.Club == club && (ServerName(a.Name) || ServerName(a.Snapshot?.Machine ?? a.Name))))
                    throw new Agent.AgentError("ПК с таким именем уже зарегистрирован. Проверьте станцию в панели.");
                if (staged == null) state.Stage(value);
                var created = new AgentRecord(value.Id, machine, club, Secrets.Hash(value.Token), null, null, [], ServerHost: true);
                SaveMany([created]);
                records.Add(created);
                Changed?.Invoke();
            }
            if (existing == null) state.Commit(value);
            // DHCP may have moved this server. Use only its own verified endpoint.
            return value with { Server = lan.Origin };
        }
    }
}
#endif
