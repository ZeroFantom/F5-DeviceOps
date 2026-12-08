using System.Diagnostics;
using F5.Shared;

// Read-only diagnosis: no game launch in SYSTEM, file deletion, driver changes or account access.
static class ApexDiagnostic {
    static bool Running(string name){var processes=Process.GetProcessesByName(name);try{return processes.Length>0;}finally{foreach(var p in processes)p.Dispose();}}
    internal static string Run(){
        var games=SoftwareInventory.Games().Where(g=>g.Name.Contains("Apex Legends",StringComparison.OrdinalIgnoreCase)||g.Name.Equals("Apex",StringComparison.OrdinalIgnoreCase)).Take(10).ToArray();
        var inventory=games.Length==0?"Apex не обнаружена в известных игровых каталогах; нестандартный путь не исключён.":string.Join("; ",games.Select(g=>g.Name+" / "+g.Launcher+" / "+(g.Drive??"диск не определён")));
        return inventory+"; Steam: "+(Running("steam")?"запущен":"не обнаружен")+"; EA app: "+(Running("EADesktop")?"запущен":"не обнаружен")+"; r5apex: "+(Running("r5apex")?"запущен":"не обнаружен")+". Это диагностика, не подтверждение исправности. Уточните код ошибки; проверка файлов Steam/EA app в согласованное окно обслуживания. https://help.ea.com/en/articles/apex-legends/error-codes/";
    }
}
