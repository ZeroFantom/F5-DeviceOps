using F5.Shared;

namespace F5.AgentInternal;

internal sealed class GuestGameAvailability {
    static Task<InstalledGame[]?>? pending;
    static DateTimeOffset expires;
    // Accessed from the Agent UI thread; concurrent windows share the same background scan.
    internal static Task<InstalledGame[]?> Read(bool refresh=false){
        if(pending==null||pending.IsCompleted&&(refresh||DateTimeOffset.UtcNow>=expires)){
            expires=DateTimeOffset.UtcNow.AddMinutes(2);
            pending=Task.Run(Scan);
        }
        return pending;
    }
    static InstalledGame[]? Scan(){
        try{
            var results=SoftwareInventory.Games(requireComplete:true).ToList();
            if(GuestGameLibrary.VodkaCandidate(LocalGameFiles.Find()) is {} candidate)results.Add(candidate);
            var versions=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),".minecraft","versions");
            if(SoftwareInventory.LocalPath(versions,true)&&Directory.EnumerateDirectories(versions).Take(100).Any(v=>
                SoftwareInventory.LocalPath(Path.Combine(v,Path.GetFileName(v)+".json"),false)&&SoftwareInventory.LocalPath(Path.Combine(v,Path.GetFileName(v)+".jar"),false)))
                results.Add(new("Minecraft Java","Файлы клиента"));
            if(new[]{@"C:\Riot Games",@"D:\Riot Games"}.Any(root=>SoftwareInventory.LocalPath(Path.Combine(root,@"VALORANT\live\ShooterGame\Binaries\Win64\VALORANT-Win64-Shipping.exe"),false)))
                results.Add(new("VALORANT","Файлы клиента"));
            return results.ToArray();
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException or PlatformNotSupportedException){return null;}
    }
    static string? SteamId(string title)=>title switch{
        "Counter-Strike 2"=>"730","Dota 2"=>"570","Portal 2"=>"620","Stardew Valley"=>"413150","Rocket League"=>"252950","Terraria"=>"105600","PUBG: BATTLEGROUNDS"=>"578080","Apex Legends"=>"1172470",_=>null
    };
    internal static int Rank(GuestGameLibrary.Game game,InstalledGame[]? inventory){
        int rank=2;
        foreach(var item in inventory??[]){
            if(item.Evidence is "partial" or "unknown" or "folder" or "files"){
                if(item.Launcher=="Steam"&&item.ProductId!=null?item.ProductId==SteamId(game.Title):
                   item.Name.Replace("®","").Replace("™","").Trim().Equals(game.Title,StringComparison.OrdinalIgnoreCase))rank=1;
                continue;
            }
            if(item.Launcher=="Steam"&&item.ProductId!=null){
                if(item.ProductId==SteamId(game.Title))return 0;
                continue;
            }
            if(!item.Name.Replace("®","").Replace("™","").Trim().Equals(game.Title,StringComparison.OrdinalIgnoreCase))continue;
            if(item.Launcher is "Epic Games" or "Файлы клиента")return 0;
            rank=1;
        }
        return rank;
    }
    internal static string Label(int rank,InstalledGame[]? inventory)=>rank switch{
        0=>"Обнаружена на этом ПК",1=>"Найдена папка, установка требует проверки",_=>inventory==null?"Список установок недоступен":"Установка не подтверждена"
    };
}
