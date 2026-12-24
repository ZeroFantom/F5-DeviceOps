using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;
using F5.Shared;
internal static class BrowserPolicyRollback{
    internal sealed record Entry(string Path,string Name,int? Value);
    static Entry[] Expected()=>new[]{(@"SOFTWARE\Policies\Google\Chrome","IncognitoModeAvailability"),(@"SOFTWARE\Policies\Microsoft\Edge","InPrivateModeAvailability")}.Select(p=>new Entry(p.Item1,p.Item2,2)).Concat(new[]{@"SOFTWARE\Policies\Google\Chrome",@"SOFTWARE\Policies\Microsoft\Edge"}.SelectMany(p=>new[]{new Entry(p,"SavingBrowserHistoryDisabled",1),new Entry(p,"PasswordManagerEnabled",0),new Entry(p,"AutofillAddressEnabled",0),new Entry(p,"AutofillCreditCardEnabled",0)})).ToArray();
    internal static Entry[] Parse(string json){
        using var doc=JsonDocument.Parse(json);var expected=Expected();var root=doc.RootElement;
        if(root.ValueKind!=JsonValueKind.Array||root.GetArrayLength()!=expected.Length)throw new InvalidDataException("Неполная резервная копия");
        var result=new List<Entry>();
        foreach(var x in root.EnumerateArray()){
            if(x.ValueKind!=JsonValueKind.Object||x.EnumerateObject().Count()!=4||x.GetProperty("Kind").GetString()!="DWord")throw new InvalidDataException("Неподдерживаемый тип резервной копии");
            var p=x.GetProperty("Path").GetString();var n=x.GetProperty("Name").GetString();
            var spec=expected.SingleOrDefault(e=>e.Path==p&&e.Name==n);
            if(spec==null||result.Any(e=>e.Path==p&&e.Name==n))throw new InvalidDataException("Недопустимый ключ резервной копии");
            var v=x.GetProperty("Value");if(v.ValueKind!=JsonValueKind.Null&&!v.TryGetInt32(out _))throw new InvalidDataException("Недопустимое значение");
            result.Add(spec with{Value=v.ValueKind==JsonValueKind.Null?null:v.GetInt32()});
        }
        return expected.Select(e=>result.Single(x=>x.Path==e.Path&&x.Name==e.Name)).ToArray();
    }
    static int? Read(RegistryKey root,Entry e){using var k=root.OpenSubKey(e.Path);var value=k?.GetValue(e.Name,null,RegistryValueOptions.DoNotExpandEnvironmentNames);if(value==null)return null;if(value is not int v||k!.GetValueKind(e.Name)!=RegistryValueKind.DWord)throw new IOException("Тип политики изменён: "+e.Name);return v;}
    static void Write(RegistryKey root,Entry e){using var k=root.CreateSubKey(e.Path,true);if(e.Value is int v)k.SetValue(e.Name,v,RegistryValueKind.DWord);else k.DeleteValue(e.Name,false);k.Flush();if(Read(root,e)!=e.Value)throw new IOException("Чтение не подтвердило "+e.Name);}
    static bool BrowsersClosed(){foreach(var name in new[]{"chrome","msedge"}){var ps=Process.GetProcessesByName(name);try{if(ps.Length!=0)return false;}finally{foreach(var p in ps)p.Dispose();}}return true;}
    static string ReadBounded(string path,int max){if(!File.Exists(path)||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0||new FileInfo(path).Length>max)throw new IOException("Копия отсутствует или недопустима");return File.ReadAllText(path);}
    internal static string Run(Job j,string root){
        if(!Guid.TryParseExact(j.Color,"N",out _)||!Guid.TryParseExact(j.Id,"N",out _)||DateTimeOffset.UtcNow-j.Created>TimeSpan.FromMinutes(2)||!WindowsServicing.NoUsers()||!BrowsersClosed())throw new IOException("Откат требует свободного ПК без браузеров и действующего запроса.");
        string journal=Path.Combine(root,"journal"),id=j.Color!;
        var source=JsonSerializer.Deserialize<JobResult>(ReadBounded(Path.Combine(journal,id+".json"),32768));
        if(source?.State!="completed"||!source.Summary.Contains(id+".browser-backup.json",StringComparison.Ordinal))throw new IOException("Успешное исходное задание не подтверждено");
        var prior=Parse(ReadBounded(Path.Combine(journal,id+".browser-backup.json"),32768));var expected=Expected();
        using var h=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        foreach(var e in expected)if(Read(h,e)!=e.Value)throw new IOException("Политики изменены после применения; откат отменён.");
        var marker=Path.Combine(journal,id+".browser-rollback.claim");
        using(var file=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(file,new{Job=j.Id,Before=expected});file.Flush(true);}
        var changed=new List<int>();
        try{
            for(int i=0;i<prior.Length;i++){
                if(!WindowsServicing.NoUsers()||!BrowsersClosed()||Read(h,expected[i])!=expected[i].Value)throw new IOException("Условия отката изменились");
                changed.Add(i);Write(h,prior[i]);
            }
            if(prior.Any(e=>Read(h,e)!=e.Value))throw new IOException("Итоговые политики не подтверждены");
        }catch{
            bool restored=true;foreach(int i in changed.AsEnumerable().Reverse())try{var actual=Read(h,prior[i]);if(actual==expected[i].Value)continue;if(actual!=prior[i].Value){restored=false;continue;}Write(h,expected[i]);}catch{restored=false;}
            throw new IOException(restored?"Откат не завершён; изменённые значения возвращены к настройкам F5. Повтор только после ручной проверки.":"Откат не завершён; часть значений не подтверждена. Требуется техник, сохранён журнал.");
        }
        return "Chrome/Edge: прежние 10 значений восстановлены и прочитаны. Данные браузеров не изменялись. Проверьте chrome://policy и edge://policy; копия "+id+".";
    }
    internal static void SelfTest(){
        var e=Expected();var json=JsonSerializer.Serialize(e.Select(x=>new{x.Path,x.Name,Value=(int?)null,Kind="DWord"}));
        if(Parse(json).Length!=10||Parse(json).Any(x=>x.Value!=null))throw new Exception("Browser rollback fixture");
        foreach(var invalid in new[]{json.Replace("DWord","String"),json.Replace("IncognitoModeAvailability","OtherPolicy"),"[]"}){bool reject=false;try{Parse(invalid);}catch(InvalidDataException){reject=true;}if(!reject)throw new Exception("Browser rollback accepted invalid backup");}
        Console.WriteLine("PASS: fixed browser rollback backup policy");
    }
}
