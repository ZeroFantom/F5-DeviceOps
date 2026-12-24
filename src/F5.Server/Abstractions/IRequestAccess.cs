/// <summary>Права и авторство запроса без копирования токена в обработчики команд.</summary>
internal interface IRequestAccess
{
    /// <summary>Возвращает идентификатор персональной сессии, если она ещё действует.</summary>
    string? StaffActor(HttpContext ctx);

    /// <summary>Определяет автора события, включая запросы с ключом сервера.</summary>
    string AuditActor(HttpContext ctx);

    /// <summary>Проверяет право управления сотрудниками по персональной сессии.</summary>
    bool CanManageStaff(HttpContext ctx);

    /// <summary>Проверяет полномочия владельца на момент вызова.</summary>
    bool StaffOwner(HttpContext ctx);

    /// <summary>Возвращает клуб владельца для операций с эталонной сборкой игры.</summary>
    string? GameOwnerClub(HttpContext ctx);
}
