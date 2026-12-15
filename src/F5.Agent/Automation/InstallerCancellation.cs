using F5.Shared;
using System.Text.Json;

namespace F5.AgentInternal.Automation;

// The local service publishes an exact copy of the validated claim by atomic rename.
// This is a stop signal, never an instruction to delete a claim or terminate a process.
internal static class InstallerCancellation {
    internal const string BeforeStart="cancelled-before-start";
    internal const string Stopped="automation-stopped";
    internal sealed class ReviewRequired():Exception("FlaUI остановил автоматизацию при обработке запроса на отмену. Проверьте результат установки вручную.");

    internal static bool Requested(string queue,InstallerRequest expected){
        if(!InstallerProtocol.Valid(expected))throw new InvalidDataException("Invalid installer identity");
        var marker=Path.Combine(queue,expected.Id+".cancel.json");
        if(!File.Exists(marker))return false;
        LauncherWorkflow.RequireOrdinaryFile(marker);
        using var stream=new FileStream(marker,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length is <=0 or >4096||JsonSerializer.Deserialize<InstallerRequest>(stream)!=expected)
            throw new InvalidDataException("Invalid installer cancellation marker");
        return true;
    }
    internal static void BeforeStep(string queue,InstallerRequest expected){
        // An unreadable marker must not fall through to a vendor-specific success code.
        // Only a valid marker checked by the claim owner can acknowledge a pre-launch stop.
        try{if(Requested(queue,expected))throw new ReviewRequired();}
        catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException){
            throw new ReviewRequired();
        }
    }
}
