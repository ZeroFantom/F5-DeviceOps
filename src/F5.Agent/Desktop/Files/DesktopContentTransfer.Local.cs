using F5.Shared;
using System.Runtime.InteropServices;

namespace F5.AgentInternal;

/// <summary>Отчёт о переносе и признак пропущенных или неподтверждённых целей.</summary>
internal readonly record struct DesktopTransferResult(string Summary,bool Partial);

internal static partial class DesktopContentTransfer {
    /// <summary>Показывает только имена из самого эталона, без путей профиля, аргументов и личных файлов станции.</summary>
    static string ReferenceNames(IEnumerable<string> names){
        // A task can contain two such lists. Each name is already limited to 180 characters.
        const int limit=3;
        var items=names.Take(limit+1).ToArray();
        if(items.Length==0)return "";
        var text=string.Join(", ",items.Take(limit));
        return " ("+text+(items.Length>limit?", …":"")+")";
    }

    /// <summary>Проверяет, соответствует ли локальная ссылка фиксированному способу запуска.</summary>
    static string? ReadRecipe(object shell,string file){
        object item=((dynamic)shell).CreateShortcut(file);
        try{
            dynamic link=item;
            string path=Environment.ExpandEnvironmentVariables((string?)link.TargetPath??"").Trim().Trim('"');
            string? args=link.Arguments;
            return DesktopLocalLaunch.Recognize(path,args,Environment.SystemDirectory,DiscordInstallation.Root);
        }finally{Release(item);}
    }

    /// <summary>Для старого эталона Discord требуется подтверждение по штатному ярлыку в меню «Пуск» текущего профиля.</summary>
    static string? LegacyRecipe(object shell,string key){
        if(!LinkNames.Equals(key,"Discord.lnk"))return null;
        var start=Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        if(!DesktopShortcutRepair.NoLinks(start))return null;
        foreach(var folder in new[]{"Discord Inc","Discord",""}){
            var file=Path.Combine(start,folder,"Discord.lnk");
            try{
                if(Safe(file)&&new FileInfo(file).Length<=1024*1024&&ReadRecipe(shell,file)==DesktopShortcutRecipe.Discord)
                    return DesktopShortcutRecipe.Discord;
            }catch(Exception e)when(e is IOException or UnauthorizedAccessException or COMException){
                continue;
            }
        }
        return null;
    }

    /// <summary>Проверяет целевой путь, штатные аргументы и при необходимости значок уже записанного ярлыка.</summary>
    static bool MatchesLaunch(object shell,string file,DesktopLocalLaunch launch,bool checkIcon){
        object? item=null;
        try{
            item=((dynamic)shell).CreateShortcut(file);
            dynamic link=item;
            string target=Environment.ExpandEnvironmentVariables((string?)link.TargetPath??"").Trim().Trim('"');
            string args=(string?)link.Arguments??"";
            return LinkNames.Equals(target,launch.Target)&&args==launch.Arguments&&
                (!checkIcon||LinkNames.Equals(IconSource((string?)link.IconLocation).Path,launch.Icon));
        }catch(COMException){return false;}
        finally{Release(item);}
    }

    /// <summary>Собирает новый локальный ярлык в отдельном файле без переноса сторонних аргументов или данных LNK.</summary>
    static void WriteLaunch(object shell,string folder,DesktopIcon icon,DesktopLocalLaunch launch,string stage){
        // The application image is Discord.exe or the specific CPL, never Update.exe or control.exe.
        var image=icon.UseTargetIcon==true||icon.IconPng==null?launch.Icon:DesktopImages.Save(icon.IconPng,folder,true);
        object item=((dynamic)shell).CreateShortcut(stage);
        try{
            dynamic link=item;
            link.TargetPath=launch.Target;
            link.WorkingDirectory=Path.GetDirectoryName(launch.Target);
            link.Arguments=launch.Arguments;
            link.IconLocation=image+",0";
            link.Save();
        }finally{Release(item);}
        if(!MatchesLaunch(shell,stage,launch,icon.IconPng==null))
            throw new DesktopReadError("Не удалось проверить локальный ярлык "+icon.Key+".");
    }
}
