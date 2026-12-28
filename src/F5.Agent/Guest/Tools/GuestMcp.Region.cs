using ToolIds = F5.Shared.DeviceOpsDefaults.Agent.GuestTools;
using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class GuestMcp {
    internal const string RegionDenied="Запуск Zapret доступен только в России. Сервер не подтвердил российский внешний IP клуба за последние 45 секунд.";
    // The host updates this lease from authenticated heartbeats, never from tool arguments.
    // Each private MCP session shares the live lease so revocation reaches a pending consent.
    sealed class ZapretLease {
        long approvedAt=-1;
        internal void Observe(bool allowed)=>Volatile.Write(ref approvedAt,allowed?Environment.TickCount64:-1);
        internal bool Allowed()=>Fresh(Volatile.Read(ref approvedAt),Environment.TickCount64);
        internal static bool Fresh(long seen,long now)=>seen>=0&&now>=seen&&now-seen<=45_000;
    }
    readonly ZapretLease zapret;
    internal GuestMcp():this(new ZapretLease()){}
    GuestMcp(ZapretLease lease)=>zapret=lease;
    internal void UpdateRegion(PollResponse? poll)=>zapret.Observe(poll?.ZapretAllowed==true);
    internal static bool RequiresRegion(string name)=>name is ToolIds.Zapret or ToolIds.ApexNetwork or ToolIds.ApexWarp or ToolIds.Warp;
    internal bool RegionBlocks(string name)=>RequiresRegion(name)&&!zapret.Allowed();
}

internal sealed partial class GuestExperience {
    long consoleInternetUntil;
    bool InternetBeforeLogin=>GuestEntryAvailable&&!accountBusy&&guestAccount==null&&networkTools&&
        Environment.TickCount64<consoleInternetUntil;
    internal void UpdateRegion(PollResponse? poll){
        mcp.UpdateRegion(poll);
        consoleInternetUntil=poll?.GuestInternet==true?Environment.TickCount64+45_000:0;
        refreshAccount?.Invoke();
    }
}
