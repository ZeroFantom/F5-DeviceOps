using System.Text.Json;

namespace F5.LinuxAgent;

internal sealed partial class StationState {
    // Bridge two independent durable stores. Stage the local token before committing its hash
    // in the server DB. After interruption only a matching committed identity can be resumed.
    string Staged => Path.Combine(root, "station.local.pending");
    internal Credentials? ReadStaged(){
        if (!Check(Staged)) return null;
        if (new FileInfo(Staged).Length > 4096) throw new AgentError("Проверьте файл незавершённой регистрации.");
        var value = JsonSerializer.Deserialize<Credentials>(File.ReadAllBytes(Staged), Json)
            ?? throw new AgentError("Неполная регистрация на сервере.");
        value.Validate();
        return value;
    }
    internal void Stage(Credentials value){
        value.Validate();
        Write(Staged, JsonSerializer.SerializeToUtf8Bytes(value, Json));
    }
    internal void Commit(Credentials value){
        if (value != ReadStaged()) throw new AgentError("Данные станции изменились. Подключение прервано.");
        File.Move(Staged, Path.Combine(root, "station.json"), false);
    }
}
