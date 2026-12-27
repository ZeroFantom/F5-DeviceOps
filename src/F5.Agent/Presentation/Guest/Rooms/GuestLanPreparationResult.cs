namespace F5.AgentInternal;

// Closed local UI contract; never display raw package/network exception text.
internal enum GuestLanPreparationState { Ready, Offline, Disabled, SecureChannelRequired, GameNotUnique, PackageUnavailable, SessionChanged, Unknown }
internal readonly record struct GuestLanPreparationResult(GuestLanPreparationState State){
    internal bool Ready=>State==GuestLanPreparationState.Ready;
    internal string PlayerMessage=>State switch{
        GuestLanPreparationState.Ready=>"Vice Link готов.",
        GuestLanPreparationState.Offline=>"Нет связи с сервером клуба. Попробуйте позже.",
        GuestLanPreparationState.Disabled=>"Мультиплеер GTA 6 отключён в настройках клуба.",
        GuestLanPreparationState.SecureChannelRequired=>"Станция не готова к безопасной установке Vice Link. Обратитесь к администратору.",
        GuestLanPreparationState.GameNotUnique=>"Не найдена однозначная установка GTA 6. Обратитесь к администратору.",
        GuestLanPreparationState.PackageUnavailable=>"Не удалось подготовить или проверить Vice Link. Обратитесь к администратору.",
        GuestLanPreparationState.SessionChanged=>"Гостевой сеанс изменился. Войдите в профиль снова.",
        _=>"Подготовка Vice Link не подтверждена. Обратитесь к администратору."
    };
}
