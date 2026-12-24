using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
namespace F5.Shared;
/// <summary>Проверяет открытый ключ, которому доверяет установщик подписанных выпусков.</summary>
public static class ReleaseTrust {
    /// <summary>Принимает только открытые параметры ключа выпуска допустимого размера.</summary>
    public static string PublicKey(string raw){
        if(raw is not {Length:>0 and <=4096})throw new InvalidDataException("Invalid release public key size");
        using var reader=XmlReader.Create(new StringReader(raw),new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=4096});
        var root=XDocument.Load(reader).Root;
        if(root==null||root.Name!="RSAKeyValue"||root.HasAttributes||root.Elements().Count()!=2||root.Elements().Any(e=>e.Name!="Modulus"&&e.Name!="Exponent"||e.HasElements||e.HasAttributes)||root.Elements("Modulus").Count()!=1||root.Elements("Exponent").Count()!=1)throw new InvalidDataException("Only a public RSA key is accepted");
        using var rsa=RSA.Create();rsa.FromXmlString(root.ToString(SaveOptions.DisableFormatting));if(rsa.KeySize<3072||rsa.KeySize>4096)throw new InvalidDataException("RSA key must be 3072–4096 bits");
        return rsa.ToXmlString(false);
    }
    /// <summary>Формирует отпечаток ключа для сопоставления доверенных выпусков.</summary>
    public static string Fingerprint(string raw)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(PublicKey(raw))));
    /// <summary>Проверяет импорт допустимого ключа и отклонение неверных данных.</summary>
    public static void SelfTest(){
        using var rsa=RSA.Create(3072);var key=rsa.ToXmlString(false);if(Fingerprint(key)!=Fingerprint(PublicKey(key)))throw new Exception("Unstable public key");
        foreach(var bad in new[]{rsa.ToXmlString(true),"<RSAKeyValue><Modulus>AA==</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>","<!DOCTYPE a [<!ENTITY x SYSTEM 'file:///test'>]><a>&x;</a>"}){var rejected=false;try{PublicKey(bad);}catch{rejected=true;}if(!rejected)throw new Exception("Invalid release key accepted");}
        Console.WriteLine("PASS: public-only RSA trust, stable fingerprint, invalid key rejection");
    }
}
