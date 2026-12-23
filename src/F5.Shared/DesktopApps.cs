namespace F5.Shared;

// The station receives only a closed command and a job ID. No URL, path, input or credentials.
public static class DesktopApps {
    public const string Discord="app-discord", Youtube="app-youtube", Stop="app-stop-media";
    public static bool Media(string? id)=>id is Discord or Youtube;
    public static bool Network(string? id)=>Media(id)||id==Stop;
    public static bool Upgrade(string? id)=>Product(id)!=null&&id!.StartsWith("app-refresh-",StringComparison.Ordinal);
    public static LauncherWorkflow.Product? Product(string? id)=>id==null?null:LauncherWorkflow.Products.FirstOrDefault(p=>
        id=="app-open-"+p.Key||id=="app-site-"+p.Key||id=="app-refresh-"+p.Key);
    // Shell handoff opens a fixed site or a verified client. Stop is handled entirely by the service.
    public static bool OpenOnly(string? id)=>Media(id)||Product(id)!=null&&!Upgrade(id);
    public static string? KnownStatus(string? value)=>value is "ready" or "shell" or "locked" or "busy" or "game" or "stale" or "paused" or "unavailable"?value:null;
    public static bool Valid(string? id)=>Network(id)||Product(id)!=null;
    public static IEnumerable<string> Kinds=>LauncherWorkflow.Products.SelectMany(p=>new[]{"app-open-"+p.Key,"app-site-"+p.Key,"app-refresh-"+p.Key})
        .Concat([Discord,Youtube,Stop]);
    public static bool Allowed(Job j)=>Valid(j.Kind)&&j.Origin=="admin-api"&&j.Color==null&&Guid.TryParseExact(j.Id,"N",out _);
    public static string Website(string key)=>key switch{
        "steam"=>"https://store.steampowered.com/about/",
        "epic"=>"https://store.epicgames.com/download",
        "riot"=>"https://support.riotgames.com/en-us/riot/client/riot-client-faq",
        "battlenet"=>"https://download.battle.net/en-us/desktop",
        "tlauncher"=>"https://tlauncher.org/en/install-on-windows.html",
        "ea-app"=>"https://www.ea.com/ea-app",
        "ubisoft"=>"https://www.ubisoft.com/en-us/ubisoft-connect",
        "gog"=>"https://www.gog.com/galaxy",
        _=>throw new InvalidDataException("Неизвестный лаунчер.")
    };
    public static string? Explain(string? code)=>code switch{
        "opened"=>"Запущен подписанный клиент. Если нужен вход, используйте официальное окно на ПК.",
        "shell-unavailable"=>"Проводник Windows не принял запрос. Проверьте рабочий стол или запустите Agent без повышения прав.",
        "site"=>"Страница издателя передана браузеру ПК.",
        "youtube"=>"Selenium подтвердил страницу YouTube. Адрес передан браузеру ПК.",
        "browser"=>"Адрес YouTube передан браузеру. Контроль страницы через Selenium недоступен.",
        "missing"=>"Установка не найдена или обнаружено несколько копий. Обновите опись и проверьте расположение.",
        "version"=>"Не удалось сравнить номер сборки клиента. Установка не запускалась.",
        "download"=>"Истекло время загрузки пакета издателя. Установка не запускалась.",
        "busy"=>"Закройте лаунчер на ПК и повторите обновление. Принудительное закрытие отключено.",
        "manual"=>"Для продолжения используйте официальный клиент или сайт на ПК. Если потребуется, войдите там. Изменение версии пока не подтверждено.",
        "unverified"=>"Не удалось подтвердить обновление. Проверьте окно установщика и обновите опись перед повтором.",
        "updated"=>"Обновление подтверждено повторной проверкой версии и издателя.",
        "declined"=>"Нет доступного сеанса обслуживания на станции.",
        "failed"=>"Не удалось открыть приложение. Проверьте установку, подпись издателя и доступность сеанса.",
        _=>null
    };
}
public sealed record AppReceipt(string Id,string Code);
