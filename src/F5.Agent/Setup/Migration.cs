using System.Reflection;
using F5.Shared;
namespace F5.AgentInternal.Setup;
sealed partial class SetupForm {
    Task MigrationCheck(){
        Say("Проверка перехода на "+ReleaseVersion.Current+" (без изменения файлов)");
        foreach(var part in new[]{("Служба",Path.Combine(Root,"bin")),("Агент",Agent),("Старая автоматизация",Path.Combine(Root,"automation-bin")),("Updater",Path.Combine(Root,"updater","bin"))}){
            var file=Path.Combine(part.Item2,"F5.Shared.dll");if(!File.Exists(file)){Say(part.Item1+": не обнаружен");continue;}try{Say(part.Item1+": "+AssemblyName.GetAssemblyName(file).Version?.ToString(3));}catch{Say(part.Item1+": версия не определена");}
        }
        if(File.Exists(MigrationMarker))Say("Есть незавершённая миграция: используйте восстановление из того же комплекта.");
        var up=Path.Combine(Root,"updater");if(File.Exists(Path.Combine(up,"transaction.json")))Say("ВНИМАНИЕ: незавершённая транзакция Updater. Сначала восстановите её старой версией.");
        if(Directory.Exists(Path.Combine(Root,"automation-bin")))Say("Найден старый трёхкомпонентный формат. Не назначайте этому ПК новый двухкомпонентный релиз. Используйте мастер перехода из нового комплекта.");
        else Say("Старый каталог automation-bin не найден. Убедитесь, что Updater поддерживает двухкомпонентный формат.");
        Say("Настройки, журналы и токены не изменены. Для перехода запустите «Обновить или восстановить компоненты из комплекта».");return Task.CompletedTask;
    }
}
