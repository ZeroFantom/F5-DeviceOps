namespace F5.Shared;

/// <summary>Единственная проверенная игра в каталоге LANGAME и закрытый набор результатов её запуска.</summary>
public static class LangameLaunch
{
    /// <summary>Команда не принимает идентификатор аккаунта, поисковый запрос или путь к приложению.</summary>
    public const string Command = DeviceOpsDefaults.Commands.AppLangameCs2;
    /// <summary>Точная подпись игры в витрине. Другие издания и совпадения по подстроке не подходят.</summary>
    public const string Title = "Counter-Strike 2";
    /// <summary>Отдельно подтверждаем окно. Возврат лицензии и загрузку меню F5 не наблюдает.</summary>
    public const string Window = "langame-cs2-window";

    /// <summary>Принимает только ответ на команду LANGAME. Служба не получает текст из окон.</summary>
    public static string? Explain(string? kind, string? code) => kind != Command ? null : code switch
    {
        Window => "LANGAME · агент подтвердил LGSPlay, Steam и активное окно Counter-Strike 2. Проверьте меню игры и возврат аккаунта в LANGAME.",
        "langame-shell" => "LANGAME · откройте оболочку клуба на переднем плане. Подтвердить её процесс или окно не удалось.",
        "langame-busy" => "LANGAME · CS2 уже работает в этом сеансе. Повторный запуск отменён.",
        "langame-search" => "LANGAME · не найдено единственное пустое поле поиска. Проверьте вкладку «Выбрать игру». Чужой запрос не изменён.",
        "langame-selection" => "LANGAME · нет единственной доступной строки Counter-Strike 2 или каталог изменился. Игра не запускалась.",
        "langame-unconfirmed" => "LANGAME · запрос мог быть принят. Запуск не подтверждён. Проверьте выдачу и вход на ПК перед новой командой. Автоповтора нет.",
        _ => null
    };
}
