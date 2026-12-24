using System.Diagnostics;
using F5.Shared;

// Read-only diagnosis: no game launch in SYSTEM, file deletion, driver changes or account access.
static class ApexDiagnostic {
    static bool Running(string name){var processes=Process.GetProcessesByName(name);try{return processes.Length>0;}finally{foreach(var p in processes)p.Dispose();}}
    internal static string Run(){
        var games=SoftwareInventory.Games().Where(g=>g.Name.Contains("Apex Legends",StringComparison.OrdinalIgnoreCase)||g.Name.Equals("Apex",StringComparison.OrdinalIgnoreCase)).Take(10).ToArray();
        var inventory=games.Length==0?"В известных игровых каталогах Apex не найдена. Возможна установка в другую папку.":
            string.Join(". ",games.Select(g=>g.Name+" / "+g.Launcher+" ("+(g.Drive??"диск не определён")+")"))+".";
        string Status(string label,string name)=>$"Процесс {label} {(Running(name)?"запущен":"не запущен")}.";
        return inventory+" "+Status("Steam","steam")+" "+Status("EA app","EADesktop")+" "+Status("r5apex","r5apex")+
            " Проверка процессов не определяет, установлены ли лаунчеры. Уточните код ошибки и проверьте файлы в Steam или EA app в согласованное окно обслуживания. https://help.ea.com/en/articles/apex-legends/error-codes/";
    }
}
