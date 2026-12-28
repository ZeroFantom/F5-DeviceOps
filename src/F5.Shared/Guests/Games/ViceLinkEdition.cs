namespace F5.Shared;

/// <summary>Возможности комплекта Vice Link задаются только при сборке пакета F5.</summary>
public static class ViceLinkEdition
{
    /// <summary>Оригинальный клиент Vice Link.</summary>
    public const string StandardVersion = "0.25.1";
    /// <summary>Клиент с локализованным меню F5.</summary>
    public const string LocalizedVersion = "0.25.1-F5-ru.1";

    /// <summary>Есть ли в этой редакции проверенный клиент с русским меню.</summary>
    public static bool Russian =>
#if F5_LOCALIZED_VICELINK
        true;
#else
        false;
#endif
}
