using System.Security.Cryptography;
using F5.Shared;

sealed partial class Store
{
    /// <summary>Проверяет отпечаток уже авторизованного соединения, не сохраняя исходный токен в реестре SignalR.</summary>
    internal bool AuthFingerprint(string id, string fingerprint, bool service)
    {
        lock (gate)
            return FindStation(id) is { } a && (service ? a.ServiceTokenHash : a.TokenHash) is { } hash &&
                string.Equals(hash, fingerprint, StringComparison.Ordinal);
    }

    /// <summary>Проверяет токен выбранной роли зарегистрированной станции.</summary>
    /// <param name="id">ID станции.</param>
    /// <param name="token">Предъявленный секрет; не журналировать.</param>
    /// <param name="service">Истина для токена Service, иначе Agent.</param>
    /// <returns>Соответствие хеша токена выбранной роли.</returns>
    public bool Auth(string id, string token, bool service = false)
    {
        lock (gate)
            return FindStation(id) is { } a && (service ? a.ServiceTokenHash : a.TokenHash) is { } hash && Secrets.Match(token, hash);
    }

    /// <summary>Выполняет переданный обработчик под блокировкой только после проверки токена Agent.</summary>
    /// <param name="id">ID станции.</param>
    /// <param name="token">Токен Agent.</param>
    /// <param name="action">Доверенный серверный обработчик, а не пользовательская команда.</param>
    /// <returns>Ложь при отказе авторизации; исключение обработчика передаётся вызывающему коду.</returns>
    public bool AgentWrite(string id, string token, Action action)
    {
        lock (gate)
        {
            if (!Auth(id, token))
                return false;
            action();
            return true;
        }
    }

    /// <summary>Выполняет серверный обработчик при действующем токене Service.</summary>
    /// <param name="id">ID станции.</param>
    /// <param name="token">Токен Service.</param>
    /// <param name="action">Доверенный обработчик записи.</param>
    /// <returns>Результат обработчика или HTTP 401.</returns>
    public IResult ServiceWrite(string id, string token, Func<IResult> action)
    {
        lock (gate)
        {
            return Auth(id, token, true) ? action() : Results.Unauthorized();
        }
    }
}
