using System.Globalization;
using F5.Shared;

namespace F5.AgentInternal;

/// <summary>Локальный read-only отчёт без внедрения в игру и без сетевой отправки.</summary>
internal static class GuestGameDoctor {
    internal const string Action="hub_game_doctor";
    internal static GuestActionResult Run(string? value,Func<bool> allowed,CancellationToken ct){
        if(!allowed()||GuestGameHubCatalog.Find(value) is not {} game)return new(false,GuestMcp.Denied);
        ct.ThrowIfCancellationRequested();
        var displays=global::DisplayInventory.Read();
        var mouse=GuestMouseTuning.Read();
        var free=GuestResources.FreeRamMiB();
        var running=GuestResources.GameRunning();
        if(!allowed()||ct.IsCancellationRequested)return new(false,GuestMcp.Denied);
        var lines=new List<string>{"Game Doctor · "+game.Title};
        lines.Add(displays.Length==0?"Дисплей: сведения недоступны.":"Дисплеи: "+string.Join("; ",displays.Select(x=>x.Width+"×"+x.Height+" · "+(x.Hertz?.ToString(CultureInfo.InvariantCulture)??"?")+" Гц")));
        lines.Add(mouse==null?"Мышь: системные параметры недоступны.":GuestMouseTuning.Describe(mouse));
        lines.Add(free>0?"Свободная RAM: "+(free/1024d).ToString("0.0",CultureInfo.InvariantCulture)+" ГиБ.":"RAM: сведения недоступны.");
        if(free is >0 and <2048)lines.Add("Мало свободной RAM. Закройте ненужные программы самостоятельно; F5 ничего не завершает.");
        lines.Add(running?"Обнаружен известный игровой процесс: изменения настроек заблокированы до выхода из игры.":"Известный игровой процесс не обнаружен; это не подтверждает отсутствие гостевой сессии.");
        lines.Add("Проверки для выбранной игры: "+game.Diagnostics);
        lines.Add("FPS, пинг игрового сервера, аппаратные DPI и polling rate не измерены. Отчёт не содержит сведений аккаунта и не отправлен администратору.");
        return new(true,string.Join("\n",lines));
    }
}
