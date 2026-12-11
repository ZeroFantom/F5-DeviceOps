using System.Text.Json;

namespace F5.AgentInternal;

/// <summary>Статический инженерный инвентарь; не список фактически разрешённых действий.</summary>
internal static class GuestCapabilityInventory {
    static object Snapshot()=>new {
        schema=1,staticInventory=true,authorization=false,complete=false,
        capabilities=GuestMcp.CapabilityInventory().Concat(GuestPlanner.CapabilityInventory()).ToArray()
    };
    internal static void Export(TextWriter output)=>output.WriteLine(JsonSerializer.Serialize(Snapshot()));
    internal static void SelfTest(){
        using var buffer=new StringWriter();
        Export(buffer);
        using var doc=JsonDocument.Parse(buffer.ToString());
        var root=doc.RootElement;
        var entries=root.GetProperty("capabilities").EnumerateArray().ToArray();
        if(root.GetProperty("authorization").GetBoolean()||root.GetProperty("complete").GetBoolean()||
            entries.Length!=23||entries.Select(x=>x.GetProperty("name").GetString()).Distinct(StringComparer.Ordinal).Count()!=23||
            entries.Count(x=>x.GetProperty("mcpTool").GetBoolean())!=10||
            entries.Count(x=>x.GetProperty("transport").GetString()=="host-proposal")!=13||
            entries.Any(x=>x.GetProperty("confirmation").GetString()!="host-policy"))
            throw new InvalidOperationException("Guest capability inventory scope");
    }
}
