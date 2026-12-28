using F5.Shared;
using System.Net.Http.Json;
using System.Text.Json;

record ServiceSettings(string Server,string Id,string Token,bool AllowInsecureLab = false,bool IncludeProcessNames = false,string? TlsPin=null);

/// <summary>Настройки регистрации и HTTP-транспорт службы.</summary>
/// <remarks>Использует только исходный адрес регистрации, токен Service и переданный клиент без перенаправлений.</remarks>
internal static class ServiceTransport
{
    /// <summary>Читает и проверяет настройки до запуска IPC и фоновых задач.</summary>
    /// <param name="path">Путь к защищённому файлу регистрации службы.</param>
    /// <returns>Проверенные настройки и URI сервера.</returns>
    /// <exception cref="InvalidDataException">Настройки отсутствуют в JSON либо нарушают контракт.</exception>
    /// <exception cref="JsonException">Повреждённый JSON.</exception>
    /// <exception cref="IOException">Ошибка чтения файла.</exception>
    internal static (ServiceSettings Settings,Uri Origin) Load(string path)
    {
        var cfg=JsonSerializer.Deserialize<ServiceSettings>(File.ReadAllText(path),new JsonSerializerOptions{PropertyNameCaseInsensitive=true})
            ??throw new InvalidDataException("Invalid settings");
        return (cfg,Validate(cfg));
    }

    /// <summary>Разрешает HTTPS или явно разрешённый HTTP на loopback для лаборатории.</summary>
    /// <param name="cfg">Настройки регистрации.</param>
    /// <returns>Допустимый абсолютный URI без пользовательских данных, пути, query или fragment.</returns>
    /// <exception cref="InvalidDataException">Недопустимый адрес, идентификатор или токен.</exception>
    internal static Uri Validate(ServiceSettings cfg)
    {
        if(!Uri.TryCreate(cfg.Server,UriKind.Absolute,out var u)||u.Scheme is not ("http" or "https")||
            (u.Scheme!="https"&&!(u.IsLoopback&&cfg.AllowInsecureLab))||u.AbsolutePath!="/"||u.UserInfo.Length!=0||
            u.Query.Length!=0||u.Fragment.Length!=0||!Guid.TryParseExact(cfg.Id,"N",out _)||
            cfg.Token is not {Length:64}||!cfg.Token.All(Uri.IsHexDigit)||!LocalTls.ValidPin(cfg.TlsPin)||cfg.TlsPin!=null&&u.Scheme!="https")
            throw new InvalidDataException("Invalid service settings");
        return u;
    }

    /// <summary>Отправляет запрос службы по зарегистрированному адресу, не повторяя его автоматически.</summary>
    /// <param name="http">Клиент службы с отключёнными перенаправлениями.</param>
    /// <param name="u">Проверенный URI регистрации.</param>
    /// <param name="cfg">Настройки с токеном Service.</param>
    /// <param name="path">Доверенный относительный маршрут, определённый вызывающим кодом.</param>
    /// <param name="body">Тело JSON.</param>
    /// <param name="ct">Токен остановки или отмены.</param>
    /// <param name="console">Привязка физической консоли только для heartbeat службы.</param>
    /// <returns>Ответ сервера; вызывающий код освобождает его и проверяет статус.</returns>
    /// <exception cref="HttpRequestException">Ошибка передачи HTTP.</exception>
    /// <exception cref="OperationCanceledException">Отмена или таймаут передачи.</exception>
    internal static async Task<HttpResponseMessage> Post(HttpClient http,Uri u,ServiceSettings cfg,string path,object body,CancellationToken ct,string? console=null)
    {
        using var req=new HttpRequestMessage(HttpMethod.Post,$"{u.GetLeftPart(UriPartial.Authority)}/api/v1/service/{cfg.Id}/{path}");
        req.Headers.Authorization=new("Bearer",cfg.Token);
        if(path=="heartbeat"&&console!=null)req.Headers.Add(GuestConnection.ConsoleHeader,console);
        req.Content=JsonContent.Create(body);
        return await http.SendAsync(req,ct);
    }

    /// <summary>Проверяет допустимые настройки и отрицательные случаи без сетевых обращений.</summary>
    internal static void SelfTest()
    {
        var cfg=new ServiceSettings("https://server.example/",Guid.NewGuid().ToString("N"),new string('A',64));
        if(Validate(cfg).Scheme!="https"||!Validate(cfg with{Server="http://127.0.0.1:8080/",AllowInsecureLab=true}).IsLoopback)
            throw new InvalidOperationException("Valid service origin rejected");
        foreach(var bad in new[]{cfg with{Server="http://server.example/",AllowInsecureLab=true},
            cfg with{Server="http://127.0.0.1/"},cfg with{Server="https://server.example/api"},
            cfg with{Server="https://server.example/?a=b"},cfg with{Server="https://user@server.example/"},
            cfg with{Id="invalid"},cfg with{Token="bad"},cfg with{Token=null!}})
        {
            try{Validate(bad);throw new InvalidOperationException("Invalid service registration accepted");}
            catch(InvalidDataException){}
        }
    }
}
