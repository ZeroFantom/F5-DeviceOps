namespace F5.Shared;

/// <summary>Объявление для станции со сроком доставки и необязательной длительностью показа.</summary>
public sealed record GuestNotice(string Id,string Kind,string Text,DateTimeOffset Expires,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int? DurationSeconds=null);
/// <summary>Снимок разрешений и параметров гостевого интерфейса, получаемый агентом при опросе сервера.</summary>
public sealed record GuestState(bool Enabled,GuestNotice[] Notices,bool NetworkTools=false, AiResourceProfile? AiProfile=null,bool AiAutoDownload=false,bool UiAutomation=false,bool DisplayChanges=false,bool PeripheralChanges=false,bool WindowExploration=false,GuestStationTariff? Tariff=null,bool PoolEnabled=false,bool PoolHost=false,bool MinecraftHost=false,bool DesktopWidget=true,bool? AccountsEnabled=null);
/// <summary>Идентификатор одной локальной попытки прогрева игры, без игровых или административных команд.</summary>
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record GuestWarmupRequest(string Attempt,bool Advanced=false);
/// <summary>Только текущая гостевая политика и наличие конфликтующей операции; без очередей заданий или выдачи сеанса.</summary>
public sealed record GuestWarmupStatus(GuestState? Guest,bool? Conflict);
/// <summary>Ограничения временного обновления политики во время локального прогрева игры.</summary>
public static class GuestWarmupPolicy {
    /// <summary>Общий лимит попытки не превышает существующий часовой бюджет прогрева шейдеров.</summary>
    public static readonly TimeSpan Budget=TimeSpan.FromMinutes(60);
    /// <summary>Политика действительна только при непрерывном подтверждённом обмене в пределах исходных 30 секунд.</summary>
    public static bool Fresh(DateTimeOffset at,DateTimeOffset now)=>at!=default&&at<=now&&now-at<DeviceOpsDefaults.Agent.Timing.GuestPolicyLifetime;
    /// <summary>Не возобновляет уже истёкшее разрешение и не применяет запоздалый либо старый ответ.</summary>
    public static bool CanRenew(DateTimeOffset previous,DateTimeOffset requestStart,DateTimeOffset now)=>Fresh(previous,now)&&Fresh(requestStart,now)&&requestStart>=previous;
    /// <summary>Не допускает продления одной попытки за фиксированную границу или время из будущего.</summary>
    public static bool WithinBudget(DateTimeOffset start,DateTimeOffset now)=>start!=default&&start<=now&&now-start<Budget;
}
/// <summary>Подтверждение обработки объявления по его идентификатору.</summary>
public sealed record GuestNoticeAck(string Id,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Status=null);
/// <summary>Запрос гостя на вызов администратора по выбранной категории.</summary>
public sealed record GuestTicketRequest(string Category,bool Confirmed);
/// <summary>Статус обращения гостя со временем создания и последнего изменения.</summary>
public sealed record GuestTicketState(string Id,string Category,string Status,DateTimeOffset Created,DateTimeOffset Updated);
/// <summary>Категории вызова администратора, общие для гостевого виджета и сервера.</summary>
public static class GuestTicketCategories {
    /// <summary>Проверяет ключ категории до создания обращения.</summary>
    public static bool Valid(string? key)=>key is "general" or "audio" or "peripheral" or "game" or "network";
    /// <summary>Возвращает подпись категории или общее название обращения за помощью.</summary>
    public static string Label(string? key)=>key switch{"audio"=>"Звук / микрофон","peripheral"=>"Периферия","game"=>"Игра / приложение","network"=>"Сеть",_=>"Помощь администратора"};
}
/// <summary>Текст одного справочного источника с адресом и временем загрузки.</summary>
public sealed record GuestSource(string Url,string Text,DateTimeOffset Fetched);
/// <summary>Снимок источников для локальной базы знаний гостевого помощника.</summary>
public sealed record GuestKnowledge(GuestSource[] Sources);
/// <summary>Перечень разрешённых адресов для получения правил клуба и справки гостя.</summary>
public static class GuestSources {
    /// <summary>Страница правил клуба.</summary>
    public const string Rules="https://f5center.com/rules";
    /// <summary>Страница справки по профилю гостя LANGAME.</summary>
    public const string Langame="https://wiki.langame.ru/books/langame-software/page/profil-lk-gostia";
    /// <summary>Сверяет полный URL с разрешёнными адресами справочных материалов.</summary>
    public static bool Known(string url)=>url is Rules or Langame;
}

