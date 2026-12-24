using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
namespace F5.Shared;

// Built-in catalog: no remote executable content, no installer scenarios, no arbitrary UI selectors.
/// <summary>Каталог разрешённых диалогов Windows и подписей элементов для сценариев гостя.</summary>
public static class GuestScenarioCatalog {
    /// <summary>Ревизия каталога разрешённых диалогов и действий.</summary>
    public const int Revision=1;
    /// <summary>Максимальное число шагов линейного сценария.</summary>
    public const int MaxSteps=4;
    /// <summary>Предел числа узлов при обходе дерева элементов интерфейса.</summary>
    public const int MaxNodes=160;
    /// <summary>Наибольшая глубина поиска внутри окна приложения.</summary>
    public const int MaxDepth=8;
    /// <summary>Максимальное число подходящих элементов для выбора действия.</summary>
    public const int MaxCandidates=24;
    /// <summary>Описание диалога, необходимого разрешения, вкладок и кнопок.</summary>
    public sealed record Dialog(string Id,string Name,string Policy,string[] Titles,string[] Tabs,string[] Buttons);
    /// <summary>Возвращает разрешённый диалог по стабильному идентификатору.</summary>
    public static Dialog? Find(string? id)=>id switch{
        "sound"=>new("sound","Окно звука","windowExploration",["Sound","Звук"],["Playback","Воспроизведение","Recording","Запись","Sounds","Звуки","Communications","Связь"],["Properties","Свойства"]),
        "mouse"=>new("mouse","Окно мыши","windowExploration",["Mouse Properties","Свойства: Мышь","Свойства мыши","Мышь"],["Buttons","Кнопки мыши","Кнопки","Pointers","Указатели","Pointer Options","Параметры указателя","Wheel","Колесико","Колёсико","Колесо","Hardware","Оборудование"],[]),
        _=>null};
    /// <summary>Перечисляет диалоги, доступные редактору сценариев.</summary>
    public static Dialog[] List()=>[Find("sound")!,Find("mouse")!];
    /// <summary>Сопоставляет подпись с допустимым элементом заданного типа в выбранном диалоге.</summary>
    public static string? Canonical(string? id,string? type,string? name){
        var dialog=Find(id);if(dialog==null||name==null)return null;
        return (type=="tab"?dialog.Tabs:type=="button"?dialog.Buttons:Array.Empty<string>()).FirstOrDefault(n=>n.Equals(name,StringComparison.OrdinalIgnoreCase));
    }
    /// <summary>Проверяет заголовок окна по локализованным именам из каталога.</summary>
    public static bool Title(string? id,string title)=>Find(id)?.Titles.Contains(title,StringComparer.Ordinal)==true;
    /// <summary>Проверяет допустимые элементы и отказ при неизвестном диалоге.</summary>
    public static void SelfTest(){
        void Assert(bool ok){if(!ok)throw new InvalidOperationException("Guest scenario catalog contract failed");}
        Assert(List().Length==2&&Find("browser")==null&&Find(CommandId.UpdateGhub)==null);
        Assert(Canonical("sound","tab","запись")=="Запись"&&Canonical("mouse","tab","Параметры указателя")!=null);
        Assert(Canonical("sound","button","Применить")==null&&Canonical("mouse","button","OK")==null&&Canonical("sound","edit","Запись")==null);
        Assert(Title("sound","Звук")&&!Title("mouse","Звук"));
        var copy=Find("sound")!;copy.Tabs[0]="Injected";Assert(Canonical("sound","tab","Injected")==null);
        Console.WriteLine("PASS: built-in guest scenario catalog isolation, exact UI scope, limits");
    }
}
