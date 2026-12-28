using System.Net;

namespace F5.AgentInternal;

// Closed local UI contract; never display raw package/network exception text.
internal enum GuestLanPreparationState { Ready, Offline, Disabled, SecureChannelRequired, GameNotUnique, PackageUnavailable, SessionChanged, AuthorizationRequired, PolicyUnknown, Unknown }
internal readonly record struct GuestLanPreparationResult(GuestLanPreparationState State){
    internal bool Ready=>State==GuestLanPreparationState.Ready;
    internal static GuestLanPreparationState PolicyError(Exception error)=>error switch{
        HttpRequestException {StatusCode:HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden}=>GuestLanPreparationState.AuthorizationRequired,
        HttpRequestException {StatusCode:not null}=>GuestLanPreparationState.PolicyUnknown,
        HttpRequestException {HttpRequestError:HttpRequestError.SecureConnectionError}=>GuestLanPreparationState.SecureChannelRequired,
        HttpRequestException or OperationCanceledException=>GuestLanPreparationState.Offline,
        _=>GuestLanPreparationState.PolicyUnknown
    };
    internal static void SelfTest(){
        GuestGtaRoomLaunch.SelfTest();
        if(PolicyError(new HttpRequestException(null,null,HttpStatusCode.Unauthorized))!=GuestLanPreparationState.AuthorizationRequired||
            PolicyError(new HttpRequestException(null,null,HttpStatusCode.Forbidden))!=GuestLanPreparationState.AuthorizationRequired||
            PolicyError(new HttpRequestException(null,null,HttpStatusCode.InternalServerError))!=GuestLanPreparationState.PolicyUnknown||
            PolicyError(new System.Text.Json.JsonException())!=GuestLanPreparationState.PolicyUnknown||
            PolicyError(new HttpRequestException(HttpRequestError.SecureConnectionError))!=GuestLanPreparationState.SecureChannelRequired||
            PolicyError(new HttpRequestException())!=GuestLanPreparationState.Offline||
            PolicyError(new OperationCanceledException())!=GuestLanPreparationState.Offline)
            throw new InvalidOperationException("GTA network policy error classification");
    }

    internal string PlayerMessage=>State switch{
        GuestLanPreparationState.Ready=>"Vice Link готов.",
        GuestLanPreparationState.Offline=>"Нет связи с сервером клуба. Попробуйте позже.",
        GuestLanPreparationState.Disabled=>"Мультиплеер GTA 6 отключён в настройках клуба.",
        GuestLanPreparationState.SecureChannelRequired=>"Станция не готова к безопасной установке Vice Link. Обратитесь к администратору.",
        GuestLanPreparationState.GameNotUnique=>"Не найдена однозначная установка GTA 6. Обратитесь к администратору.",
        GuestLanPreparationState.PackageUnavailable=>"Не удалось подготовить или проверить Vice Link. Обратитесь к администратору.",
        GuestLanPreparationState.SessionChanged=>"Гостевой сеанс изменился. Войдите в профиль снова.",
        GuestLanPreparationState.AuthorizationRequired=>"Сервер отклонил авторизацию станции или профиля. Обратитесь к администратору.",
        GuestLanPreparationState.PolicyUnknown=>"Сервер не подтвердил настройку мультиплеера. Проверьте совместимость версий и обратитесь к администратору.",
        _=>"Подготовка Vice Link не подтверждена. Обратитесь к администратору."
    };
}
