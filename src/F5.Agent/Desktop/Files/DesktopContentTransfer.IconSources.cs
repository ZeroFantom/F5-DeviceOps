namespace F5.AgentInternal;

internal static partial class DesktopContentTransfer {
    /// <summary>Разбирает ссылку на локальный ресурс, сохраняя запятые в пути и отрицательные индексы.</summary>
    static (string Path,int Index) IconSource(string? location){
        var path=(location??"").Trim();
        int index=0;
        var comma=path.LastIndexOf(',');
        if(comma>=0&&int.TryParse(path[(comma+1)..],out index))path=path[..comma];
        path=Environment.ExpandEnvironmentVariables(path.Trim().TrimStart('@').Trim('"'));
        if(path.ToLowerInvariant() is "shell32.dll" or "imageres.dll" or "main.cpl" or "mmsys.cpl")
            path=Path.Combine(Environment.SystemDirectory,path);
        return (path,index);
    }

    /// <summary>Выбирает локальные источники в порядке предпочтения без чтения файлов.</summary>
    static (string Path,int Index)[] IconCandidates(string? location,string? target,string? knownIcon,bool recipeWrapper){
        var custom=IconSource(location);
        // The default icon of a recognised wrapper is typically the updater or
        // Control Panel executable, not the app launched by the fixed recipe.
        // A distinct explicit source or nonzero resource index remains the user's choice.
        bool wrapperSource=recipeWrapper&&LinkNames.Equals(custom.Path,target);
        var candidates=new List<(string Path,int Index)>();
        if(!wrapperSource||custom.Index!=0)candidates.Add(custom);
        if(!wrapperSource)candidates.Add((custom.Path,0));
        candidates.Add((knownIcon??"",0));
        if(!recipeWrapper)candidates.Add((target??"",0));
        return candidates.Where(c=>c.Path.Length>0).Distinct().ToArray();
    }

    /// <summary>Проверяет предпочтение значка приложения, не запуская программы и не открывая ярлыки.</summary>
    internal static void IconCandidateSelfTest(){
        const string wrapper=@"C:\fixture\Discord\Update.exe",client=@"C:\fixture\Discord\app-1.0.9009\Discord.exe",custom=@"C:\fixture\app, custom.ico";
        (string,int)[] Pick(string? location,string? known=client,bool recognisedWrapper=true)=>IconCandidates(location,wrapper,known,recognisedWrapper);
        if(!Pick("\""+wrapper+"\",0").SequenceEqual([(client,0)])||
           !Pick(",0").SequenceEqual([(client,0)])||
           Pick(wrapper+",0",null).Length!=0||
           !Pick("\""+custom+"\",-42").SequenceEqual([(custom,-42),(custom,0),(client,0)])||
           !Pick(wrapper+",-42").SequenceEqual([(wrapper,-42),(client,0)])||
           !Pick(wrapper+",0",null,false).SequenceEqual([(wrapper,0)]))
            throw new Exception("Desktop shortcut application icon source preference");
    }
}
