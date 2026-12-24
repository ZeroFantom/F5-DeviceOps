namespace F5.Shared;

/// <summary>Штатная процедура поставщика. Не команда исполнения и не свидетельство успешного ремонта.</summary>
public sealed record GameRepairGuide(string Key,string Name,string Steps,string SourceUrl);
/// <summary>Справочник ручной проверки и восстановления игровых файлов в поддерживаемых лаунчерах.</summary>
public static class GameRepairCatalog {
    static readonly GameRepairGuide[] Guides=[
        new("steam","Steam","Библиотека → свойства выбранной игры → установленные файлы → проверка целостности.","https://help.steampowered.com/ru/faqs/view/0C48-FCBD-DA71-93EB"),
        new("epic","Epic Games Launcher","Выберите игру из собственной библиотеки Epic, откройте управление и проверку файлов. Preview и Legacy имеют разные интерфейсы; для сторонних игр используйте их родной лаунчер.","https://www.epicgames.com/help/c-32735058/c-36403860/a17813569"),
        new("riot","Riot Client","Войдите в клиент, откройте настройки профиля, выберите нужную игру и штатное восстановление. Только поддерживаемые игры Riot.","https://support.riotgames.com/en-us/riot/connectivity/riot-client-full-repair-tool"),
        new("battlenet","Battle.net","Выберите установленную игру в клиенте и штатное сканирование и восстановление. Уточните доступность функции для выбранной игры.","https://eu.support.blizzard.com/es/help/article/6572"),
        new("ea-app","EA app","Выберите установленную игру из библиотеки и штатное восстановление через меню управления.","https://help.ea.com/ru/articles/orders-and-rewards/ea-app-game-download-installation-loading-not-working/"),
        new("ubisoft","Ubisoft Connect","Откройте управление выбранной игрой и проверку файлов в Ubisoft Connect PC.","https://www.ubisoft.com/en-us/help/connectivity-and-performance/article/verifying-game-files-in-ubisoft-connect/000060529"),
        new("gog","GOG GALAXY","Для игры из GOG откройте управление установкой и проверку/восстановление. Для подключённых сторонних игр используйте родной лаунчер.","https://support.gog.com/hc/en-us/articles/360003930017-My-game-data-is-corrupt-How-can-I-repair-my-game")
    ];
    /// <summary>Что проверить перед запуском штатной процедуры восстановления файлов.</summary>
    public const string Preconditions="Только на свободной станции в согласованное окно обслуживания. Штатно закройте игру, подтвердите источник, учётную запись и доступное место. Проверка может скачивать и заменять файлы; не запускайте параллельно с игрой.";
    /// <summary>Как подтвердить результат в лаунчере и избежать повторного запуска при неопределённом итоге.</summary>
    public const string Completion="Дождитесь явного итога в родном лаунчере, зафиксируйте результат и проверьте запуск игры. Запрос проверки ПО не подтверждает целостность файлов. При неизвестном результате не повторяйте операцию автоматически.";
    /// <summary>Возвращает копию списка инструкций с адресами справки поставщиков.</summary>
    public static GameRepairGuide[] Read()=>Guides.ToArray();
    /// <summary>Проверяет уникальность инструкций, наличие шагов и допустимость адресов справки.</summary>
    public static void SelfTest(){
        if(Guides.Length!=7||Guides.Select(x=>x.Key).Distinct().Count()!=7
            ||Guides.Any(x=>string.IsNullOrWhiteSpace(x.Steps)||!Uri.TryCreate(x.SourceUrl,UriKind.Absolute,out var uri)||uri.Scheme!="https"||!string.IsNullOrEmpty(uri.UserInfo))
            ||Guides.Any(x=>x.Key=="tlauncher"))
            throw new InvalidOperationException("Game repair guide catalog invalid");
    }
}
