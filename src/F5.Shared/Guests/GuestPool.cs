namespace F5.Shared;

public sealed record PoolQuestion(string Id,string Question,string[] Materials);
public sealed record PoolId(string Id);
public sealed record PoolWorker(string State,string? ActiveId=null);
public sealed record PoolResult(string Id,string? Answer);
public sealed record PoolReply(string State,string? Answer=null);
public sealed record PoolAssignment(string Id,string Question,string[] Materials);

public sealed record MinecraftStatus(string Version,int Players,int Capacity);
public sealed record MinecraftWorld(string Station,string Address,string Version,int Players,int Capacity);
