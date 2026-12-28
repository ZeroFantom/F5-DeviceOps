using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using F5.Shared;

namespace F5.AgentInternal;

/// <summary>Редактирование пресета в гостевом окне. Выбор игры не переносит секреты или подтверждение готовности.</summary>
internal sealed partial class GuestLanWindow
{
    const string AutomaticVersion="Определить по миру LAN",OtherVersion="Другая версия…";
    readonly ComboBox mcVersion=Choice([AutomaticVersion,OtherVersion]);
    readonly TextBox versionInput=new(){MaxLength=64,Watermark="Например, 1.21.1",IsVisible=false};
    readonly TextBlock versionNote=Hint(""),nextStep=Hint(""),nameError=Hint(""),worldError=Hint(""),lobbyError=Hint("");
    readonly Dictionary<string,(Button Item,TextBlock Check)> presetButtons=new();
    string? chosenPreset;
    bool applying,changingVersions;
    int versionQuery;
    int? steamHostPort;

    static StackPanel Field(string title,Control control,string? id=null)
    {
        AutomationProperties.SetName(control,title);
        if(id!=null)AutomationProperties.SetAutomationId(control,id);
        return Stack(5,Hint(title),control);
    }

    static void CheckName(TextBox box,TextBlock hint)
    {
        void Check()
        {
            hint.IsVisible=!GuestGamePresets.SafeName(box.Text?.Trim(),48);
            hint.Text=hint.IsVisible?"1–48 символов. Используйте буквы, цифры, пробел, дефис или подчёркивание.":"";
            AutomationProperties.SetHelpText(box,hint.Text);
        }
        hint.Foreground=Brush.Parse("#FFC387");
        box.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.TextProperty)Check();};
        Check();
    }

    void BindPresetEditor()
    {
        CheckName(name,nameError);CheckName(world,worldError);CheckName(dotaLobby,lobbyError);
        AutomationProperties.SetName(versionInput,"Другая версия Minecraft Java");
        AutomationProperties.SetAutomationId(versionInput,"MinecraftVersionText");
        foreach(var field in new[]{world,maps,rounds,money,bots,dotaLobby,versionInput})
            field.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.TextProperty)Edited();};
        foreach(var choice in new[]{csMode,armor,mcMode,worldType,difficulty,dotaMode,dotaDifficulty})
            choice.SelectionChanged+=(_,_)=>Edited();
        foreach(var check in new[]{restart,rotate,cheats,dotaBots})check.IsCheckedChanged+=(_,_)=>Edited();
        mcVersion.SelectionChanged+=(_,_)=>{
            if(changingVersions)return;
            versionInput.IsVisible=Selected(mcVersion)==OtherVersion;
            Edited();
        };
        duration.SelectionChanged+=(_,_)=>{if(Selected(game)=="gta6")MatchDuration();};
        MatchDuration();
    }

    void Edited()
    {
        if(applying||changingVersions)return;
        chosenPreset=null;
        confirmHost.IsChecked=false;
        hostGuide.Text="";
        PaintPresets();
        if(Selected(game)=="minecraft")UpdateVersionNote();
    }

    string? WorldVersion()=>Selected(mcVersion) switch{
        AutomaticVersion or ""=>null,OtherVersion=>versionInput.Text?.Trim()??"",var selected=>selected
    };

    void SelectVersion(string? version)
    {
        changingVersions=true;
        try
        {
            var listed=version!=null&&mcVersion.Items.Contains(version);
            versionInput.IsVisible=version!=null&&!listed;
            versionInput.Text=versionInput.IsVisible?version:"";
            mcVersion.SelectedItem=version==null?AutomaticVersion:listed?version:OtherVersion;
        }
        finally{changingVersions=false;}
        UpdateVersionNote();
    }

    void UpdateVersionNote()
    {
        var version=WorldVersion();
        versionNote.Text=version switch{
            null=>"Проверьте версию и набор модов у всех игроков. Для автоматического выбора откройте мир по LAN.",
            _ when !GuestGamePresets.ValidMinecraftVersion(version)=>"Допустимы латинские буквы и цифры, внутри также . + - _ (до 64 символов).",
            _ when !mcVersion.Items.Contains(version)=>"Версия не найдена на этом ПК. Проверьте её в клиенте. Для входа нужны одинаковые моды.",
            _=>"Версия найдена на ПК. Выберите её в клиенте и сверьте моды перед запуском."};
    }

    async Task ReadVersions()
    {
        var query=++versionQuery;
        string[] installed;
        try{installed=await Task.Run(MinecraftVersions.Installed);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException){installed=[];}
        if(closed||query!=versionQuery||Selected(game)!="minecraft"||!allowed())return;
        var version=WorldVersion();
        changingVersions=true;
        try{mcVersion.ItemsSource=new[]{AutomaticVersion}.Concat(installed.Where(GuestGamePresets.ValidMinecraftVersion)).Append(OtherVersion).ToArray();}
        finally{changingVersions=false;}
        SelectVersion(version);
    }

    void ResetEditor(string id)
    {
        confirmHost.IsChecked=false;
        password.Text=gtaPrivatePassword.Text=presetText.Text="";
        locked.IsChecked=id=="gta6";
        openGta.IsChecked=false;
        name.Text="Моя комната";
        duration.SelectedItem="60";
        steamHostPort=null;
        versionQuery++;
        RenderGamePresets();
        ApplyQuick(GuestGamePresets.Quick(id)[0]);
        if(id=="minecraft")_=ReadVersions();
        nextStep.Text=id switch{
            "cs2"=>"Войдите в Steam. Запустите карту и сверьте настройки в CS2. Порт определится автоматически.",
            "minecraft"=>"Откройте мир для сети в Minecraft Java. F5 определит порт и сверит версию при публикации.",
            "dota2"=>"Создайте локальное лобби в Dota 2. Пригласите игроков до начала матча. Порт появится после старта. Пароль F5 защищает только адрес.",
            _=>"F5 создаст сервер Vice Link на UDP 27460. После публикации выберите «Играть» и войдите в игре вручную."};
    }

    void RenderGamePresets()
    {
        var id=Selected(game);
        foreach(var (key,card) in gameCards){card.Background=key==id?Active:Surface;card.Foreground=key==id?Accent:Muted;}
        quickPresets.Children.Clear();presetButtons.Clear();
        foreach(var option in GuestGamePresets.Quick(id))
        {
            var button=Local(option.Title,()=>ApplyQuick(option));
            var check=Heading("",16);check.Foreground=Accent;
            button.Content=Row("*,Auto",Stack(4,Heading(option.Title,15),Hint(option.Description)),check);
            button.HorizontalAlignment=button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            button.Padding=new Thickness(12,9);
            AutomationProperties.SetAutomationId(button,"Preset-"+id+"-"+option.Key);
            presetButtons[option.Key]=(button,check);
            quickPresets.Children.Add(button);
        }
    }

    void PaintPresets()
    {
        foreach(var (key,(item,mark)) in presetButtons)
        {
            bool yes=key==chosenPreset;
            mark.Text=yes?"✓":"";
            item.Background=yes?Active:Raised;
            AutomationProperties.SetHelpText(item,yes?"Выбрано":"Выбрать пресет");
        }
    }

    void MatchDuration()
    {
        if(Selected(game)!="gta6")return;
        chosenPreset=GuestGamePresets.Quick("gta6").FirstOrDefault(p=>p.DurationMinutes?.ToString()==Selected(duration))?.Key;
        PaintPresets();
    }

    void ApplyQuick(GuestQuickPreset option)
    {
        if(Selected(game)!=option.Game)return;
        var preset=option.Preset;
        if(preset.Minecraft is {} mc&&WorldVersion() is {} version&&GuestGamePresets.ValidMinecraftVersion(version))
            preset=preset with{Minecraft=mc with{Version=version}};
        ApplyPreset(preset);
        if(option.DurationMinutes is {} minutes)duration.SelectedItem=minutes.ToString();
        chosenPreset=option.Key;PaintPresets();
        hostGuide.Text=option.Game=="gta6"?"":GuestGamePresets.Guide(option.Game,preset);
    }

    void ApplyPreset(GuestGamePreset preset)
    {
        applying=true;
        try
        {
            if(preset.Cs2 is {} c)
            {
                csMode.SelectedItem=c.Mode;maps.Text=string.Join(", ",c.Maps);rounds.Text=c.Rounds.ToString();
                money.Text=c.Money.ToString();armor.SelectedItem=c.Armor.ToString();bots.Text=c.Bots.ToString();
                restart.IsChecked=c.Restart;rotate.IsChecked=c.Rotate;
            }
            if(preset.Minecraft is {} m)
            {
                world.Text=m.World;mcMode.SelectedItem=m.Mode;worldType.SelectedItem=m.WorldType;
                difficulty.SelectedItem=m.Difficulty;cheats.IsChecked=m.Cheats;SelectVersion(m.Version);
            }
            if(preset.Dota is {} d)
            {
                dotaLobby.Text=d.Lobby;dotaMode.SelectedItem=d.Mode;
                dotaBots.IsChecked=d.FillBots;dotaDifficulty.SelectedItem=d.BotDifficulty;
            }
        }
        finally{applying=false;}
        confirmHost.IsChecked=false;hostGuide.Text="";
        chosenPreset=null;
        PaintPresets();
        MatchDuration();
    }

    static string Details(GuestLanRoomView room)
    {
        if(!GuestGamePresets.Valid(room.Game,room.Preset))return GuestLanGames.Label(room.Game);
        return room.Preset switch{
            {Minecraft:{} m}=>$"Minecraft Java · {m.Version??"версию уточните у хоста"} · {m.World} · {m.Mode} · {m.Difficulty}",
            {Cs2:{} c}=>$"{c.Mode} · {string.Join(", ",c.Maps)} · раундов {c.Rounds} · ботов {c.Bots}",
            {Dota:{} d}=>$"{d.Lobby} · {d.Mode} · "+(d.FillBots?"боты "+d.BotDifficulty:"без ботов"),
            _=>"Vice Link · пароль нужен всем игрокам"};
    }
}
