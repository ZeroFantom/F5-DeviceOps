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
    Button BuildShortcuts(TextBox input,ChatLog log,bool administrator,Grid body,Grid conversation,Button approval){
        var toggle=Portal.Button("Быстрые действия");
        toggle.Foreground=Portal.Accent;toggle.MinHeight=34;
        var tabs=new Grid{ColumnDefinitions=new(administrator?"*":"*,*,*,*"),ColumnSpacing=4};
        var choicesView=new ScrollViewer{HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        var menu=new Grid{IsVisible=false,RowDefinitions=new("Auto,*"),RowSpacing=9,Children={tabs,choicesView}};
        Grid.SetRow(choicesView,1);
        AutomationProperties.SetName(menu,"Быстрые действия");
        conversation.Children.Add(menu);
        var pages=new List<Grid>();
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
        void Group(string heading,params (string Icon,string Name,Action Run)[] choices){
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
                tile.Click+=(_,_)=>{
                    if(!menu.IsVisible||approval.IsVisible||!ChatAvailable||!expanded||
                        !ReferenceEquals(history,log)||!ReferenceEquals(question,input))return;
                    Show(false);input.Focus();choice.Run();
                };
                return tile;
            }).ToArray();
            pages.Add(NeonUi.AdaptiveGrid(255,tiles));
        }
        if(!administrator){
            Group("В клубе",
                ("Аудио","Позвать администратора",()=>Fill("Позови администратора",true)),
                ("Журнал","Узнать тариф",()=>Fill("Тарифы",true)),
                ("FACEIT","Посчитать бонусы",()=>{Fill("Бонусы: ");log.Add(GuestBonusCalculator.Help);}),
                ("Процессы","Поставить таймер",()=>Fill("Поставь таймер на ")));
            Group("Игры",
                ("Друзья","Мой профиль",OpenGuestAccount),
                ("Настройки","Настройки в Game Hub",()=>{if(AssistantOwner is {} owner)_ = OpenGameHub(owner);}),
                ("Игры","Играть вместе",()=>{Fill("Приглашения",true);log.Add(GameHelp);}),
                ("Сеть","Discord и YouTube",()=>Fill("Включи Zapret",true)));
        }
        Group("На ПК",
            ("Помощник","Что умеет помощник?",()=>Fill("Возможности AI",true)),
            ("Игры","Открыть библиотеку Steam",()=>Fill("В Steam открой библиотеку")),
            ("Браузеры","Найти в интернете",()=>Fill("Найди в интернете поддержку Steam")),
            ("Аудио","Проверить настройки звука",()=>Fill("Изучи окно звука")));
        if(!administrator){
            Group("Ещё",
                ("Обслуживание","Сценарии помощи",()=>Fill("Сценарии помощи",true)),
                ("Комнаты","Предложить идею",()=>Fill("Идея: ")),
                ("Журнал","Правила F5",()=>Open(GuestSources.Rules)),
                ("Браузеры","Сайт LANGAME",()=>Open(GuestSources.Langame)),
                ("PIN","Вход администратора",()=>OpenAdministrator?.Invoke()));
        }
        return toggle;
    }
}
