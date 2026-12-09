using Microsoft.Win32;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using F5.Shared;

namespace F5.AgentInternal.Setup;

/// <summary>Local, administrator-confirmed provisioning of the independent guest scenario trust anchor.</summary>
internal static class GuestScenarioTrust {
    const string ValueName="PublicKey";
    internal static string ReadFile(string path){
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length is <1 or >4096)throw new InvalidDataException("Недопустимый размер файла публичного ключа.");
        using var reader=new StreamReader(stream,detectEncodingFromByteOrderMarks:true);
        return ReleaseTrust.PublicKey(reader.ReadToEnd());
    }
    static string? Read(RegistryKey? key){
        if(key==null)return null;
        var raw=key.GetValue(ValueName,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
        return raw switch{null=>null,string s=>ReleaseTrust.PublicKey(s),_=>throw new InvalidDataException("Некорректный действующий ключ доверия.")};
    }
    internal static string? Current(){
        using var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        using var key=root.OpenSubKey(GuestScenarioClient.RegistryPath,false);
        return Read(key);
    }
    internal static void CheckExpected(string? expected,string? current){
        if(!string.Equals(expected,current,StringComparison.Ordinal))throw new InvalidOperationException("Ключ доверия изменился. Повторите проверку и подтверждение.");
    }
    static RegistrySecurity Policy(){
        var acl=new RegistrySecurity();
        acl.SetAccessRuleProtection(true,false);
        acl.SetOwner(new SecurityIdentifier("S-1-5-32-544"));
        foreach(var sid in new[]{"S-1-5-18","S-1-5-32-544","S-1-5-32-545"}){
            var rights=sid=="S-1-5-32-545"?RegistryRights.ReadKey:RegistryRights.FullControl;
            acl.AddAccessRule(new RegistryAccessRule(new SecurityIdentifier(sid),rights,InheritanceFlags.None,PropagationFlags.None,AccessControlType.Allow));
        }
        return acl;
    }
    /// <summary>Writes only a validated public key to the same 64-bit HKLM location used by the agent.</summary>
    internal static void Install(string candidate,string? expected){
        using var identity=WindowsIdentity.GetCurrent();
        if(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))throw new UnauthorizedAccessException("Требуются права администратора.");
        var canonical=ReleaseTrust.PublicKey(candidate);
        using var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        using(var old=root.OpenSubKey(GuestScenarioClient.RegistryPath,false))CheckExpected(expected,Read(old));
        using(var created=root.CreateSubKey(GuestScenarioClient.RegistryPath,true)??throw new IOException("Не удалось создать хранилище доверия.")){}
        using var key=root.OpenSubKey(GuestScenarioClient.RegistryPath,RegistryKeyPermissionCheck.ReadWriteSubTree,RegistryRights.FullControl)??throw new IOException("Не удалось открыть защищённое хранилище доверия.");
        // Restrict access before writing the anchor, including when repairing an existing ACL.
        key.SetAccessControl(Policy());
        CheckExpected(expected,Read(key));
        key.SetValue(ValueName,canonical,RegistryValueKind.String);
        key.Flush();
        CheckExpected(canonical,Read(key));
    }
    internal static void SelfTest(){
        using var a=RSA.Create(3072);using var b=RSA.Create(3072);
        var first=ReleaseTrust.PublicKey(a.ToXmlString(false));var next=ReleaseTrust.PublicKey(b.ToXmlString(false));
        CheckExpected(null,null);CheckExpected(first,first);
        var rejected=false;try{CheckExpected(first,next);}catch(InvalidOperationException){rejected=true;}
        if(!rejected)throw new InvalidOperationException("Changed trust accepted.");
        var dir=Path.Combine(Path.GetTempPath(),"f5-trust-test-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try{
            var file=Path.Combine(dir,"key.xml");
            File.WriteAllText(file,first);CheckExpected(first,ReadFile(file));
            foreach(var invalid in new[]{a.ToXmlString(true),new string('x',4097),"<!DOCTYPE x><RSAKeyValue/>"}){
                File.WriteAllText(file,invalid);rejected=false;
                try{ReadFile(file);}catch(InvalidDataException){rejected=true;}catch(System.Xml.XmlException){rejected=true;}
                if(!rejected)throw new InvalidOperationException("Invalid trust input accepted.");
            }
        }finally{Directory.Delete(dir,true);}
        Console.WriteLine("PASS: local guest trust input and changed-key rejection (no registry writes)");
    }
}

sealed partial class SetupForm {
    async Task ConfigureGuestScenarioTrust(){
        RequireAdmin();
        var path=await Pick("Открытый ключ лаборатории (*.xml)|*.xml");
        if(path==null)return;
        var candidate=GuestScenarioTrust.ReadFile(path);
        var old=GuestScenarioTrust.Current();
        var fingerprint=ReleaseTrust.Fingerprint(candidate);
        var previous=old==null?"отсутствует":ReleaseTrust.Fingerprint(old);
        if(!await Confirm("Независимо проверьте SHA-256 открытого ключа лаборатории. Не используйте ключ выпуска.\n\nТекущий: "+previous+"\nНовый: "+fingerprint+"\n\nУстановить этот ключ доверия гостевых сценариев на текущем ПК?"))return;
        GuestScenarioTrust.Install(candidate,old);
        Say("Ключ доверия гостевых сценариев сохранён. SHA-256: "+fingerprint);
    }
}
