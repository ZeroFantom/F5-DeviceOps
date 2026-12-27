using System.Text.Json.Serialization;
namespace F5.Shared;

/// <summary>Позиция объекта в сетке с исходной целью ярлыка, значком и изменениями редактора.</summary>
public record DesktopIcon(string Key,int X,int Y,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]string? OriginalTarget=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]byte[]? OriginalIconPng=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]string? Target=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]byte[]? IconPng=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]bool? UseTargetIcon=null){
    /// <summary>Показывает, переопределены ли цель ярлыка или источник значка.</summary>
    [JsonIgnore]public bool Customized=>Target!=null||IconPng!=null||UseTargetIcon==true;
}
/// <summary>Размеры рабочей области, шаг и координаты объектов. RawCoordinates=true подтверждает координаты без обрезки при захвате.</summary>
public record DesktopGrid(int Width,int Height,int StepX,int StepY,DesktopIcon[] Icons,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]DesktopProgram[]? Programs=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]DesktopIcon[]? SystemIcons=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]bool? RawCoordinates=null);
/// <summary>Снимок эталонной станции с сеткой, описаниями ярлыков, фонами и ссылкой на архив папок.</summary>
public record DesktopLayoutProfile(string SourceId,string SourceName,DateTimeOffset CapturedAt,DesktopGrid Grid,DesktopContent? Content=null,int ContentCount=0,byte[]? Preview=null,DesktopRename[]? Renames=null,bool HasDesktop=false,bool HasLock=false,bool? IncompleteGrid=null,DesktopFolderArchive? Archive=null,
    string? SlideshowId=null,int DesktopSlideCount=0,int LockSlideCount=0){
    /// <summary>Разрешает синхронизацию при наличии подтверждённо полной непустой сетки и описаний ярлыков.</summary>
    [JsonIgnore]public bool CanSync=>IncompleteGrid==false&&Content!=null&&Grid.Icons.Length>0;
}
/// <summary>Задание рабочего стола со сроком действия и данными для выбранной операции.</summary>
public record DesktopTask(string Id,string Kind,DesktopGrid? Grid,DateTimeOffset ExpiresAt,DesktopContent? Content=null,DesktopRename[]? Renames=null,DesktopBackground? Background=null,string? CaptureBackgrounds=null,bool IncludeFolders=false,DesktopFolderArchive? Archive=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]bool? AlignToGrid=null);
/// <summary>Соответствие предыдущего и нового имени ярлыка.</summary>
public record DesktopRename(string From,string To);
/// <summary>Правка позиции, имени, цели и оформления одного значка в эталоне.</summary>
public record DesktopEditIcon(string Key,int X,int Y,string? NewKey=null,string? Target=null,byte[]? IconPng=null,bool? UseTargetIcon=null);
/// <summary>Пакет правок для конкретной версии эталона с идентификатором исходной станции и временем снимка.</summary>
public record DesktopEditRequest(string SourceId,DateTimeOffset CapturedAt,DesktopEditIcon[] Icons,DesktopIcon[]? Folders=null);
/// <summary>Итог задания на станции с возможными данными снятого эталона.</summary>
public record DesktopTaskResult(string Id,bool Success,string Summary,DesktopGrid? Grid=null,DesktopContent? Content=null,byte[]? Preview=null,DesktopBackdrops? Backdrops=null,bool? IncompleteGrid=null,DesktopFolderArchive? Archive=null,bool Partial=false);
/// <summary>Параметры снятия эталона или обновления его метаданных на исходной станции.</summary>
public record DesktopCaptureRequest(string SourceId,bool IncludeContent=false,bool Confirm=false,bool RefreshMetadata=false,DateTimeOffset? CapturedAt=null,string? CaptureBackgrounds=null,bool IncludeFolders=false);
/// <summary>Выбранные станции и режим применения эталона с возможностью исключить отдельные значки.</summary>
public record DesktopApplyRequest(string SourceId,string[] AgentIds,bool Confirm,bool IncludeContent=false,string[]? ExcludeIcons=null,DateTimeOffset? CapturedAt=null,bool ApplySource=false,bool Exact=false,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]bool? AlignToGrid=null);
/// <summary>Запрос на восстановление ярлыков с выбором режима карантина для отсутствующих целей.</summary>
public record DesktopRepairRequest(string[] AgentIds,bool Confirm,bool QuarantineMissing=true){
    /// <summary>Выбирает вид задания восстановления в зависимости от разрешения на карантин.</summary>
    public string TaskKind()=>QuarantineMissing?"repair":"repair-only";
}
/// <summary>Состояние задания, его сроки и краткий итог для отображения в веб-панели.</summary>
public record DesktopTaskView(string Id,string AgentId,string Kind,string State,string? Summary,DateTimeOffset ExpiresAt,DateTimeOffset CreatedAt);
/// <summary>Представление доступных эталонов и истории заданий рабочего стола.</summary>
public record DesktopDashboard(DesktopLayoutProfile[] Profiles,DesktopTaskView[] Tasks);
/// <summary>Проверяет и редактирует эталон, рассчитывает размещение и сверяет результат на целевой станции.</summary>
public static class DesktopLayout {
    /// <summary>Проверяет длину ключа объекта и отсутствие управляющих символов.</summary>
    public static bool ValidKey(string? k)=>k is {Length:>0 and <=240}&&!k.Any(char.IsControl);
    /// <summary>Проверяет размеры и шаг сетки, границы координат и уникальность имён без учёта регистра.</summary>
    public static bool Valid(DesktopGrid? g)=>g!=null&&g.Width is >=100 and <=32768&&g.Height is >=100 and <=32768&&g.StepX is >=16 and <=1024&&g.StepY is >=16 and <=1024&&g.Icons is {Length:<=500}&&ValidSystemIcons(g)&&g.Icons.All(i=>i!=null&&ValidKey(i.Key)&&i.X>=0&&i.Y>=0&&i.X<g.Width&&i.Y<g.Height)&&g.Icons.Select(i=>i.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count()==g.Icons.Length;
    static readonly StringComparer Names=StringComparer.OrdinalIgnoreCase;

    /// <summary>Отделяет объекты пространства имён Windows от файлов, папок и пользовательских ключей.</summary>
    public const string SystemPrefix="@system/";

    /// <summary>Системные объекты доступны только для размещения. Они не могут содержать путь или команду.</summary>
    static bool ValidSystemIcons(DesktopGrid g)=>g.SystemIcons==null||g.SystemIcons.Length<=5&&
        g.SystemIcons.Length+g.Icons.Length<=500&&g.SystemIcons.All(i=>i!=null&&
            i.Key is "computer" or "recycleBin" or "network" or "controlPanel" or "userFiles"&&
            i.X>=0&&i.X<g.Width&&i.Y>=0&&i.Y<g.Height&&i.OriginalTarget==null&&!i.Customized&&
            (i.OriginalIconPng==null||DesktopAppearance.ValidIcon(i.OriginalIconPng)))&&
        g.SystemIcons.Select(i=>i.Key).Distinct(Names).Count()==g.SystemIcons.Length;

    /// <summary>Присоединяет видимые системные значки к локальному плану размещения, без их изображений.</summary>
    public static DesktopGrid WithSystemIcons(DesktopGrid grid)=>grid.SystemIcons is not {Length:>0}?grid:
        grid with{Icons=[..grid.Icons,..grid.SystemIcons.Select(i=>new DesktopIcon(SystemPrefix+i.Key,i.X,i.Y))],SystemIcons=null};

    /// <summary>Определяет перекрытие в одной ячейке с учётом ручного смещения соседних групп.</summary>
    static bool Overlap(DesktopGrid grid,DesktopIcon a,DesktopIcon b)=>
        Math.Abs(a.X-b.X)*2<grid.StepX&&Math.Abs(a.Y-b.Y)*2<grid.StepY;
    static bool ValidPrograms(DesktopProgram[]? programs)=>programs==null||programs.Length<=500&&
        programs.All(DesktopAppearance.ValidProgram)&&programs.Select(p=>p.Target).Distinct(Names).Count()==programs.Length;
    /// <summary>Проверяет формат ярлыков, программ, целей и ограничение на общий объём значков.</summary>
    public static bool ShortcutsOnly(DesktopGrid? grid)=>Valid(grid)&&ValidPrograms(grid!.Programs)&&grid.Icons.All(i=>Shortcut(i.Key)&&
        (i.OriginalTarget==null||DesktopAppearance.ValidTarget(i.Key,i.OriginalTarget))&&
        (i.Target==null||DesktopAppearance.ValidTarget(i.Key,i.Target))&&
        (i.OriginalIconPng==null||DesktopAppearance.ValidIcon(i.OriginalIconPng))&&
        (i.IconPng==null||i.UseTargetIcon!=true&&DesktopAppearance.ValidIcon(i.IconPng)))&&
        grid.Icons.Sum(i=>(long)(i.IconPng?.Length??0)+(i.OriginalIconPng?.Length??0))<=2*1024*1024;
    /// <summary>Распознаёт допустимое имя ярлыка .lnk или .url без компонентов пути.</summary>
    public static bool Shortcut(string? key)=>DesktopContentRules.Segment(key)&&!string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(key))&&
        (key!.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)||key.EndsWith(".url",StringComparison.OrdinalIgnoreCase));
    // Profiles created by earlier versions may carry screenshots, document
    // bytes and nested folders. Do not retain them, even as disabled entries.
    /// <summary>Удаляет устаревшие снимки и неподдерживаемые записи из старого эталона. Возвращает null для пустого профиля без фонов.</summary>
    public static DesktopLayoutProfile? Migrate(DesktopLayoutProfile profile){
        if(!Valid(profile.Grid))throw new InvalidDataException("Invalid desktop profile");
        var entries=profile.Content?.Entries??[];
        var nonLinks=entries.Where(e=>e!=null&&e.Kind!="shortcut").Select(e=>e.Path).ToHashSet(Names);
        var icons=profile.Grid.Icons.Where(i=>Shortcut(i.Key)&&!nonLinks.Contains(i.Key))
            .Select(i=>i with{
                OriginalTarget=DesktopAppearance.ValidTarget(i.Key,i.OriginalTarget)?i.OriginalTarget:null,
                Target=DesktopAppearance.ValidTarget(i.Key,i.Target)?i.Target:null
            }).ToArray();
        if(icons.Length==0&&!profile.HasDesktop&&!profile.HasLock)return null;
        var grid=profile.Grid with{Icons=icons};
        var keys=icons.Select(i=>i.Key).ToHashSet(Names);
        var aliases=profile.Renames?.Where(r=>r!=null&&keys.Contains(r.To)&&Shortcut(r.From)).ToArray();
        if(!ShortcutsOnly(grid)||!ValidRenames(grid,aliases))throw new InvalidDataException("Invalid shortcut metadata");
        var links=profile.Content==null?null:new DesktopContent(entries.Where(e=>e!=null&&keys.Contains(e.Path)&&DesktopContentRules.Valid(new([e]))).ToArray());
        if(links!=null&&!DesktopContentRules.Valid(links))throw new InvalidDataException("Invalid shortcut entries");
        return profile with{Grid=grid,Content=links,ContentCount=links?.Entries.Length??0,Preview=null,Renames=aliases,
            IncompleteGrid=icons.Length!=profile.Grid.Icons.Length?true:profile.IncompleteGrid};
    }
    // Merge only the captured metadata. Positions, names and manual overrides belong to the editor.
    // A renamed shortcut may still have its original name on the source until rollout.
    /// <summary>Обновляет исходные цели и значки совпавших ярлыков, сохраняя ручные правки и координаты.</summary>
    public static DesktopLayoutProfile Refresh(DesktopLayoutProfile saved,DesktopGrid fresh,DesktopContent content){
        if(!ShortcutsOnly(fresh)||!DesktopContentRules.Valid(content))throw new InvalidDataException();
        var aliases=(saved.Renames??[]).ToDictionary(a=>a.From,a=>a.To,Names);
        var found=fresh.Icons.ToLookup(i=>aliases.GetValueOrDefault(i.Key,i.Key),Names);
        var links=content.Entries.ToDictionary(e=>e.Path,Names);
        var entries=(saved.Content?.Entries??[]).ToDictionary(e=>e.Path,Names);
        var icons=saved.Grid.Icons.Select(icon=>{
            var matches=found[icon.Key].ToArray();
            if(matches.Length!=1)return icon;
            var now=matches[0];
            if(links.TryGetValue(now.Key,out var link))entries[icon.Key]=link with{Path=icon.Key};
            else entries.Remove(icon.Key);
            return icon with{OriginalIconPng=now.OriginalIconPng??icon.OriginalIconPng,OriginalTarget=now.OriginalTarget};
        }).ToArray();
        var system=saved.Grid.SystemIcons?.Select(i=>i with{
            OriginalIconPng=fresh.SystemIcons?.FirstOrDefault(f=>f.Key==i.Key)?.OriginalIconPng??i.OriginalIconPng
        }).ToArray();
        var grid=saved.Grid with{Icons=icons,SystemIcons=system,Programs=fresh.Programs??saved.Grid.Programs};
        var updated=new DesktopContent(entries.Values.ToArray());
        if(!ShortcutsOnly(grid)||!DesktopContentRules.Valid(updated))throw new InvalidDataException();
        return saved with{Grid=grid,Content=updated,ContentCount=entries.Count,CapturedAt=DateTimeOffset.UtcNow};
    }
    /// <summary>Проверяет уникальность предыдущих имён, сохранение расширений и наличие целей переименования в сетке.</summary>
    public static bool ValidRenames(DesktopGrid grid,DesktopRename[]? renames){
        if(renames==null)return true;
        if(renames.Length>1000)return false;
        var current=grid.Icons.Select(i=>i.Key).ToHashSet(Names);
        var previous=new HashSet<string>(Names);
        return renames.All(r=>r!=null&&Shortcut(r.From)&&Shortcut(r.To)&&Names.Equals(Path.GetExtension(r.From),Path.GetExtension(r.To))&&
            previous.Add(r.From)&&current.Contains(r.To)&&!current.Contains(r.From));
    }
    /// <summary>Применяет полный набор правок эталона и отклоняет конфликты ключей или позиций.</summary>
    public static DesktopLayoutProfile Edit(DesktopLayoutProfile p,DesktopEditIcon[] changes){
        if(changes==null||changes.Length!=p.Grid.Icons.Length||changes.Any(x=>x==null||!ValidKey(x.Key))||
            changes.Select(x=>x.Key).Distinct(Names).Count()!=changes.Length)throw new InvalidDataException("Проверьте список значков.");
        var edits=changes.ToDictionary(x=>x.Key,Names);
        var aliases=(p.Renames??[]).ToList();
        var icons=p.Grid.Icons.Select(icon=>{
            if(!edits.TryGetValue(icon.Key,out var change))throw new InvalidDataException("Неизвестный значок.");
            var key=change.NewKey??icon.Key;
            if(key!=icon.Key){
                if(!Shortcut(icon.Key)||!Shortcut(key)||Names.Equals(key,icon.Key)||p.Grid.Icons.Any(i=>Names.Equals(i.Key,key)))
                    throw new InvalidDataException("Новое имя ярлыка недопустимо или занято.");
                aliases.RemoveAll(r=>Names.Equals(r.To,icon.Key)&&Names.Equals(r.From,key));
                for(int n=0;n<aliases.Count;n++)if(Names.Equals(aliases[n].To,icon.Key))aliases[n]=aliases[n] with{To=key};
                aliases.Add(new(icon.Key,key));
            }
            return icon with{Key=key,X=change.X,Y=change.Y,Target=change.Target,IconPng=change.IconPng,UseTargetIcon=change.UseTargetIcon};
        }).ToArray();
        var grid=p.Grid with{Icons=icons};
        if(!ShortcutsOnly(grid)||!ValidRenames(grid,aliases.ToArray())||
            icons.Any(i=>grid.SystemIcons?.Any(s=>Overlap(grid,i,s))==true)||icons.Select(i=>(i.X,i.Y)).Distinct().Count()!=icons.Length)
            throw new InvalidDataException("Конфликт имён, формата ярлыков или координат.");
        var content=p.Content==null?null:new DesktopContent(p.Content.Entries.Select(e=>
            e.Kind=="shortcut"&&edits.TryGetValue(e.Path,out var edit)&&edit.NewKey!=null?e with{Path=edit.NewKey}:e).ToArray());
        if(content!=null&&!DesktopContentRules.Valid(content))throw new InvalidDataException("Конфликт с сохранённым содержимым.");
        return p with{CapturedAt=DateTimeOffset.UtcNow,Grid=grid,Content=content,Renames=aliases.ToArray()};
    }
    // Explorer allows hand-placed groups with independent offsets inside a cell.
    // Preserve those offsets. Only snap to a free cell if a smaller display or an
    // unrelated item would otherwise cause a collision.
    /// <summary>Префикс внутреннего ключа папки при совместном размещении с ярлыками.</summary>
    public const string FolderPrefix="@/";
    /// <summary>Рассчитывает позиции совпавших объектов с учётом геометрии целевого экрана и занятых ячеек.</summary>
    public static DesktopIcon[] Plan(DesktopGrid source,DesktopGrid target,bool exact=false,DesktopIcon[]? folders=null,bool? alignToGrid=null){
        if(!Valid(source)||!Valid(target))throw new InvalidDataException("Invalid desktop grid");
        if(exact&&!ShortcutsOnly(source)||alignToGrid!=null&&!exact)throw new InvalidDataException();
        if(alignToGrid==false&&(source.RawCoordinates!=true||target.RawCoordinates!=true))
            throw new InvalidOperationException("Для свободного размещения снимите новый эталон без обрезанных координат и проверьте рабочую область ПК.");
        if(folders is {Length:>0}){
            if(!exact||folders.Any(f=>!DesktopFolderArchive.FolderName(f.Key)))throw new InvalidDataException();
            source=source with{Icons=[..source.Icons,..folders.Select(f=>new DesktopIcon(FolderPrefix+f.Key,f.X,f.Y))]};
            if(!Valid(source))throw new InvalidDataException("Invalid desktop folders");
        }
        int cols=Math.Max(1,target.Width/target.StepX),rows=Math.Max(1,target.Height/target.StepY);
        target=WithSystemIcons(target);
        var available=target.Icons.ToDictionary(i=>i.Key,Names);
        // Never change visibility in Windows. Only place a system object present on both machines.
        source=WithSystemIcons(source with{SystemIcons=source.SystemIcons?.Where(i=>available.ContainsKey(SystemPrefix+i.Key)).ToArray()});
        var matched=source.Icons.Where(i=>available.ContainsKey(i.Key)).OrderBy(i=>i.X).ThenBy(i=>i.Y).ThenBy(i=>i.Key,StringComparer.OrdinalIgnoreCase).ToArray();
        var moving=matched.Select(i=>i.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(exact&&(matched.Length==0||matched.Length!=source.Icons.Length||
            target.Icons.Any(i=>Shortcut(i.Key)&&!moving.Contains(i.Key))))
            throw new InvalidOperationException("Состав ярлыков не соответствует эталону.");
        var stationary=target.Icons.Where(i=>!moving.Contains(i.Key)).ToArray();
        static int Project(int p,int size,int step,int dst,int spacing){
            if(size==dst)return p;
            int extent=Math.Max(0,dst-spacing);
            int projected=(int)Math.Round(Math.Clamp((double)p/Math.Max(1,size-step),0,1)*extent);
            // The final partial row/column cannot hold a full cell on a smaller desktop.
            return dst>=size?projected:Math.Min(projected,Math.Max(0,dst/spacing-1)*spacing);
        }
        var projected=matched.Select(i=>new DesktopIcon(i.Key,
            Project(i.X,source.Width,source.StepX,target.Width,target.StepX),
            Project(i.Y,source.Height,source.StepY,target.Height,target.StepY))).ToArray();
        bool sameArea=source.Width==target.Width&&source.Height==target.Height;
        bool Conflicts(DesktopIcon i,DesktopIcon j)=>sameArea?Overlap(target,i,j):
            Math.Abs(i.X-j.X)<target.StepX-2&&Math.Abs(i.Y-j.Y)<target.StepY-2;
        if(alignToGrid==false){
            // Preserve pixel coordinates on the same work area; otherwise project proportionally
            // against the available origin-normalized area and clamp to a full target cell.
            static int Scale(int p,int size,int dst,int spacing)=>size==dst?p:
                (int)Math.Clamp(Math.Round((double)p*dst/size),0,Math.Max(0,dst-spacing));
            var raw=matched.Select(i=>new DesktopIcon(i.Key,
                Scale(i.X,source.Width,target.Width,target.StepX),
                Scale(i.Y,source.Height,target.Height,target.StepY))).ToArray();
            var fixedRaw=new List<DesktopIcon>(stationary);
            foreach(var item in raw){
                if(fixedRaw.Any(other=>Conflicts(item,other)))
                    throw new InvalidOperationException("Свободная позиция занята другим значком. Измените свободную раскладку или включите выравнивание по сетке.");
                fixedRaw.Add(item);
            }
            return raw;
        }
        // Reserve every undisturbed position first. A single extra local shortcut must not snap
        // all the hand-placed groups to the Windows grid or push them into each other's cells.
        var fixedItems=new List<DesktopIcon>(stationary);
        var result=new DesktopIcon[projected.Length];
        var pending=new List<int>();
        for(int n=0;n<projected.Length;n++){
            var item=projected[n];
            if(alignToGrid==true){pending.Add(n);continue;}
            bool blocked=stationary.Any(other=>Conflicts(item,other));
            if(sameArea&&exact&&blocked)
                throw new InvalidOperationException("Позиция эталона занята другим объектом рабочего стола. Освободите ячейку и повторите.");
            if(blocked||!sameArea&&fixedItems.Any(other=>Conflicts(item,other))){
                pending.Add(n);
                continue;
            }
            result[n]=item;
            fixedItems.Add(item);
        }
        if(pending.Count==0)return result;
        var occupied=new HashSet<(int x,int y)>();
        static int Cell(int p,int step,int count)=>Math.Clamp((int)Math.Round((double)p/step),0,count-1);
        foreach(var i in fixedItems){
            var x=Cell(i.X,target.StepX,cols);var y=Cell(i.Y,target.StepY,rows);
            for(int u=Math.Max(0,x-1);u<=Math.Min(cols-1,x+1);u++)
                for(int v=Math.Max(0,y-1);v<=Math.Min(rows-1,y+1);v++)
                    if(Conflicts(i,new("",u*target.StepX,v*target.StepY)))occupied.Add((u,v));
        }
        if((long)cols*rows-occupied.Count<pending.Count)throw new InvalidOperationException("Недостаточно свободных ячеек рабочего стола.");
        foreach(int n in pending){
            var i=projected[n];
            var x=Cell(i.X,target.StepX,cols);var y=Cell(i.Y,target.StepY,rows);
            (int x,int y) chosen=(-1,-1);long best=long.MaxValue;
            // Search nearest grid ring; stop once a later ring cannot improve squared distance.
            for(int radius=0;radius<cols+rows;radius++){
                for(int dx=-radius;dx<=radius;dx++){
                    int dy=radius-Math.Abs(dx);
                    foreach(var sign in dy==0?new[]{1}:new[]{-1,1}){
                        var xx=x+dx;var yy=y+dy*sign;
                        if(xx<0||xx>=cols||yy<0||yy>=rows||occupied.Contains((xx,yy)))continue;
                        long dist=(long)dx*dx+(long)dy*dy;
                        if(dist<best){best=dist;chosen=(xx,yy);}
                    }
                }
                if(best!=long.MaxValue&&(long)(radius+1)*(radius+1)>2*best)break;
            }
            if(chosen.x<0)throw new InvalidOperationException("Нет свободной ячейки.");
            occupied.Add(chosen);result[n]=new(i.Key,chosen.x*target.StepX,chosen.y*target.StepY);
        }
        return result;
    }
    /// <summary>Сравнивает размеры экранов и шаги размещения по обеим осям.</summary>
    public static bool SameGeometry(DesktopGrid a,DesktopGrid b)=>
        (a.Width,a.Height,a.StepX,a.StepY)==(b.Width,b.Height,b.StepX,b.StepY);
    /// <summary>Сверяет координаты ожидаемых значков и в точном режиме дополнительно проверяет количество ярлыков.</summary>
    public static bool Verified(DesktopGrid expected,DesktopGrid actual,bool exact,bool inventoryOnly=false){
        // A clean destination may have only folders or native Windows icons before the first transfer.
        if(!Valid(expected)||!Valid(actual)||!SameGeometry(expected,actual)||
           expected.Icons.Length==0&&(!inventoryOnly||!exact))return false;
        expected=WithSystemIcons(expected);
        actual=WithSystemIcons(actual);
        var observed=actual.Icons.ToDictionary(i=>i.Key,Names);
        if(exact&&actual.Icons.Count(i=>Shortcut(i.Key))!=expected.Icons.Count(i=>Shortcut(i.Key)))return false;
        return expected.Icons.All(i=>observed.TryGetValue(i.Key,out var after)&&i.X==after.X&&i.Y==after.Y);
    }
    /// <summary>Проверяет перенос сетки, редактирование, миграцию и обработку конфликтующих координат.</summary>
    public static void SelfTest(){
        var s=new DesktopGrid(1920,1040,80,80,[new("A",0,0),new("B",1760,880),new("C",80,0),new("Missing",160,0)]);
        var t=new DesktopGrid(1280,680,100,100,[new("A",0,0),new("B",0,100),new("C",0,200),new("Extra",0,0)]);
        var p=Plan(s,t);if(p.Length!=3||p.Select(i=>(i.X,i.Y)).Distinct().Count()!=3||p.Any(i=>i.X<0||i.X>1100||i.Y<0||i.Y>500||i.X==0&&i.Y==0)||p.Single(i=>i.Key=="B").X<900)throw new Exception("Desktop smaller grid mapping failed");
        var large=new DesktopGrid(2560,1400,120,100,t.Icons);var q=Plan(s,large);if(q.Single(i=>i.Key=="B").X<=p.Single(i=>i.Key=="B").X)throw new Exception("Desktop larger grid mapping failed");
        var manual=new DesktopGrid(1920,1032,76,100,[new("A.lnk",173,188),new("B.lnk",249,188),new("C.lnk",168,587),new("D.lnk",446,585)]);
        var moved=manual with{Icons=[new("A.lnk",152,200),new("B.lnk",228,200),new("C.lnk",152,600),new("D.lnk",456,600)]};
        if(!Plan(manual,moved,true).SequenceEqual(manual.Icons.OrderBy(i=>i.X))||Verified(manual,moved,true)||
            !Verified(manual,manual,true)||Verified(manual,manual with{Icons=[..manual.Icons,new("Extra.lnk",1,1)]},true)||
            Verified(manual,manual with{Width=1600},true))throw new Exception("Explorer free placement or exact readback");
        var rawGrid=manual with{RawCoordinates=true};
        var rawTarget=moved with{RawCoordinates=true};
        if(!Plan(rawGrid,rawTarget,true,alignToGrid:false).SequenceEqual(manual.Icons.OrderBy(i=>i.X)))
            throw new Exception("Free placement changed same-area pixel coordinates");
        var rawScaled=Plan(rawGrid,rawTarget with{Width=3840,Height=2064},true,alignToGrid:false);
        if(rawScaled.Single(i=>i.Key=="A.lnk") is not {X:346,Y:376})throw new Exception("Free placement proportional projection");
        var edge=new DesktopGrid(1920,1080,80,80,[new("A.lnk",1919,1079)],RawCoordinates:true);
        var small=new DesktopGrid(800,600,80,80,[new("A.lnk",0,0)],RawCoordinates:true);
        if(Plan(edge,small,true,alignToGrid:false).Single() is not {X:720,Y:520})
            throw new Exception("Free placement did not clamp projected cells");
        static void Denied(Action action){
            try{action();}catch(InvalidOperationException){return;}
            throw new Exception("Unsafe free placement accepted");
        }
        Denied(()=>Plan(manual,rawTarget,true,alignToGrid:false));
        Denied(()=>Plan(rawGrid,moved,true,alignToGrid:false));
        Denied(()=>Plan(rawGrid,rawTarget with{Icons=[..rawTarget.Icons,new("#local",173,188)]},true,alignToGrid:false));
        var aligned=Plan(manual,moved with{Icons=[..moved.Icons,new("#local",152,200)]},true,alignToGrid:true);
        if(aligned.Length!=manual.Icons.Length||aligned.Any(i=>i.X%76!=0||i.Y%100!=0||
            i.X==152&&i.Y==200)||aligned.Select(i=>(i.X,i.Y)).Distinct().Count()!=aligned.Length)
            throw new Exception("Grid alignment failed to reserve stationary cells");
        var larger=moved with{Width=2560,Height=1392,StepX=75,StepY=98};
        var scaled=Plan(manual,larger,true);
        if(scaled.Single(i=>i.Key=="A.lnk") is not {X:233,Y:261}||scaled.Single(i=>i.Key=="B.lnk").X!=336)
            throw new Exception("Desktop projection lost manual offsets");
        var dir=new DesktopIcon("Tools",244,687);
        var raw=new DesktopLayoutProfile("fixture","fixture",DateTimeOffset.UtcNow,manual,
            Archive:new(Guid.NewGuid().ToString("N"),100,new string('0',64),1,0,[dir]));
        var occupied=moved with{Icons=[..moved.Icons,new("Extra.lnk",173,188)]};
        var preserved=Plan(manual,occupied);
        if(preserved.Single(i=>i.Key=="A.lnk").X==173&&preserved.Single(i=>i.Key=="A.lnk").Y==188||
           manual.Icons.Skip(1).Any(i=>!preserved.Contains(i)))
            throw new Exception("Unrelated items must keep all reference offsets");
        var windows=manual with{SystemIcons=[new("recycleBin",99,22),new("network",906,524)]};
        var local=moved with{SystemIcons=[new("recycleBin",1,2)]};
        var withShell=Plan(windows,local,true);
        if(withShell.Length!=5||!withShell.Contains(new(SystemPrefix+"recycleBin",99,22))||
           Valid(windows with{SystemIcons=[new("untrusted",0,0)]})||
           Valid(windows with{SystemIcons=[new("computer",0,0,Target:"unsafe")]}))
            throw new Exception("Native desktop icons must be fixed identities and optional on the target");
        var empty=manual with{Icons=[]};
        var nativeOnly=local with{Icons=[]};
        if(!Verified(empty,empty,true,inventoryOnly:true)||Verified(empty,moved,true,inventoryOnly:true)||
           Verified(empty,empty,true)||!Verified(nativeOnly,WithSystemIcons(nativeOnly),true,inventoryOnly:true)||
           Verified(nativeOnly,empty,true,inventoryOnly:true))throw new Exception("Clean destination inventory");
        var edited=Edit(raw,raw.Grid.Icons.Select(i=>new DesktopEditIcon(i.Key,i.X,i.Y+(i.Key=="A.lnk"?1:0))).ToArray());
        if(edited.Grid.Icons[0].Y!=189)throw new Exception("Manual one-pixel edit lost");
        var both=moved with{Icons=[..moved.Icons,new(FolderPrefix+dir.Key,150,900)]};
        var all=Plan(manual,both,true,[dir]);
        var after=both with{Icons=all};
        if(all.Single(i=>i.Key.StartsWith(FolderPrefix,StringComparison.Ordinal)) is not {X:244,Y:687}||
            !Verified(after,after,true)||Verified(after,both,true))throw new Exception("Folder and shortcut layout");
        var wide=Plan(manual,both with{Width=2560,Height=1392,StepX=75,StepY=98},true,[dir]);
        if(wide.Length!=5||wide.Select(i=>(i.X,i.Y)).Distinct().Count()!=5||wide.Single(i=>!Shortcut(i.Key)).Y<=dir.Y)
            throw new Exception("Folder not scaled with shortcuts");
        try{Plan(manual,moved with{Icons=[..moved.Icons,new("Extra.lnk",1,1)]},true);throw new Exception("Unexpected shortcut accepted");}catch(InvalidOperationException){}
        try{Plan(manual,moved with{Icons=[..moved.Icons,new("#0",173,188)]},true);throw new Exception("Occupied reference accepted");}catch(InvalidOperationException){}
        var bad=s with{Icons=[new("same",0,0),new("Same",1,1)]};if(Valid(bad))throw new Exception("Duplicate shell key accepted");
        var profile=new DesktopLayoutProfile("id","source",DateTimeOffset.UtcNow,s with{Icons=[new("Game.lnk",0,0)]},
            new([new("Game.lnk","shortcut",Exe:"game.exe",Parent:"Game")]));
        var renamed=Edit(profile,[new("Game.lnk",80,160,"Игры.lnk")]);
        if(renamed.Content!.Entries.Single().Path!="Игры.lnk"||renamed.Renames!.Single().From!="Game.lnk"||
           renamed.Content.Entries[0].Exe!="game.exe")throw new Exception("Shortcut content name mismatch");
        if(Edit(renamed,[new("Игры.lnk",0,0,"Game.lnk")]).Renames!.Single().From!="Игры.lnk")throw new Exception("Shortcut reverse mapping");
        var old=profile with{
            Grid=profile.Grid with{Icons=[..profile.Grid.Icons,new("Folder.lnk",10,0),new("Readme.txt",20,0)]},
            Preview=[1,2],Content=new([..profile.Content!.Entries,new("Folder.lnk","directory"),
                new("Folder.lnk/Private.lnk","shortcut",Exe:"game.exe",Parent:"Game"),new("Readme.txt","file",[1,2])])};
        var clean=Migrate(old);
        if(clean?.Grid.Icons.Single().Key!="Game.lnk"||clean.Preview!=null||clean.ContentCount!=1||
           clean.Content?.Entries.Single()!=profile.Content.Entries[0])throw new Exception("Legacy desktop retained private files");
        DesktopContentRules.SelfTest();
        DesktopAppearance.SelfTest();
        if(new DesktopRepairRequest([],true).TaskKind()!="repair"||new DesktopRepairRequest([],true,false).TaskKind()!="repair-only")throw new Exception("Desktop repair mode contract failed");
        Console.WriteLine("PASS: desktop resolution/DPI grid adaptation, collision avoidance, missing icons and bounds");
    }
}