/// <summary>Настройки локальной модели и лимиты токенов для контекста, запроса и ответа.</summary>
public sealed record AiResourceProfile(string Key,string Model,int Context,int Input,int Output);
/// <summary>Каталог поддерживаемых моделей и бюджетов токенов для разных ресурсов станции.</summary>
public static class AiResourceProfiles {
    /// <summary>Экономный профиль с минимальным контекстом и короткими ответами.</summary>
    public static readonly AiResourceProfile Economy=new("economy","qwen2.5-1.5b-instruct",2048,1792,128);
    /// <summary>Стандартный профиль с расширенным контекстом для модели 1,5B.</summary>
    public static readonly AiResourceProfile Standard=new("standard","qwen2.5-1.5b-instruct",4096,3584,384);
    /// <summary>Сбалансированный профиль для модели 3B.</summary>
    public static readonly AiResourceProfile Balanced=new("balanced","qwen2.5-3b-instruct",6144,5504,512);
    /// <summary>Расширенный профиль для модели 7B с наибольшим лимитом контекста.</summary>
    public static readonly AiResourceProfile Enhanced=new("enhanced","qwen2.5-7b-instruct",8192,7296,768);
    /// <summary>Ищет настройки по ключу профиля. Возвращает null для неизвестного ключа.</summary>
    public static AiResourceProfile? Find(string? key)=>key switch{"economy"=>Economy,"standard"=>Standard,"balanced"=>Balanced,"enhanced"=>Enhanced,_=>null};
    /// <summary>Проверяет соответствие всех параметров переданного профиля каталогу.</summary>
    public static bool Valid(AiResourceProfile? profile)=>profile!=null&&Find(profile.Key)==profile;
}
/// <summary>Изменения выбора профиля, автоматической адаптации и загрузки модели на станции.</summary>
public sealed record AiTuningRequest(bool Confirm,string? Expected=null,bool? Automatic=null,bool? AutoDownload=null,string? Profile=null);

