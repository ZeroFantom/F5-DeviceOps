namespace F5.Shared;

// Fixed product identities; no command or package ID is accepted from a remote request.
public static class LauncherWorkflow {
    public sealed record Product(string Key,string Name,string? WingetId,string[] Publishers);
    public static readonly Product[] Products=[
        new("steam","Steam","Valve.Steam",["Valve Corp.","Valve Corp","Valve Corporation"]),
        new("epic","Epic Games Launcher","EpicGames.EpicGamesLauncher",["Epic Games, Inc.","Epic Games Inc."]),
        new("riot","Riot Client",null,["Riot Games, Inc.","Riot Games Inc."]),
        new("battlenet","Battle.net","Blizzard.BattleNet",["Blizzard Entertainment, Inc.","Blizzard Entertainment"]),
        new("tlauncher","TLauncher",null,["TLauncher Inc.","TLauncher Inc"]),
        new("ea-app","EA app","ElectronicArts.EADesktop",["Electronic Arts Inc.","Electronic Arts Inc"]),
        new("ubisoft","Ubisoft Connect","Ubisoft.Connect",["Ubisoft Entertainment","Ubisoft Entertainment S.A."]),
        new("gog","GOG GALAXY","GOG.Galaxy",["GOG sp. z o.o.","GOG Sp. z o.o."])
    ];
    public static Product? Find(string? key)=>Products.SingleOrDefault(x=>x.Key==key);
    public static Product? FromKind(string? kind)=>kind?.StartsWith("update-launcher-",StringComparison.Ordinal)==true?Find(kind[16..]):null;
    public const int UiAttempts=3;
    // A profile is local, administrator-provisioned approval, not a payload from Web or an account login.
    public sealed record Profile(string Key,string ClientPath,string PackageSha256,string? TargetVersion,string? WindowTitle,string? UpdateButton,bool AllowCli,bool AllowUi,bool AllowReinstall);
    public static bool CanonicalC(string? path){
        if(string.IsNullOrWhiteSpace(path)||!path.StartsWith(@"C:\",StringComparison.OrdinalIgnoreCase)||!path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||path.Any(char.IsControl))return false;
        return !path[3..].Split('\\').Any(x=>string.IsNullOrWhiteSpace(x)||x is "." or ".."||x.Contains(':')||x.EndsWith('.')||x.EndsWith(' '));
    }
    // Never use generic Update buttons or any authentication controls.
    public static bool ClientButton(string? text)=>text is "Restart and Update" or "Update client" or "Update launcher" or "Перезапустить и обновить" or "Обновить клиент" or "Обновить лаунчер";
    public static bool Valid(Profile? p)=>p!=null&&Find(p.Key) is {} product&&CanonicalC(p.ClientPath)&&CentralAssets.HashValid(p.PackageSha256)&&
        (!p.AllowCli||(product.WingetId!=null&&GameManifestIdentity.Token(p.TargetVersion,64)))&&
        (!p.AllowUi||p.WindowTitle is {Length:>0 and <=120}&&p.WindowTitle==product.Name&&ClientButton(p.UpdateButton))&&
        (p.AllowCli||p.AllowUi||p.AllowReinstall);
    public enum Result { Unavailable, CleanNoChange, Updated, Uncertain }
    public static async Task<Result> Execute(Func<Task<Result>> cli,Func<int,Task<Result>> ui,Func<Task<Result>> reinstall,Action<string> progress){
        progress("CLI: проверка штатного метода");
        var result=await cli();
        if(result is Result.Updated or Result.Uncertain)return result;
        for(int i=1;i<=UiAttempts;i++){
            progress($"FlaUI: попытка {i}/{UiAttempts}, без авторизации");
            result=await ui(i);
            if(result is Result.Updated or Result.Uncertain)return result;
            if(result==Result.Unavailable)break; // no approved UI adapter; do not pretend to have tried three times
        }
        progress("Переустановка: проверенный пакет, без удаления профилей и игр");
        return await reinstall();
    }
    public static void SelfTest(){
        if(Products.Length!=8||Products.Select(x=>x.Key).Distinct().Count()!=8||FromKind("update-launcher-epic")?.Key!="epic"||
            FromKind("update-launcher-unknown")!=null||ClientButton("Update")||ClientButton("Sign in")||!ClientButton("Restart and Update")||
            !CanonicalC(@"C:\Program Files\Epic\launcher.exe")||CanonicalC(@"D:\launcher.exe")||CanonicalC(@"C:\a\..\launcher.exe"))throw new Exception("Launcher identity");
        int attempts=0,reinstalls=0;
        var result=Execute(()=>Task.FromResult(Result.Unavailable),_=>{attempts++;return Task.FromResult(Result.CleanNoChange);},()=>{reinstalls++;return Task.FromResult(Result.Updated);},_=>{}).GetAwaiter().GetResult();
        if(result!=Result.Updated||attempts!=3||reinstalls!=1)throw new Exception("Launcher fallback sequence");
        attempts=0;reinstalls=0;
        result=Execute(()=>Task.FromResult(Result.Unavailable),_=>{attempts++;return Task.FromResult(Result.Uncertain);},()=>{reinstalls++;return Task.FromResult(Result.Updated);},_=>{}).GetAwaiter().GetResult();
        if(result!=Result.Uncertain||attempts!=1||reinstalls!=0)throw new Exception("Uncertain operation must stop");
    }
}
