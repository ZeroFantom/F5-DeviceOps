using System.Security.Cryptography;
using System.Text;
using F5.Shared;

// Offline laboratory utility. No HTTP endpoint can sign a scenario; private key stays off the server runtime.
internal static class GuestScenarioTool {
    static byte[] Read(string path,int max){
        using var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(f.Length is <1||f.Length>max)throw new InvalidDataException("File size is invalid");
        var bytes=new byte[(int)f.Length];f.ReadExactly(bytes);if(f.ReadByte()!=-1)throw new InvalidDataException("File changed during read");return bytes;
    }
    static string ReadText(string path,int max)=>new UTF8Encoding(false,true).GetString(Read(path,max));
    static void SaveNew(string path,byte[] content){
        using var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);f.Write(content);f.Flush(true);
    }
    internal static int Run(string[] args){
        try{
            if(args is ["--guest-scenario-public-key",var privateFile,var publicFile]){
                using var rsa=RSA.Create();rsa.ImportFromPem(ReadText(privateFile,16384));
                var pub=ReleaseTrust.PublicKey(rsa.ToXmlString(false));SaveNew(publicFile,Encoding.UTF8.GetBytes(pub));Console.WriteLine("Public key fingerprint: "+ReleaseTrust.Fingerprint(pub));return 0;
            }
            if(args is ["--guest-scenario-sign",var draftFile,var keyFile,var outputFile]){
                var draft=SignedGuestScenarios.ReadDraft(Read(draftFile,SignedGuestScenarios.MaxBytes));
                using var rsa=RSA.Create();rsa.ImportFromPem(ReadText(keyFile,16384));var signed=SignedGuestScenarios.Sign(draft,rsa,DateTimeOffset.UtcNow);
                if(!SignedGuestScenarios.Verify(signed,rsa.ToXmlString(false),DateTimeOffset.UtcNow))throw new CryptographicException("Signature check failed");
                SaveNew(outputFile,SignedGuestScenarios.Write(signed));Console.WriteLine("Signed scenario: "+draft.Id+"; key: "+signed.KeyId);return 0;
            }
            if(args is ["--guest-scenario-verify",var signedFile,var trustedPublicFile]){
                var signed=SignedGuestScenarios.ReadEnvelope(Read(signedFile,SignedGuestScenarios.MaxBytes));
                if(!SignedGuestScenarios.Verify(signed,ReadText(trustedPublicFile,4096),DateTimeOffset.UtcNow))throw new CryptographicException("Scenario signature, scope or validity is invalid");
                Console.WriteLine("Verified guest scenario: "+signed.Scenario.Id);return 0;
            }
            if(args is ["--guest-graph-sign",var graphFile,var graphKeyFile,var graphOutputFile,var validity]){
                if(!int.TryParse(validity,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var days)||days is <1 or >90)throw new InvalidDataException("Invalid validity");
                var graph=SignedGuestScenarioGraphs.ReadDraft(Read(graphFile,GuestScenarioGraph.MaxBytes));
                using var rsa=RSA.Create();rsa.ImportFromPem(ReadText(graphKeyFile,16384));
                var signed=SignedGuestScenarioGraphs.Sign(graph,rsa,DateTimeOffset.UtcNow,days);
                if(!SignedGuestScenarioGraphs.Verify(signed,rsa.ToXmlString(false),DateTimeOffset.UtcNow))throw new CryptographicException("Graph signature check failed");
                SaveNew(graphOutputFile,SignedGuestScenarioGraphs.Write(signed));Console.WriteLine("Signed graph: "+graph.Id+"; key: "+signed.KeyId);return 0;
            }
            if(args is ["--guest-graph-verify",var graphSignedFile,var graphPublicFile]){
                var signed=SignedGuestScenarioGraphs.ReadEnvelope(Read(graphSignedFile,GuestScenarioGraph.MaxBytes));
                if(!SignedGuestScenarioGraphs.Verify(signed,ReadText(graphPublicFile,4096),DateTimeOffset.UtcNow))throw new CryptographicException("Graph signature, scope or validity is invalid");
                Console.WriteLine("Verified guest graph: "+signed.Graph.Id);return 0;
            }
            Console.Error.WriteLine("Invalid guest scenario command or arguments");return 2;
        }catch(Exception){
            // Do not leak private key contents, user paths or malformed JSON.
            Console.Error.WriteLine("Guest scenario operation failed. Check file permissions, format, validity and key.");return 1;
        }
    }
}
