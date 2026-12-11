namespace F5.Shared;

/// <summary>Контракт только для чтения клубной системы. Реализация и возможности подтверждаются отдельно для каждого поставщика.</summary>
[Flags]
public enum ClubIntegrationCapabilities { None=0, Stations=1, Sessions=2, AdministrativeEvents=4 }
public enum ClubSessionState { Unknown, Free, Occupied }
public record ClubStationReference(string ExternalId,string? HostName,string? DisplayName=null);
public record ClubSessionObservation(string ExternalStationId,string? ExternalSessionId,ClubSessionState State,DateTimeOffset ObservedAt,DateTimeOffset? StartedAt=null);
public record ClubAdministrativeEvent(string ExternalEventId,string ExternalStationId,DateTimeOffset At,string Kind,string? ExternalActorId=null);
/// <summary>Ограниченная страница наблюдений; сбой провайдера не равен пустому успешному результату.</summary>
public record ClubIntegrationPage<T>(IReadOnlyList<T> Items,string? NextCursor,DateTimeOffset ObservedAt);
public interface IClubIntegration {
    string ProviderKey { get; }
    ClubIntegrationCapabilities Capabilities { get; }
    Task<ClubIntegrationPage<ClubStationReference>> ReadStationsAsync(string? cursor,CancellationToken ct);
    Task<ClubIntegrationPage<ClubSessionObservation>> ReadSessionsAsync(string? cursor,CancellationToken ct);
    Task<ClubIntegrationPage<ClubAdministrativeEvent>> ReadAdministrativeEventsAsync(string? cursor,CancellationToken ct);
}
