namespace F5.Shared;

/// <summary>Возможности комплекта Vice Link задаются только при сборке пакета F5.</summary>
public static class ViceLinkEdition
{
    /// <summary>Есть ли в этой редакции проверенный клиент с русским меню.</summary>
    public static bool Russian =>
#if F5_LOCALIZED_VICELINK
        true;
#else
        false;
#endif
}
