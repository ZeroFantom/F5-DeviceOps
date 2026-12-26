using System.Text.RegularExpressions;
using F5.Shared;

namespace F5.AgentInternal;

internal static class GuestGameLibrary {
    internal sealed record Topic(string Words,string Answer);
    internal sealed record Game(string Title,string Aliases,string Tags,string Pitch,string Url,Topic[] Topics,string? Profile=null){
        public override string ToString()=>Title;
    }
    internal sealed record Reply(string Text,Game? Source=null);
    internal static readonly Game[] Games=[
        new("Minecraft Java","minecraft|майнкрафт","coop solo build relaxed","Стройте и исследуйте общий мир в своём темпе.","https://www.minecraft.net/en-us/minecraft-tips-for-beginners",[
            new("верстак|крафтинг стол|crafting table","Превратите бревно в четыре доски в инвентаре. Заполните досками все четыре клетки сетки 2×2. Заберите верстак, поставьте его и откройте правой кнопкой мыши."),
            new("кирк|pickaxe","На верстаке положите три доски верхним рядом. В центральные клетки среднего и нижнего рядов положите по палке. Деревянной киркой можно добыть камень."),
            new("первую ночь|первой ноч|начать|выживан","До темноты соберите дерево, сделайте верстак и постройте освещённое укрытие. Для кровати нужны три блока шерсти одного цвета над тремя досками."),
            new("прямое подключ|подключ|зайти на сервер","В лаунчере F5 нажмите «Найти мир Minecraft Java». Откройте в игре «Сетевая игра» → «Прямое подключение» и вставьте полученный адрес. Сверьте версию клиента с версией мира.")
        ]),
        new("Counter-Strike 2","counter strike 2|cs2|cs 2|кс2|кс 2","team shooter free","Командные матчи с раундами и тренировочный режим.","https://steamcommunity.com/app/730/guides/",[
            new("прицел|crosshair","Откройте «Настройки» → «Игра» → «Прицел». Цвет и размер можно менять здесь. Через «Поделиться или импортировать» можно вставить код прицела друга."),
            new("тренир|бот|практик","В разделе «Играть» выберите «Тренировка», затем режим и карту. Вы сможете познакомиться с картой до сетевого матча.")
        ],"cs2"),
        new("Dota 2","dota 2|dota2|дота 2|дота2|доте|доту|дота","team strategy free","Командная стратегия с героями разных ролей.","https://www.dota2.com/heroes",[
            new("геро|способност|персонаж","Откройте вкладку героев, выберите героя и запустите демонстрацию. Там можно изучить способности и предметы до матча."),
            new("бот|нович|начать","В меню поиска игры выберите тренировку с ботами. Чтобы освоить одну роль, начните с одного героя и посмотрите рекомендуемую сборку в магазине.")
        ],"dota2"),
        new("Portal 2","portal 2|портал 2|portal2","coop duo solo puzzle","Кооперативная кампания для двоих с пространственными головоломками.","https://steamcommunity.com/app/620/guides/",[
            new("вдвоем|двои|кооп|приглас|друг","Оба игрока запускают Portal 2. В главном меню выберите совместную игру, затем пригласите друга из Steam. У кооператива своя кампания."),
            new("поверхност|поставить портал|головолом","Порталы размещаются на подходящих светлых поверхностях. В кооперативе у каждого игрока своя пара. Отметьте место на стене, чтобы напарник понял, куда поставить портал.")
        ]),
        new("Stardew Valley","stardew valley|stardew|стар дью|стардью","coop solo relaxed build","Выращивайте урожай, рыбачьте и обустраивайте общую ферму.","https://www.stardewvalley.net/multiplayer-troubleshooting-guide/",[
            new("кооп|двои|вдвоем|друг|домик","Для каждого гостя нужен отдельный домик на ферме. Хозяин открывает ферму через Co-op → Host. Друг входит через Co-op → Join по приглашению или коду."),
            new("урожай|посад|семена","Вскопайте землю мотыгой, посадите семена и полейте их. Большинству культур нужен ежедневный полив. Перед покупкой семян проверьте сезон и срок роста.")
        ]),
        new("Rocket League","rocket league|рокет лиг","team sport free duo","Футбол на машинах с короткими матчами и режимом двух игроков в команде.","https://www.rocketleague.com/",[
            new("тренир|управл|начать","Откройте Play → Training → Free Play. Потренируйтесь разворачиваться, вести мяч и переключать камеру мяча. Для игры парой выберите режим 2v2.")
        ]),
        new("Terraria","terraria|террар","coop solo build","Совместное исследование, строительство и снаряжение в двухмерном мире.","https://terraria.wiki.gg/wiki/Guide:Getting_started",[
            new("жиль|дом|комнат","Постройте замкнутую комнату со стенами фона, источником света, столом, стулом и входом. В меню жилья выберите проверку и нажмите на комнату, чтобы увидеть, подходит ли она NPC."),
            new("кооп|друг|вдвоем","На ПК выберите Multiplayer → Host & Play, персонажа и мир. После загрузки пригласите друга через Steam. Для закрытого мира задайте пароль при создании сессии.")
        ]),
        new("VALORANT","valorant|валорант","team shooter free","Командная игра с раундами и уникальными умениями агентов.","https://playvalorant.com/ru-ru/agents/",[
            new("агент|умени|способност","В коллекции агентов прочитайте описание умений. На стрельбище можно опробовать управление и умения, прежде чем выбрать агента для матча.")
        ],"valorant"),
        new("Fortnite","fortnite|фортнайт","free team shooter","В «Нулевой высоте» можно играть командой без строительства.","https://www.fortnite.com/",[
            new("без строитель|без строй|нулев|zero build","В меню выбора режима найдите Zero Build («Нулевая высота»). Выберите формат отряда и пригласите друзей до начала поиска матча.")
        ],"fortnite"),
        new("PUBG: BATTLEGROUNDS","pubg|пабг","free team shooter","Королевская битва для одиночных игроков, пар и отрядов.","https://pubg.com/",[
            new("тренир|начать|учеб","Выберите тренировочный режим в лобби. Там можно познакомиться с управлением, транспортом и настройками до обычного матча.")
        ],"pubg"),
        new("League of Legends","league of legends|лига легенд|лол","free team strategy","Команды по пять игроков соревнуются на карте с тремя линиями.","https://www.leagueoflegends.com/ru-ru/how-to-play/",[
            new("чемпион|тренир|начать","В клиенте откройте тренировочный инструмент и выберите чемпиона. Попробуйте способности и посмотрите их описания перед игрой в команде.")
        ],"lol"),
        new("Apex Legends","apex legends|apex|апекс","free team shooter","Командная королевская битва с персонажами разных классов.","https://www.ea.com/games/apex-legends",[
            new("персонаж|легенд|тренир|начать","Выберите стрельбище в лобби. Переключайте легенд и пробуйте их способности, чтобы подобрать удобную роль в отряде.")
        ])
    ];
    static readonly (string Tag,string Terms)[] Preferences=[
        ("coop","кооп|co op|совместн|с другом|с друзьями"),("duo","строго на двоих|только на двоих|ровно вдвоем"),
        ("solo","одиноч|одному|соло"),("relaxed","спокойн|расслаб|уютн"),("build","строит|строитель|крафт"),
        ("puzzle","головолом|пазл"),("strategy","стратег"),("sport","спорт|футбол"),("shooter","шутер"),("free","бесплат"),
        ("team","соревнов|командн")
    ];
    static string Normalize(string s)=>Regex.Replace(s.ToLowerInvariant().Replace('ё','е'),@"[^\p{L}\p{Nd}]+"," ").Trim();
    static bool Has(string s,string terms)=>terms.Split('|').Any(t=>s.Contains(t,StringComparison.Ordinal));
    static bool Preference(string s,(string Tag,string Terms) p)=>
        (" "+s+" ").Contains(" "+p.Tag+" ",StringComparison.Ordinal)||Has(s,p.Terms);
    // Only project an unambiguous local layout. Do not expose a path or infer playability.
    const string VodkaTitle="Grand Theft Auto VI (VODKA)";
    internal static InstalledGame? VodkaCandidate(LocalGameFiles.Installation[] local)=>
        local is [{Game:{Length:>0}}]?new(VodkaTitle,"VODKA"):null;
    const string VodkaNotice=VodkaTitle+" · найдены файлы, установка требует проверки";
    static bool HasVodka(InstalledGame[]? inventory)=>inventory?.Any(i=>
        i.Launcher=="VODKA"&&i.Name==VodkaTitle)==true;
    static Game? Named(string s)=>Games.FirstOrDefault(g=>g.Aliases.Split('|').Any(alias=>(" "+s+" ").Contains(" "+alias+" ",StringComparison.Ordinal)||
        alias.Length>=5&&alias.All(c=>c>127)&&s.Split(' ').Any(word=>word.StartsWith(alias,StringComparison.Ordinal))));
    internal static Reply Recommend(string s,InstalledGame[]? inventory=null){
        s=Normalize(s);
        var excluded=new HashSet<string>();
        foreach(var pref in Preferences){
            var terms=string.Join("|",pref.Terms.Split('|').Select(Regex.Escape));
            var pattern=@"\b(?:без|кроме|не(?: хочу| люблю)?(?: (?:по)?играть)?(?: в)?) +(?:"+
                pref.Tag+@"\b|(?:"+terms+@")\p{L}*)";
            s=Regex.Replace(s,pattern,_=>{excluded.Add(pref.Tag);return " ";});
        }
        var tags=Preferences.Where(p=>Preference(s,p)).Select(p=>p.Tag).ToList();
        bool pair=Has(s,"вдвоем|на двоих|2 игрок|двух игрок");
        var choices=Games.Where(g=>{
            var supported=g.Tags.Split(' ');
            return tags.All(supported.Contains)&&!excluded.Any(supported.Contains)&&(!pair||supported.Contains("coop")||supported.Contains("duo"));
        }).ToArray();
        if(choices.Length==0)return new("В справочнике нет игры под все эти условия. Попробуйте указать один жанр или только число игроков.");
        if(tags.Count==0&&!pair&&excluded.Count==0)
            choices=new[]{Games[3],Games[4],Games[1]}.Concat(choices).Distinct().ToArray();
        choices=choices.OrderBy(g=>GuestGameAvailability.Rank(g,inventory)).ToArray();
        var lines=choices.Where(g=>GuestGameAvailability.Rank(g,inventory)==0).Select(Describe).ToList();
        if(tags.Count==0&&!pair&&excluded.Count==0&&inventory!=null){
            foreach(var item in inventory.Where(i=>i.Launcher is "Steam" or "Epic Games"&&i.ProductId!=null)
                .Where(i=>!i.Name.Contains("Redistributable",StringComparison.OrdinalIgnoreCase)&&!i.Name.Contains(" SDK",StringComparison.OrdinalIgnoreCase)&&!i.Name.EndsWith(" Server",StringComparison.OrdinalIgnoreCase))
                .Where(i=>!Games.Any(g=>g.Title.Equals(i.Name,StringComparison.OrdinalIgnoreCase)))
                .DistinctBy(i=>i.Name,StringComparer.OrdinalIgnoreCase)){
                lines.Add(item.Name+" · Обнаружена на этом ПК ("+item.Launcher+")");
            }
            if(HasVodka(inventory))lines.Add(VodkaNotice);
        }
        lines.AddRange(choices.Where(g=>GuestGameAvailability.Rank(g,inventory)>0).Select(Describe));
        return new(string.Join("\n\n",lines.Take(3)));
        string Describe(Game g)=>g.Title+" · "+GuestGameAvailability.Label(GuestGameAvailability.Rank(g,inventory),inventory)+"\n"+g.Pitch;
    }
    internal static Reply? Answer(string question,Game? selected=null,InstalledGame[]? inventory=null){
        if(string.IsNullOrWhiteSpace(question)||question.Length>500||GuestPrompt.IsInternal(question))return null;
        var q=Normalize(question);
        if(IsRecommendation(question))return Recommend(q,inventory);
        var game=Named(q)??selected;

        if(game==null){
            var implied=Games.SelectMany(g=>g.Topics.Select(t=>(g,t))).Where(x=>Has(q,x.t.Words)).ToArray();
            if(implied.Length==1&&Has(q,"как сделать|как создать|как скрафтить|как построить"))game=implied[0].g;
            if(game==null)return null;
        }
        var topic=game.Topics.FirstOrDefault(t=>Has(q,t.Words));
        if(topic!=null)return new(game.Title+" · "+topic.Answer,game);
        if(game.Profile!=null&&GuestGameHubCatalog.Find(game.Profile) is {} profile){
            var tip=Has(q,"мыш|чувствительн|dpi")?profile.Mouse:Has(q,"экран|разрешен|график")?profile.Display:Has(q,"настройк|клавиш")?profile.Settings:null;
            if(tip!=null)return new(game.Title+" · "+tip,game);
        }
        if(q.Length>0&&!game.Aliases.Split('|').Contains(q)&&!Has(q,"расскажи|что за игра|как играть"))
            return new("Для этого вопроса по "+game.Title+" в справочнике пока нет точной подсказки. Откройте гайды в Game Hub или напишите «Найди гайд по "+game.Title+"» и уточните тему.",game);
        return new(game.Title+" — "+game.Pitch+"\n\n"+game.Topics[0].Answer,game);
    }

