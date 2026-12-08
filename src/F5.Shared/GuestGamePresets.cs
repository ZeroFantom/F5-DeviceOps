namespace F5.Shared;
public sealed record Cs2Preset(string Mode,string[] Maps,int Rounds,int Money,int Armor,int Bots,bool Restart,bool Rotate);
public sealed record MinecraftPreset(string World,string Mode,string WorldType,string Difficulty,bool Cheats);
public sealed record GuestGamePreset(Cs2Preset? Cs2=null,MinecraftPreset? Minecraft=null);
public static class GuestGamePresets {
    public static string[] Maps()=>["de_mirage","de_dust2","de_inferno","de_nuke","de_ancient","de_anubis","de_overpass","de_vertigo"];
    public static string[] CsModes()=>["competitive","casual","deathmatch","wingman"];
    public static string[] WorldTypes()=>["normal","flat","large_biomes","amplified"];
    public static string[] McModes()=>["survival","creative","adventure"];
    public static string[] Difficulties()=>["peaceful","easy","normal","hard"];
    public static GuestGamePreset Default(string game)=>game=="cs2"?new(new("competitive",["de_mirage","de_dust2"],24,800,0,0,true,true)):new(Minecraft:new("Мой мир","survival","normal","normal",false));
    public static bool SafeName(string? name,int limit)=>name is {Length:>=1}&&name.Length<=limit&&name.Trim()==name&&name.All(c=>char.IsLetterOrDigit(c)||c is ' ' or '-' or '_');
    public static bool Valid(string game,GuestGamePreset? preset){
        if(preset==null)return false;
        if(game=="cs2"&&preset is {Cs2:{} c,Minecraft:null})return CsModes().Contains(c.Mode)&&c.Maps is {Length:>=1 and <=8}&&c.Maps.All(m=>Maps().Contains(m))&&c.Maps.Distinct().Count()==c.Maps.Length&&c.Rounds is >=2 and <=60&&c.Money is >=0 and <=16000&&c.Armor is >=0 and <=2&&c.Bots is >=0 and <=10;
        if(game=="minecraft"&&preset is {Minecraft:{} m,Cs2:null})return SafeName(m.World,48)&&McModes().Contains(m.Mode)&&WorldTypes().Contains(m.WorldType)&&Difficulties().Contains(m.Difficulty);
        return false;
    }
    // A guide, not remote execution. Map/mode changes can reload the current match.
    public static string Guide(string game,GuestGamePreset preset){
        if(!Valid(game,preset))throw new ArgumentException("Недопустимый пресет.");
        if(preset.Cs2 is {} c){
            var mode=c.Mode switch{"casual"=>"game_type 0; game_mode 0","competitive"=>"game_type 0; game_mode 1","wingman"=>"game_type 0; game_mode 2",_=>"game_type 1; game_mode 2"};
            var commands=new List<string>{mode,"map "+c.Maps[0],"После загрузки карты выполните:","mp_maxrounds "+c.Rounds,"mp_startmoney "+c.Money,"mp_free_armor "+c.Armor,"bot_quota "+c.Bots};
            if(c.Bots==0)commands.Add("bot_kick");if(c.Restart)commands.Add("mp_restartgame 1");
            if(c.Rotate&&c.Maps.Length>1){commands.Add("Порядок карт (смена вручную после матча):");commands.AddRange(c.Maps.Skip(1).Select(m=>"changelevel "+m));commands.Add("changelevel "+c.Maps[0]);}
            return string.Join("\n",commands);
        }
        var m=preset.Minecraft!;
        return $"Создайте новый мир: {m.World}\nРежим: {m.Mode}\nТип генерации: {m.WorldType}\nСложность: {m.Difficulty}\nКоманды: {(m.Cheats?"разрешены":"запрещены")}\nОткройте мир для LAN и укажите порт, который сообщает игра. Настройки применяются вручную в игре.";
    }
    public static void SelfTest(){
        var c=Default("cs2");var m=Default("minecraft");
        if(!Valid("cs2",c)||!Valid("minecraft",m)||Valid("minecraft",c)||Valid("cs2",c with{Cs2=c.Cs2! with{Maps=["de_mirage;quit"]}})||!Guide("cs2",c).Contains("bot_kick")||!Guide("minecraft",m).Contains("survival"))throw new InvalidOperationException("Guest game preset contract failed");
        Console.WriteLine("PASS: typed game presets and bounded command guide");
    }
}
