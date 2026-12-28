using F5.Shared;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Portal=F5.AgentInternal.GuestPortalUi;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience {
    readonly record struct Shortcut(string Icon,string Name,Action Run,bool Direct=false);
    Button BuildShortcuts(TextBox input,ChatLog log,bool administrator,Grid body,Grid conversation,Button approval,out Action refresh){
        var toggle=Portal.Button("Быстрые действия");
        toggle.Foreground=Portal.Accent;toggle.MinHeight=34;
        var tabs=new Grid{ColumnDefinitions=new(administrator?"*":"*,*,*,*"),ColumnSpacing=4};
        var choicesView=new ScrollViewer{HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        var menu=new Grid{IsVisible=false,RowDefinitions=new("Auto,*"),RowSpacing=9,Children={tabs,choicesView}};
        Grid.SetRow(choicesView,1);
        AutomationProperties.SetName(menu,"Быстрые действия");
        conversation.Children.Add(menu);
        var pages=new List<Grid>();
        var assistantTiles=new List<(Button Tile,TextBlock Label,string Name)>();
        bool AssistantFree()=>!unloading&&!manualPaused&&!working&&!preparing;
        refresh=()=>{
            bool free=AssistantFree();
            toggle.IsEnabled=enabled&&(!administrator||free);
            string reason=manualPaused?"Включите помощника":"Помощник занят";
            foreach(var (tile,label,name) in assistantTiles){
                tile.IsEnabled=free;
                label.Text=free?name:name+"\n"+reason;
                AutomationProperties.SetHelpText(tile,free?"":reason);
            }
        };
        void Select(int index){
            for(int i=0;i<tabs.Children.Count;i++){
                var tab=(Button)tabs.Children[i];
                tab.Background=i==index?NeonUi.Selected():Brushes.Transparent;
                tab.Foreground=i==index?Portal.Accent:Portal.Muted;
                AutomationProperties.SetHelpText(tab,i==index?"Выбрано":"");
            }
            choicesView.Content=pages[index];
            choicesView.ScrollToHome();
        }
        void Show(bool open){
            menu.IsVisible=open;
            log.Scroll.IsVisible=!open;
            toggle.Content=open?"К чату":body.Bounds.Width<455?"Действия":"Быстрые действия";
            if(open){
                Select(0);
                tabs.Children[0].Focus(NavigationMethod.Tab);
            }
        }
        toggle.Click+=(_,_)=>{
            if(!ReferenceEquals(history,log)||approval.IsVisible)return;
            Show(!menu.IsVisible);
            if(!menu.IsVisible)input.Focus();
        };
        body.KeyDown+=(_,e)=>{
            if(e.Key==Key.Escape&&menu.IsVisible){
                Show(false);toggle.Focus(NavigationMethod.Tab);e.Handled=true;
            }
        };
        toggle.PropertyChanged+=(_,e)=>{
            if(e.Property==Control.IsEnabledProperty&&!toggle.IsEnabled&&menu.IsVisible)Show(false);
        };
        input.GotFocus+=(_,_)=>{if(menu.IsVisible)Show(false);};
        approval.PropertyChanged+=(_,e)=>{
            if(e.Property!=Control.IsVisibleProperty)return;
            toggle.IsVisible=!approval.IsVisible;
            if(approval.IsVisible)Show(false);
        };
        void Fill(string query,bool submit=false){
            input.Text=query;input.CaretIndex=query.Length;input.Focus();
            if(submit)_ = Ask();
        }
        void Group(string heading,params Shortcut[] choices){
            var tab=Portal.Button(heading,quiet:true);
            tab.Padding=new(2,4);tab.FontSize=13;
            var index=pages.Count;
            tab.Click+=(_,_)=>Select(index);
            Grid.SetColumn(tab,index);tabs.Children.Add(tab);
            var tiles=choices.Select(choice=>{
                var tile=Portal.Button(choice.Name);
                var label=Portal.Text(choice.Name,13,strong:true);
                label.VerticalAlignment=VerticalAlignment.Center;
                tile.Content=NeonUi.IconLabel(choice.Icon,label);
                tile.Padding=new(10,8);tile.MinHeight=46;
                tile.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                AutomationProperties.SetName(tile,choice.Name);
                if(!choice.Direct)assistantTiles.Add((tile,label,choice.Name));
                tile.Click+=(_,_)=>{
                    if(!menu.IsVisible||approval.IsVisible||!ChatAvailable||!expanded||(!choice.Direct&&!AssistantFree())||
                        !ReferenceEquals(history,log)||!ReferenceEquals(question,input))return;
                    Show(false);input.Focus();choice.Run();
                };
                return tile;
            }).ToArray();
            pages.Add(NeonUi.AdaptiveGrid(255,tiles));
        }
        if(!administrator){
            Group("В клубе",
                new("Аудио","Позвать администратора",()=>Fill("Позови администратора",true)),
                new("Журнал","Узнать тариф",()=>Fill("Тарифы",true)),
                new("FACEIT","Посчитать бонусы",()=>{Fill("Бонусы: ");log.Add(GuestBonusCalculator.Help);}),
                new("Процессы","Поставить таймер",()=>Fill("Поставь таймер на "),Direct:true));
            Group("Игры",
                new("Друзья","Мой профиль",OpenGuestAccount,Direct:true),
                new("Настройки","Настройки в Game Hub",()=>{if(AssistantOwner is {} owner)_ = ShowGameHub(owner,openSettings:true);},Direct:true),
                new("Игры","Играть вместе",()=>{Fill("Приглашения",true);log.Add(GameHelp);}),
                new("Сеть","Discord и YouTube",()=>Fill("Включи Zapret",true)));
        }
        Group("На ПК",
            new("Помощник","Что умеет помощник?",()=>Fill("Возможности AI",true)),
            new("Игры","Открыть библиотеку Steam",()=>Fill("В Steam открой библиотеку")),
            new("Браузеры","Найти в интернете",()=>Fill("Найди в интернете поддержку Steam")),
            new("Аудио","Проверить настройки звука",()=>Fill("Изучи окно звука")));
        if(!administrator){
            Group("Ещё",
                new("Обслуживание","Сценарии помощи",()=>Fill("Сценарии помощи",true)),
                new("Комнаты","Предложить идею",()=>Fill("Идея: ")),
                new("Журнал","Правила F5",()=>Open(GuestSources.Rules),Direct:true),
                new("Браузеры","Сайт LANGAME",()=>Open(GuestSources.Langame),Direct:true),
                new("PIN","Вход администратора",()=>OpenAdministrator?.Invoke(),Direct:true));
        }
        return toggle;
    }
}
