using F5.Shared;
using Recipe = F5.Shared.DesktopShortcutRecipe;

namespace F5.AgentInternal;

/// <summary>Ищет установленный клиент Discord в профиле текущего пользователя, исключая перенаправленные каталоги.</summary>
internal static class DiscordInstallation {
    /// <summary>Издатели клиентского приложения и программы обновления Discord.</summary>
    internal static readonly string[] Publishers=["Discord Inc.","Discord Inc","Discord, Inc."];

    /// <summary>Каталог стабильного выпуска Discord для текущего сеанса.</summary>
    internal static string Root=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Discord");

    /// <summary>Извлекает номер версии из стандартного имени подкаталога Discord.</summary>
    internal static Version? AppVersion(string name)=>name.StartsWith("app-",StringComparison.OrdinalIgnoreCase)&&
        Version.TryParse(name.AsSpan(4),out var version)?version:null;

    /// <summary>Ищет последний клиент. Не проверяет подпись, её проверяет потребитель перед использованием пути.</summary>
    internal static string? Find(){
        var root=Root;
        if(!DesktopShortcutRepair.NoLinks(root))return null;
        return Directory.EnumerateDirectories(root,"app-*").Take(100)
            .Select(x=>(Version:AppVersion(Path.GetFileName(x)),File:Path.Combine(x,"Discord.exe")))
            .Where(x=>x.Version!=null&&DesktopShortcutRepair.NoLinks(x.File)&&File.Exists(x.File))
            .OrderByDescending(x=>x.Version).Select(x=>x.File).FirstOrDefault();
    }
}

/// <summary>Проверенные локальные параметры ярлыка. Аргументы выбираются только из констант агента.</summary>
internal sealed record DesktopLocalLaunch(string Target,string Arguments,string Icon){
    const string DiscordArguments="--processStart Discord.exe";
    static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;

    /// <summary>Имена системных компонентов Windows и их канонические имена в панели управления.</summary>
    static readonly (string Recipe,string Library,string Arguments)[] Controls=[
        (Recipe.Sound,"mmsys.cpl","/name Microsoft.Sound"),
        (Recipe.Mouse,"main.cpl","/name Microsoft.Mouse")
    ];

    /// <summary>Распознаёт только фиксированные команды. Имя самого ярлыка не определяет, что запускать.</summary>
    internal static string? Recognize(string target,string? arguments,string system,string discord){
        if(target.Length==0)return null;
        var args=(arguments??"").Trim();
        if(Same.Equals(target,Path.Combine(discord,"Update.exe"))&&
           (Same.Equals(args,DiscordArguments)||Same.Equals(args,"--processStart \"Discord.exe\"")))return Recipe.Discord;
        var parent=Path.GetDirectoryName(target);
        if(parent!=null&&args.Length==0&&Same.Equals(Path.GetFileName(target),"Discord.exe")&&
           DiscordInstallation.AppVersion(Path.GetFileName(parent))!=null&&
           Same.Equals(Path.GetDirectoryName(parent),discord))return Recipe.Discord;
        foreach(var item in Controls){
            var library=Path.Combine(system,item.Library);
            if(Same.Equals(target,library)&&args.Length==0)return item.Recipe;
            if(Same.Equals(target,Path.Combine(system,"control.exe"))&&
               (Same.Equals(args,item.Arguments)||Same.Equals(args,item.Library)||Same.Equals(args,library)))return item.Recipe;
            if(Same.Equals(target,Path.Combine(system,"rundll32.exe"))&&
               Same.Equals(args,"shell32.dll,Control_RunDLL "+item.Library))return item.Recipe;
        }
        return null;
    }

    /// <summary>Выбирает источник значка в текущем профиле, даже когда путь в ярлыке устарел после обновления.</summary>
    internal static string? IconSource(string? recipe)=>recipe switch{
        Recipe.Discord=>DiscordInstallation.Find(),
        Recipe.Sound or Recipe.Mouse=>Path.Combine(Environment.SystemDirectory,Controls.Single(c=>c.Recipe==recipe).Library),
        _=>null
    };

    /// <summary>Готовит ярлык, не запуская приложение. Подписанный клиент служит запасным вариантом при отсутствии обновлятора.</summary>
    internal static DesktopLocalLaunch? Resolve(string recipe){
        try{
            var icon=IconSource(recipe);
            if(icon==null||!DesktopShortcutRepair.NoLinks(icon)||!File.Exists(icon))return null;
            if(recipe==Recipe.Discord){
                if(!GuestAppPilot.Signed(icon,Recipe.Discord))return null;
                var updater=Path.Combine(DiscordInstallation.Root,"Update.exe");
                return DesktopShortcutRepair.NoLinks(updater)&&File.Exists(updater)&&GuestAppPilot.Signed(updater,Recipe.Discord)
                    ?new(updater,DiscordArguments,icon):new(icon,"",icon);
            }
            var control=Path.Combine(Environment.SystemDirectory,"control.exe");
            var arguments=Controls.Single(c=>c.Recipe==recipe).Arguments;
            return DesktopShortcutRepair.NoLinks(control)&&File.Exists(control)?new(control,arguments,icon):null;
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException){
            return null;
        }
    }
}
