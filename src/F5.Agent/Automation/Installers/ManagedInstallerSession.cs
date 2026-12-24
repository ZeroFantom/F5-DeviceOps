using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Security.AccessControl;
using System.Security.Principal;
using F5.Shared;

namespace F5.AgentInternal;

// Only the original, already-administrative host of the managed tray participates.
// It accepts no commands from the tray. The service may issue one short-lived offer
// for its own verified installer in response to a confirmed code 21.
internal static class ManagedInstallerSession {
    static bool Admin(SecurityIdentifier sid)=>sid.IsWellKnown(WellKnownSidType.LocalSystemSid)||
        sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid);
    static bool Protected(FileSystemInfo entry){
        if(!entry.Exists||entry.Attributes.HasFlag(FileAttributes.ReparsePoint))return false;
        FileSystemSecurity acl=entry is DirectoryInfo d?d.GetAccessControl():((FileInfo)entry).GetAccessControl();
        if(acl.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner||!Admin(owner))return false;
        foreach(FileSystemAccessRule rule in acl.GetAccessRules(true,true,typeof(SecurityIdentifier)))
            if(rule.AccessControlType==AccessControlType.Allow&&!Admin((SecurityIdentifier)rule.IdentityReference))return false;
        return true;
    }
    static T Read<T>(string path){
        var info=new FileInfo(path);
        if(!Protected(info)||info.Length is <1 or >2048)throw new InvalidDataException("Invalid service envelope");
        return InstallerProtocol.Read<T>(path);
    }
    internal static bool Eligible(ManagedInstallerOffer? offer,WorkerDemand? demand,uint child,string? previous,DateTimeOffset now)=>
        offer!=null&&offer.Id!=previous&&offer.Matches(demand,child,now);
    static ManagedInstallerOffer? Pending(string service,uint child,string? previous){
        var queue=Path.Combine(service,"automation");
        var path=Path.Combine(queue,ManagedInstallerOffer.FileName);
        if(!File.Exists(path)||!Protected(new DirectoryInfo(service))||!Protected(new DirectoryInfo(queue)))return null;
        var offer=Read<ManagedInstallerOffer>(path);
        if(offer.Client!=child||offer.Id==previous||!Guid.TryParseExact(offer.Id,"N",out _))return null;
        var demand=Read<WorkerDemand>(Path.Combine(queue,offer.Id+".demand.json"));
        return Eligible(offer,demand,child,previous,DateTimeOffset.UtcNow)?offer:null;
    }
    internal static void Attend(uint child,Func<bool> exited){
        if(child==0)return;
        var service=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Service");
        string? previous=null;
        while(!exited()){
            try{
                var offer=Pending(service,child,previous);
                if(offer==null||!Automation.Program.DesktopReady()||
                   File.Exists(Path.Combine(service,"migration.json")))continue;
                if(exited())return;
                if(Pending(service,child,previous)!=offer)continue;
                previous=offer.Id;
                // The fixed worker independently verifies the demand again, then
                // claims and validates its one signed package through WorkerLoop.
                using var worker=Automation.Program.StartHelper(offer.Id,false,false);
            }catch(Exception e) when(e is not OutOfMemoryException){
                // A revoked or unreadable request is never permission to start.
                if(e is not (IOException or System.Text.Json.JsonException or UnauthorizedAccessException))return;
            }
        }
    }
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;
        var offer=new ManagedInstallerOffer(Guid.NewGuid().ToString("N"),CommandId.UpdateNvidiaDriver,123,now.AddSeconds(25));
        var demand=new WorkerDemand(offer.Id,offer.Kind,now.AddMinutes(2));
        bool Accept(ManagedInstallerOffer o,WorkerDemand? d)=>Eligible(o,d,123,null,now);
        if(!Accept(offer,demand)||Accept(offer with{Client=456},demand)||Accept(offer,null)||
           Accept(offer with{Expires=now},demand)||Accept(offer with{Expires=now.AddSeconds(31)},demand)||
           Accept(offer,demand with{Id=Guid.NewGuid().ToString("N")})||Accept(offer,demand with{Kind=CommandId.UpdateGhub})||
           Accept(offer with{Kind=CommandId.UpdateSteam},demand with{Kind=CommandId.UpdateSteam})||
           Eligible(offer,demand,123,offer.Id,now)||Eligible(offer,demand,0,null,now))
            throw new InvalidOperationException("Managed vendor session boundaries");
        if(!OperatingSystem.IsWindows())return;
        using var identity=WindowsIdentity.GetCurrent();
        if(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))return;
        var sandbox=Directory.CreateTempSubdirectory("f5-managed-offer-");
        try{
            var admins=new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null);
            var security=new DirectorySecurity();
            security.SetAccessRuleProtection(true,false);
            security.SetOwner(admins);
            foreach(var sid in new[]{admins,new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null)})
                security.AddAccessRule(new FileSystemAccessRule(sid,FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
            sandbox.SetAccessControl(security);
            var queue=sandbox.CreateSubdirectory("automation");
            var path=Path.Combine(queue.FullName,ManagedInstallerOffer.FileName);
            var demandPath=Path.Combine(queue.FullName,offer.Id+".demand.json");
            InstallerProtocol.Write(demandPath,demand);
            InstallerProtocol.Write(path,offer);
            // Test fixtures may be owned by the current runner rather than by SYSTEM.
            var folderAcl=queue.GetAccessControl();folderAcl.SetOwner(admins);queue.SetAccessControl(folderAcl);
            foreach(var name in new[]{path,demandPath}){
                var item=new FileInfo(name);var acl=item.GetAccessControl();acl.SetOwner(admins);item.SetAccessControl(acl);
            }
            if(Pending(sandbox.FullName,123,null)!=offer||Pending(sandbox.FullName,456,null)!=null||
               Pending(sandbox.FullName,123,offer.Id)!=null)throw new Exception("Protected installer offer");
            File.Delete(path);
            if(Pending(sandbox.FullName,123,null)!=null)throw new Exception("Revoked installer offer");
            Console.WriteLine("PASS: managed installer queue, PID binding, one-job lifetime and withdrawal");
        }finally{sandbox.Delete(true);}
    }
}
