using F5.Shared;
using System.Globalization;
namespace F5.AgentInternal;
internal static class GuestDisplay {
    internal static string Describe(DisplayMode[] modes){
        var output=modes.Where(m=>m.Width is >=1 and <=32768&&m.Height is >=1 and <=32768).Take(16).Select((m,i)=>{
            var name=new string((m.Name??"").Where(c=>!char.IsControl(c)&&!char.IsSurrogate(c)&&char.GetUnicodeCategory(c)!=UnicodeCategory.Format).Take(80).ToArray()).Trim();
            if(name.Length==0)name="Монитор";
            return (i+1)+". "+name+(m.Primary?" (основной)":"")+" — "+m.Width+" × "+m.Height+", "+(m.Hertz is >1 and <=1000?m.Hertz+" Гц":"частота не подтверждена");
        }).ToArray();
        return output.Length==0?"Активные мониторы не обнаружены.":string.Join("\n",output);
    }
    internal static GuestActionResult Run(GuestAction action,Func<bool> allowed,CancellationToken ct){
        try{
            if(action.Name!=GuestPlanner.DisplayCheck||action.Value!=null||!allowed()||!GuestUiAutomation.GuestDesktop()||GuestResources.GameRunning())return new(false,GuestMcp.Denied);
            ct.ThrowIfCancellationRequested();var modes=global::DisplayInventory.Read();ct.ThrowIfCancellationRequested();
            if(!allowed())return new(false,"Диагностика остановлена.");
            return new(modes.Length>0,Describe(modes)+"\nНастройки мониторов не изменены.");
        }catch(OperationCanceledException){throw;}catch{return new(false,"Не удалось подтвердить параметры монитора.");}
    }
    internal static void SelfTest(){
        var text=Describe([new("Monitor","private-id",1920,1080,144,true),new("Second",null,2560,1440,null,false)]);
        if(!text.Contains("144 Гц")||!text.Contains("1920 × 1080")||!text.Contains("частота не подтверждена")||text.Contains("private-id")||!Describe([]).Contains("не обнаружены"))throw new InvalidOperationException("Guest display contract failed");
        Console.WriteLine("PASS: guest display summary, no private IDs or invented refresh rate");
    }
}