// Aggregate inference metrics only. Never include conversation, prompt, answer or local file paths.
/// <summary>Обезличенные показатели одного ответа модели без текста диалога и путей к файлам.</summary>
public sealed record AiInference(DateTimeOffset At,string Profile,int? PromptTokens,int? CompletionTokens,int DurationMs);
/// <summary>Состояние локального ИИ с диагностикой подготовки модели и необязательной серией замеров.</summary>
public sealed record AiRuntime(DateTimeOffset At,string State,string? Profile=null,AiInference? Last=null,AiInference[]? Recent=null,AiPreparation? Preparation=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? ProbeIssue=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? SetupStage=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    AiModelProgress? Progress=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    bool? Prepared=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    bool? Paused=null);
/// <summary>Текущий этап локальной модели, его начало и только измеренные байты известного файла; без путей и запросов.</summary>
public sealed record AiModelProgress(string Phase,DateTimeOffset StartedAt,long? BytesReceived=null,long? TotalBytes=null);
/// <summary>Отметка о стадии подготовки модели для конкретного профиля.</summary>
public sealed record AiPreparation(DateTimeOffset At,string Profile,string State);
/// <summary>Правила приёма отчётов ИИ и отбора замеров для сравнения производительности.</summary>
public static class AiRuntimePolicy {
    /// <summary>Проверяет ключ рабочего профиля с учётом временного игрового режима.</summary>
    public static bool Profile(string? p)=>p is "gaming" or "economy" or "standard" or "balanced" or "enhanced";
    /// <summary>Проверяет согласованность состояний, времени и замеров. Отсутствие отчёта допустимо.</summary>
    public static bool Valid(AiRuntime? r,DateTimeOffset now){
        if(r==null)return true;
        if(r.At==default||r.At>now.AddMinutes(2)||r.State is not ("disabled" or "unloaded" or "loaded" or "busy" or "unknown"))return false;
        if(r.SetupStage is not (null or "installing" or "starting" or "checking" or "model" or "storage" or
            "permissions" or "invalid-package" or "download-failed" or "setup-failed" or "model-failed"))return false;
        if(r.Progress is {} progress&&(r.State!="busy"||r.Paused==true||!ValidProgress(progress,r.At)))return false;
        if(r.Paused==true&&r.State=="disabled"||r.Prepared!=null&&r.State!="unloaded")return false;
        if(r.ProbeIssue!=null&&(r.State!="unknown"||r.ProbeIssue is not ("cli-missing" or "profile-unknown" or "timeout" or "invalid-response" or "probe-failed")))return false;
        if(r.State=="loaded"?!Profile(r.Profile):r.Profile!=null)return false;
        if(r.Preparation is {} p&&(p.At==default||p.At>r.At||p.Profile is not ("balanced" or "enhanced")||p.State is not ("checking" or "ready" or "downloading" or "waiting-slot" or "cache-transfer" or "cache-failed" or "blocked" or "failed" or "cancelled")))return false;
        return (r.Last==null||ValidInference(r.Last,r.At))&&(r.Recent==null||r.Recent.Length<=16&&r.Recent.All(x=>x!=null&&ValidInference(x,r.At))&&r.Recent.Select(x=>x.At).Distinct().Count()==r.Recent.Length);
    }
    /// <summary>Принимает только активные известные этапы, достоверный интервал и согласованную пару байтов одного файла.</summary>
    public static bool ValidProgress(AiModelProgress progress,DateTimeOffset at){
        if(progress.StartedAt==default||progress.StartedAt>at||at-progress.StartedAt>TimeSpan.FromHours(2)||
            progress.Phase is not ("checking" or "runtime-download" or "verifying" or "extracting" or "bootstrap" or "starting" or "model-download" or "model-check" or "loading" or "inference" or "extra-model-download" or "cache-transfer"))return false;
        return progress.BytesReceived==null&&progress.TotalBytes==null||progress.Phase=="runtime-download"&&
            progress.BytesReceived is >=0&&progress.TotalBytes is >0 and <=16L*1024*1024*1024&&progress.BytesReceived<=progress.TotalBytes;
    }
    /// <summary>Проверяет длительность, профиль и число токенов относительно времени отчёта.</summary>
    static bool ValidInference(AiInference x,DateTimeOffset at)=>x.At!=default&&x.At<=at&&Profile(x.Profile)&&x.DurationMs is >=1 and <=180000
            &&(x.PromptTokens==null||x.PromptTokens is >=0 and <=32768)
            &&(x.CompletionTokens==null||x.CompletionTokens is >=0 and <=8192);
    /// <summary>Проверяет валидность отчёта и актуальность сведений с допуском на расхождение часов.</summary>
    public static bool Fresh(AiRuntime r,DateTimeOffset now)=>r.At<=now.AddMinutes(1)&&now-r.At<=TimeSpan.FromSeconds(90)&&Valid(r,now);
    /// <summary>Отбирает замеры за прошедшие сутки и исключает события из будущего.</summary>
    public static bool Collectible(AiInference x,DateTimeOffset now)=>x.At<=now&&now-x.At<=TimeSpan.FromHours(24);
    /// <summary>Допускает к сравнению ответы от 32 токенов с известным размером запроса.</summary>
    public static bool Comparable(AiInference x)=>x.CompletionTokens is >=32&&x.PromptTokens is >=0;
    /// <summary>Вычисляет число сгенерированных токенов в секунду для проверенного замера.</summary>
    public static double Rate(AiInference x)=>1000.0*(x.CompletionTokens??0)/x.DurationMs;
    /// <summary>Возвращает копию отчёта без пакета недавних замеров, сохраняя последний результат.</summary>
    public static AiRuntime WithoutBatch(AiRuntime r)=>r with{Recent=null};
}

/// <summary>Запрос места в очереди загрузки модели для указанного профиля.</summary>
public sealed record AiDownloadClaim(string Profile);
/// <summary>Временное разрешение на загрузку модели с указанием возможности использовать кэш.</summary>
public sealed record AiDownloadGrant(string Id,DateTimeOffset Expires,bool? UseCache=null);
/// <summary>Идентификатор освобождаемого разрешения на загрузку модели.</summary>
public sealed record AiDownloadFinish(string Id);