    internal static bool WantsInventory(string question)=>Has(Normalize(question),"какие игры установлены|какие игры есть|что установлено из игр|покажи установленные игры|список установленных игр");
    internal static string ListInstalled(InstalledGame[]? inventory){
        if(inventory==null)return "Список игр на этом ПК временно недоступен.";
        var names=inventory.Where(i=>GameEvidence.Manifest(i)||i.Launcher=="Файлы клиента"&&i.Evidence is null).Select(i=>i.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Take(40).ToArray();
        var text=names.Length==0?"":"Обнаружено на этом ПК:\n"+string.Join("\n",names);
        if(HasVodka(inventory))return text.Length==0?VodkaNotice:text+"\n\n"+VodkaNotice;
        return text.Length==0?"В проверенных библиотеках установленные игры не обнаружены.":text;
    }
    internal static bool IsRecommendation(string question){
        var q=Normalize(question);
        if(question.TrimStart().StartsWith('#')&&q.Length>0&&q.Split(' ').All(t=>Preferences.Any(p=>Preference(t,p))))return true;
        return Has(q,"во что поиграть|во что можно поиграть|что посоветуешь из игр|что поиграть|что сыграть|какую игру|подбери игру|подберите игру|порекомендуй игру|посоветуй игру|посоветуй игры|игра на двоих")||
            Has(q,"посоветуй|порекомендуй|подбери")&&Preferences.Any(p=>Preference(q,p));
    }
    internal static void SelfTest(){
        var files=new LocalGameFiles.Installation("launcher","engine","game");
        if(VodkaCandidate([files,files])!=null||
           VodkaCandidate([files with{Game=null}])!=null||
           VodkaCandidate([files]) is not {} candidate||
           ListInstalled([candidate])!=VodkaNotice||!Recommend("во что поиграть",[candidate]).Text.StartsWith(VodkaNotice))
            throw new Exception("VODKA inventory candidate");
        if(Recommend("не хочу играть в шутеры").Text.Contains("Counter-Strike")||
           Recommend("без #shooter").Text.Contains("Counter-Strike")||
           Answer("#free #strategy")?.Text.StartsWith("Dota 2")!=true||
           Answer("Посоветуй #sport")?.Text.StartsWith("Rocket League")!=true||
           Recommend("#puzzle").Text.Contains("Stardew Valley")||
           !Recommend("одиночный шутер").Text.Contains("нет игры"))
            throw new Exception("Guest game tags and exclusions");
        var installed=new InstalledGame[]{new("Terraria","Steam",ProductId:"105600"),new("Portal 2","Локальная папка (кандидат)"),new("Dota 2","Steam",ProductId:"999")};
        if(!Recommend("во что поиграть",installed).Text.StartsWith("Terraria · Обнаружена")||
            GuestGameAvailability.Rank(Games[2],installed)!=2||GuestGameAvailability.Rank(Games[3],installed)!=1)throw new Exception("Local game recommendation priority");
        if(Answer("Как сделать верстак в Майнкрафте?")?.Text.Contains("2×2")!=true||
            Answer("Как тренироваться в CS2?")?.Source?.Profile!="cs2"||
            Answer("Посоветуй кооперативную головоломку на двоих")?.Text.Contains("Portal 2")!=true||
            Recommend("бесплатный спорт").Text.Contains("Rocket League")!=true||
            Recommend("без шутеров").Text.Contains("Counter-Strike")||Answer("Как работают бонусы?")!=null||
            Answer("Как собрать велосипед?",Games[1])?.Text.Contains("нет точной")!=true||
            Games.Any(g=>!Uri.TryCreate(g.Url,UriKind.Absolute,out var uri)||uri.Scheme!="https"))throw new InvalidOperationException("Guest game library contract");
    }
}
