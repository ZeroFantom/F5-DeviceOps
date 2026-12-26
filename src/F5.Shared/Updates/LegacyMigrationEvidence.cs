namespace F5.Shared;

/// <summary>Fresh pinned SSH preflight: boot and volume identities plus passive UWF event correlation; not measured write persistence.</summary>
public sealed record LegacyMigrationEvidence(UpdatePersistenceContext Context, UwfHistoryEvidence History, bool NoUser, DateTimeOffset ObservedAt)
{
    /// <summary>Requires clean interactive-session evidence and the first corroborated boot after a disable intent.</summary>
    public bool Valid(DateTimeOffset now) => NoUser && Context is { } c && c.Valid() && History is { State: "likely-unprotected" } h &&
        h.ObservedAt == ObservedAt && h.Valid(c, now);
}
