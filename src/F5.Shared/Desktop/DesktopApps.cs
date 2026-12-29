using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
namespace F5.Shared;

// The station receives only a closed command and a job ID. No URL, path, input or credentials.
/// <summary>Каталог разрешённых действий с клиентами игр, медиасервисами и лаунчером VODKA.</summary>
public static class DesktopApps {
    /// <summary>Команды открытия Discord и YouTube и остановки обслуживающего их сетевого профиля.</summary>
    public const string Discord=CommandId.AppDiscord, Youtube=CommandId.AppYoutube, Stop=CommandId.AppStopMedia;
    /// <summary>Команды открытия лаунчера, обычного и расширенного запуска GTA 6.</summary>
    public const string Vodka=CommandId.AppOpenVodka, Gta6=CommandId.AppOpenGta6, Gta6Plus=CommandId.AppOpenGta6Plus;
    /// <summary>Распознаёт обе команды запуска самой игры GTA 6.</summary>
    public static bool IsGta(string? id)=>id is Gta6 or Gta6Plus;
    /// <summary>Определяет команды VODKA и GTA 6, требующие локальной установки.</summary>
    public static bool LocalGame(string? id)=>id==Vodka||IsGta(id);
    /// <summary>Распознаёт открытие Discord или YouTube.</summary>
    public static bool Media(string? id)=>id is Discord or Youtube;
    /// <summary>Определяет действия с медиасервисами и остановку их сетевого профиля.</summary>
    public static bool Network(string? id)=>Media(id)||id==Stop;
    /// <summary>Проверяет, что команда запрашивает обновление известного игрового клиента.</summary>
    public static bool Upgrade(string? id)=>Product(id)!=null&&id!.StartsWith("app-refresh-",StringComparison.Ordinal);
    /// <summary>Находит продукт по команде открытия клиента, его сайта или обновления.</summary>
    public static LauncherWorkflow.Product? Product(string? id)=>TLauncherMaintenance.Kinds.Contains(id)?LauncherWorkflow.Find("tlauncher"):id==null?null:LauncherWorkflow.Products.FirstOrDefault(p=>
        id=="app-open-"+p.Key||id=="app-site-"+p.Key||id=="app-refresh-"+p.Key);
    // Shell handoff opens a fixed site or a verified client. Stop is handled entirely by the service.
    /// <summary>Проверяет возможность передать открытие сайта или клиента оболочке Windows.</summary>
    public static bool OpenOnly(string? id)=>ManagedApplications.Open(id)!=null||Media(id)||Product(id)!=null&&!Upgrade(id);
    /// <summary>Возвращает известное состояние сеанса станции и отбрасывает неизвестные значения.</summary>
    public static string? KnownStatus(string? value)=>value is "ready" or "shell" or "locked" or "busy" or "game" or "stale" or "paused" or "unavailable"?value:null;
    /// <summary>Проверяет принадлежность идентификатора каталогу команд приложений.</summary>
    public static bool Valid(string? id)=>id is RobloxLaunch.Command or LangameLaunch.Command||StationAppChecks.Includes(id)||LocalGame(id)||Network(id)||Product(id)!=null||ManagedApplications.Open(id)!=null;
    /// <summary>Перечисляет идентификаторы действий для всех поддерживаемых клиентов и медиасервисов.</summary>
    public static IEnumerable<string> Kinds=>LauncherWorkflow.Products.SelectMany(p=>new[]{"app-open-"+p.Key,"app-site-"+p.Key,"app-refresh-"+p.Key})
        .Concat([Discord,Youtube,Stop,Vodka,Gta6,Gta6Plus,LangameLaunch.Command,RobloxLaunch.Command]).Concat(TLauncherMaintenance.Kinds).Concat(ManagedApplications.OpenKinds).Concat(StationAppChecks.Kinds);
    /// <summary>Проверяет источник задания, его идентификатор, вид команды и отсутствие постороннего параметра.</summary>
    public static bool Allowed(Job j)=>Valid(j.Kind)&&j.Origin==F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin&&j.Color==null&&Guid.TryParseExact(j.Id,"N",out _);
    /// <summary>Возвращает фиксированный адрес страницы издателя для выбранного продукта.</summary>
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
    /// <summary>Сопоставляет коду результата пояснение для оператора.</summary>
    public static string? Explain(string? code)=>code switch{
        "starter-access-denied"=>@"TLauncher · Windows отказала гостю в доступе к .tlauncher\starter. Проверьте права на папку в обычном сеансе пользователя.",
        "starter-missing"=>@"TLauncher · нет папки .tlauncher\starter. Завершите первичную настройку клиента в профиле гостя и повторите запуск.",
        "starter-unconfirmed"=>@"TLauncher · доступ к .tlauncher\starter не подтверждён. Проверьте перенаправление папок и запустите агент без повышения прав.",
        "tl-invalid"=>"TLauncher · не подтверждены подпись TLauncher Inc., имя файла или версия EXE. Проверьте копию на ПК.",
        "tl-network"=>"TLauncher · не удалось получить проверенный EXE с сайта издателя. Проверьте HTTPS и повторите команду.",
        "tl-storage"=>"TLauncher · не удалось безопасно заменить EXE. Закройте игру и проверьте доступ обычного пользователя к папке.",
        "tl-downgrade"=>"TLauncher · на ПК более новая версия EXE. Откат отключён.",
        "tl-unknown"=>"TLauncher · файл не совпадает с проверенной сборкой той же версии. Используйте «Восстановить пускатель» после проверки.",
        "tlauncher-ambiguous"=>"TLauncher · найдено несколько установок. Проверьте расположение клиента в профиле гостя и обновите опись.",
        "game-untrusted"=>"Старый агент требует игровое разрешение. Обновите Agent и Service до актуальной версии.",
        "game-mismatch"=>"Не удалось проверить игровые файлы или их набор изменился во время подготовки. Проверьте расположение файлов и DLL, затем повторите запуск.",
        "lan-timeout"=>"Vice Link · сервер не ответил вовремя. Повторите запуск или отключите LAN для одиночной игры.",
        "lan-download"=>"Vice Link · ошибка HTTPS при загрузке с git.gtahub.st. Проверьте доступ со станции.",
        "lan-access"=>"Vice Link · нет доступа к папке %LOCALAPPDATA%\\F5-DeviceOps. Проверьте права пользователя.",
        "lan-integrity"=>"Vice Link · неверная сумма пакета, состав файлов или путь установки. Запуск остановлен.",
        "lan-storage"=>"Vice Link · ошибка записи или замены файлов. Закройте игру и проверьте свободное место.",
        "game-lan"=>"Не удалось подготовить Vice Link. Проверьте HTTPS, доступ к релизу и права записи в локальную папку Vice Link. При изменении файлов мода запуск остановлен.",
        "game-account"=>"GTA 6 · Расширенный запуск отменён. Вход в гостевой аккаунт не завершён или сеанс недоступен.",
        "game-setup"=>"GTA 6 · Для личного прогресса нужен защищённый канал HTTPS между агентом и сервером. Проверьте подключение станции.",
        "plus-first"=>"GTA 6 · Расширенный запуск · Первый запуск сборки. Настройки проверены, игровое окно подтверждено.",
        "plus-repeat"=>"GTA 6 · Расширенный запуск · Повторный запуск. Настройки проверены, игровое окно подтверждено.",
        "game-profile"=>"VODKA · не удалось безопасно применить профиль. Проверьте launcher-config.json, путь к данным и права записи в settings.ini.",
        "game-saves"=>"GTA 6 · не удалось подготовить сохранения. Проверьте клубный архив, хранилище, гостевой сеанс и доступ к папке игры.",
        "vodka-version"=>"Клиент открыт. Версию VODKA подтвердить не удалось. Проверьте обновления в окне лаунчера.",
        "vodka-update"=>"Доступна новая версия VODKA. Завершите обновление в лаунчере и проверьте изменённую сборку.",
        "vodka-updating"=>"Запрошено обновление в VODKA. Дождитесь завершения, затем повторите запуск.",
        "vodka-components"=>"VODKA · проверьте установку компонентов NVIDIA в разделе «Система → Компоненты». После изменения DLL заново подтвердите сборку.",
        "game-exited"=>"Процесс завершился при запуске. Проверьте приложение на ПК.",
        "game-active"=>"Обнаружен процесс VODKA. Если игра закрыта, выйдите из лаунчера, в том числе в трее.",
        "game-first"=>"GTA 6 · первый запуск этой сборки через F5. Агент подтвердил игровое окно VODKA. Вход в меню не проверен.",
        "game-repeat"=>"GTA 6 · повторный запуск через F5. Агент подтвердил игровое окно VODKA. Вход в меню не проверен.",
        "game-no-record"=>"GTA 6 · агент подтвердил игровое окно VODKA, но не смог сохранить отметку запуска. Вход в меню не проверен.",
        "game-window-unconfirmed"=>"GTA 6 · агент не подтвердил игровое окно VODKA. Процесс может продолжать работу. Запуск не засчитан. Проверьте ПК и не повторяйте команду до завершения процесса.",
        "cache-failed"=>"VODKA · подготовка кэша не подтверждена. Игра не запущена. Проверьте свободное место и журнал на ПК.",
        "cache-busy"=>"VODKA · прогрев шейдеров или его фоновые процессы ещё не завершились. Дождитесь выхода и повторите запуск.",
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
    /// <summary>Преобразует причину прерывания игрового запуска в сообщение для пользователя.</summary>
    public static string? GameInterruption(string? reason)=>reason switch{
        "slots-preparing"=>"GTA 6 · готовим сохранения. Дождитесь окончания подготовки.",
        "game-window"=>"Окно GTA 6 уже открыто. Переключитесь в игру через Alt+Tab.",
        "game-process"=>"Игра ещё работает в фоне. Дождитесь выхода из GTA 6 и повторите запуск.",
        "game-related"=>"Связанные процессы ещё работают. После выхода из игры закройте VODKA, в том числе в трее.",
        "exit-unknown"=>"Выход из GTA 6 не подтверждён. Проверьте окна игры и VODKA. Если они закрыты, позовите администратора.",
        "exit-check"=>"Проверяем завершение GTA 6. Повторите запуск через несколько секунд.",
        "slots-restoring"=>"Восстанавливаем клубное сохранение GTA 6. Дождитесь завершения и повторите запуск.",
        "slots-decision"=>"В окне F5 выберите, сохранять ли прогресс GTA 6. После этого повторите запуск.",
        "slots-sending"=>"Отправляем сохранение GTA 6. Дождитесь ответа сервера и повторите запуск.",
        "slots-review"=>"Не удалось безопасно восстановить сохранения GTA 6. Нужна проверка администратором.",
        "desktop"=>"GTA 6 · рабочий стол Windows стал недоступен. Проверьте блокировку экрана и сеанс пользователя.",
        "session"=>"GTA 6 · агент потерял связь со службой или сервером. Проверьте подключение станции.",
        "job"=>"GTA 6 · активное задание изменилось, отменено или больше не подтверждено службой.",
        "occupied"=>"GTA 6 · рабочий стол занят другой операцией или игрой.",
        "ui-timeout"=>"GTA 6 · интерфейс агента не ответил на проверку сеанса за 5 секунд. Проверьте нагрузку на ПК.",
        _=>null
    };
}
// Keep Code=declined so an older service can still finish the request.
/// <summary>Ответ агента о выполнении команды приложения с возможной причиной прерывания игры.</summary>
public sealed record AppReceipt(string Id,string Code,string? GameIssue=null);
