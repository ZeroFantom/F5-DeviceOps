using F5.Shared;
using System.Security.Cryptography;
using System.Text;

internal static class PeripheralConfirmation {
    internal sealed record State(DateTimeOffset At,string Confirmed,string? Candidate);
    internal static string Key(string id)=>"peripheral-confirmation:"+id;
    const string Match="match";
    internal static State Initial(DateTimeOffset at)=>new(at,Match,null);
    static string? Fingerprint(PeripheralComparison comparison){
        if(comparison.State=="match")return Match;
        if(comparison.State!="changed")return null;
        var values=comparison.Missing.Select(x=>"−"+x.Class+"\u001f"+x.Name).Concat(comparison.Added.Select(x=>"+"+x.Class+"\u001f"+x.Name))
            .Select(x=>x.ToUpperInvariant()).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Database.Json(values))));
    }
    internal static State Advance(State previous,PeripheralComparison comparison,DateTimeOffset at){
        if(at<=previous.At)return previous;
        var value=Fingerprint(comparison);
        if(value==null||value==previous.Confirmed)return previous with{At=at,Candidate=null};
        if(value==previous.Candidate)return new(at,value,null);
        return previous with{At=at,Candidate=value};
    }
    internal static PeripheralComparison Project(PeripheralComparison comparison,State? state){
        var value=Fingerprint(comparison);
        if(value==null)return comparison;
        // Legacy baselines without confirmation state begin at their original match.
        if(value==(state?.Confirmed??Match))return comparison;
        return comparison with{State="unknown",Missing=[],Added=[]};
    }
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;var mouse=new PeripheralModel("MOUSE","Mouse A");
        var good=new PeripheralComparison("match",now,now,[mouse],[],[]);
        var bad=good with{State="changed",Missing=[mouse],Added=[new("MOUSE","Mouse B")]};
        var unavailable=good with{State="unknown"};
        var s=Initial(now);
        s=Advance(s,bad,now.AddSeconds(1));
        if(Project(bad,s).State!="unknown"||Advance(s,bad,now.AddSeconds(1))!=s)throw new Exception("Peripheral pending or duplicate");
        s=Advance(s,unavailable,now.AddSeconds(2));
        s=Advance(s,bad,now.AddSeconds(3));if(Project(bad,s).State!="unknown")throw new Exception("Failed inventory confirmed change");
        s=Advance(s,bad,now.AddSeconds(4));if(Project(bad,s).State!="changed"||Project(unavailable,s).State!="unknown")throw new Exception("Peripheral confirmation");
        s=Advance(s,good,now.AddSeconds(5));if(Project(good,s).State!="unknown")throw new Exception("Premature recovery");
        s=Advance(s,good,now.AddSeconds(6));if(Project(good,s).State!="match")throw new Exception("Peripheral recovery");
        Console.WriteLine("PASS: peripheral confirmation requires independent successful snapshots");
    }
}
