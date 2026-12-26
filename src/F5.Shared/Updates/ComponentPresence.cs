namespace F5.Shared;

/// <summary>Conservative, read-only local component observations. No PID, command line, path, session or user identifier leaves the station.</summary>
public static class ComponentPresence {
    /// <summary>Accept only the three documented Agent image observations; old clients remain unknown.</summary>
    public static string? KnownAgentImage(string? state)=>state is "present" or "not-observed" or "unknown"?state:null;
    /// <summary>Accept only documented SCM observations without guessing from a heartbeat.</summary>
    public static string? KnownServiceScm(string? state)=>state is "running" or "stopped" or "pending" or "paused" or "unknown"?state:null;
}