// Pinned upstream GGUF identity shared by server and client. Never trust a response header alone.
/// <summary>Имя части модели и ожидаемый отпечаток SHA-256 для проверки содержимого кэша.</summary>
public sealed record ModelCachePart(string Name,string Sha256);
/// <summary>Фиксированный состав модели GGUF и правила возобновления передачи её файлов.</summary>
public static class AiModelFiles {
    /// <summary>Верхняя граница размера одной части модели в байтах.</summary>
    public const long MaxPart=5L*1024*1024*1024;
    /// <summary>Ограничение размера файла лицензии в байтах и его индекс при передаче.</summary>
    public const int MaxLicense=65536,LicenseIndex=2;
    /// <summary>Проверяет размер лицензии и наличие ключевых фрагментов текста Apache License 2.0.</summary>
    public static bool LicenseValid(byte[] bytes){if(bytes.Length<=0||bytes.Length>MaxLicense)return false;var s=System.Text.Encoding.UTF8.GetString(bytes);return s.Contains("Apache License",StringComparison.Ordinal)&&s.Contains("Version 2.0, January 2004",StringComparison.Ordinal)&&s.Contains("END OF TERMS AND CONDITIONS",StringComparison.Ordinal);}
    /// <summary>Разбирает открытый диапазон HTTP вида bytes=N- и проверяет смещение внутри файла.</summary>
    public static bool TryOffset(string value,long length,out long offset){offset=0;return value.StartsWith("bytes=",StringComparison.Ordinal)&&value.EndsWith("-")&&long.TryParse(value.AsSpan(6,value.Length-7),System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out offset)&&offset>=0&&offset<length;}
    /// <summary>Издатель и имя репозитория разрешённой модели.</summary>
    public const string Publisher="Qwen", Repository="Qwen2.5-7B-Instruct-GGUF";
    /// <summary>Ожидаемые имена и отпечатки двух частей модели в порядке передачи.</summary>
    public static readonly ModelCachePart[] Parts=[
        new("qwen2.5-7b-instruct-q4_k_m-00001-of-00002.gguf","dfce12e3862a5283ccfb88221b48480e58745165de856439950d0f22590580db"),
        new("qwen2.5-7b-instruct-q4_k_m-00002-of-00002.gguf","539cf93f78e887edea1c04e2d7d8cdaca9d01dae9c9025bcb8accbe29df3d72a")
    ];
}

/// <summary>Привязка станции к клубу, группе и тарифной зоне с номером редакции.</summary>
public sealed record GuestStationTariff(string Club,string? Group,string? Zone,long Revision);
/// <summary>Названия тарифных зон и расчёт стоимости игрового времени по расписанию клуба.</summary>
public static class GuestTariffZones {
    /// <summary>Проверяет, что ключ соответствует одной из четырёх тарифных зон.</summary>
    public static bool Valid(string? z)=>z is "standard" or "premium" or "vip" or "elite";
    /// <summary>Отображает тарифную зону или сообщает, что она не назначена.</summary>
    public static string Label(string? z)=>z switch{"standard"=>"Standard","premium"=>"Premium","vip"=>"VIP","elite"=>"Elite",_=>"Не назначен"};
    // Moscow clubs use UTC+03 year-round. Published tariff periods are Mon 09:00 to Fri 21:00.
    /// <summary>Определяет период тарифа по московскому времени. Будний тариф действует с понедельника 09:00 до пятницы 21:00.</summary>
    public static string Period(DateTimeOffset utc){var t=utc.ToOffset(TimeSpan.FromHours(3));return t.DayOfWeek switch{DayOfWeek.Saturday or DayOfWeek.Sunday=>"weekend",DayOfWeek.Monday when t.TimeOfDay<TimeSpan.FromHours(9)=>"weekend",DayOfWeek.Friday when t.TimeOfDay>=TimeSpan.FromHours(21)=>"weekend",_=>"weekday"};}
    /// <summary>Учитывает смену ставки внутри сеанса и округляет общую стоимость до копеек.</summary>
    public static decimal HourlyCost(DateTimeOffset start,int minutes,decimal weekday,decimal weekend){if(minutes is <1 or >1440||weekday<0||weekend<0)throw new ArgumentOutOfRangeException();decimal total=0;var cursor=start;var end=start.AddMinutes(minutes);while(cursor<end){var local=cursor.ToOffset(TimeSpan.FromHours(3));var nextMinute=cursor.AddTicks(TimeSpan.TicksPerMinute-local.Ticks%TimeSpan.TicksPerMinute);var next=nextMinute<end?nextMinute:end;total+=(Period(cursor)=="weekday"?weekday:weekend)*(next-cursor).Ticks/TimeSpan.TicksPerHour;cursor=next;}return decimal.Round(total,2,MidpointRounding.AwayFromZero);}
    /// <summary>Проверяет переходы между тарифами и расчёт для начала сеанса посреди минуты.</summary>
    public static void SelfTest(){var friday=new DateTimeOffset(2026,12,11,20,30,0,TimeSpan.FromHours(3));if(Period(friday)!="weekday"||Period(friday.AddMinutes(30))!="weekend"||HourlyCost(friday,60,160,200)!=180||HourlyCost(friday.AddSeconds(30),60,160,200)!=180.33m||Period(new DateTimeOffset(2026,12,14,9,0,0,TimeSpan.FromHours(3)))!="weekday")throw new InvalidOperationException("Tariff period contract failed");}
}
