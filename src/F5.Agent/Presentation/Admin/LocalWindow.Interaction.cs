using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Portal = F5.AgentInternal.GuestPortalUi;

namespace F5.AgentInternal;

internal sealed partial class LocalWindow {
    internal readonly InteractionLayer interactionLayer=new();
    internal bool InteractionOpen=>interactionLayer.IsVisible;
    internal void DismissInteraction()=>interactionLayer.DismissTop();
    internal void DismissAllInteractions()=>interactionLayer.DismissAll();
    internal void FinishInteraction(Control content,bool accepted=true)=>interactionLayer.Finish(content,accepted);
    internal Task<bool> ShowInteractionAsync(string title,Control content,Control? focus=null,CancellationToken cancel=default,bool wide=false,bool dismissOnDeactivate=true)
        =>exiting||!desktopAvailable?Task.FromResult(false):interactionLayer.ShowAsync(title,content,focus,cancel,wide,dismissOnDeactivate);
}

// One layer per host. A confirmation may cover the editor without detaching it.
// Ending a parent operation always rejects its outstanding child prompts first.
internal sealed class InteractionLayer : Grid {
    sealed class Sheet(Control content,Border card,IInputElement? previous,bool dismissOnDeactivate,CancellationToken cancel){
        internal readonly Control Content=content;
        internal readonly Border Card=card;
        internal readonly IInputElement? Previous=previous;
        internal readonly bool DismissOnDeactivate=dismissOnDeactivate;
        internal readonly CancellationToken Cancel=cancel;
        internal readonly TaskCompletionSource<bool> Done=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationTokenRegistration Registration;
    }
    readonly List<Sheet> sheets=[];
    readonly List<IDisposable> blockers=[];
    Window? owner;
    bool clearing;

    internal InteractionLayer(){
        IsVisible=false;
        Background=Brush.Parse("#B008090E");
        KeyboardNavigation.SetTabNavigation(this,KeyboardNavigationMode.Cycle);
        AddHandler(KeyDownEvent,(_,e)=>{
            if(e.Key!=Key.Escape||e.Handled)return;
            e.Handled=true;DismissTop();
        },RoutingStrategies.Tunnel);
        DetachedFromVisualTree+=(_,_)=>DismissAll();
    }

    internal bool Current(Control content)=>sheets.Count!=0&&ReferenceEquals(sheets[^1].Content,content);
    internal Task<bool> ShowAsync(string title,Control content,Control? focus=null,CancellationToken cancel=default,bool wide=false,bool dismissOnDeactivate=true){
        Dispatcher.UIThread.VerifyAccess();
        if(clearing||cancel.IsCancellationRequested||Parent is not Panel host||TopLevel.GetTopLevel(this) is not Window { IsVisible:true } window||
            window.WindowState==WindowState.Minimized||content.Parent!=null)return Task.FromResult(false);
        var heading=Portal.Text(title,20,strong:true);
        heading.VerticalAlignment=VerticalAlignment.Center;
        var close=Portal.Button("×",quiet:true);
        close.FontSize=22;close.Width=36;close.Padding=new(0);close.Background=Portal.Field;close.Foreground=Portal.Muted;
        AutomationProperties.SetName(close,"Закрыть");
        ToolTip.SetTip(close,"Закрыть · Esc");
        Grid.SetColumn(close,1);
        var header=new Grid{ColumnDefinitions=new("*,Auto"),ColumnSpacing=12,Children={heading,close}};
        Control body=wide?content:new ScrollViewer{Content=content,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        Grid.SetRow(body,1);
        var panel=new Grid{RowDefinitions=new("Auto,*"),RowSpacing=16,Children={header,body}};
        var card=new Border{
            Child=panel,Padding=wide?new(14):new(22,18),Margin=new(12),
            Background=Portal.Panel,BorderBrush=Portal.Field,BorderThickness=new(1),
            CornerRadius=new(18),ClipToBounds=true,
            MaxWidth=wide?double.PositiveInfinity:560,
            VerticalAlignment=wide?VerticalAlignment.Stretch:VerticalAlignment.Center
        };
        AutomationProperties.SetName(card,title);
        var sheet=new Sheet(content,card,window.FocusManager?.GetFocusedElement(),dismissOnDeactivate,cancel);
        close.Click+=(_,_)=>End(sheet,false);
        if(sheets.Count==0){
            owner=window;
            owner.Deactivated+=OnDeactivate;
            owner.PropertyChanged+=OnOwnerChanged;
            // Keep the underlying IsEnabled values live, including an expired PIN session.
            foreach(var child in host.Children)
                if(child!=this&&child.SetValue(IsEnabledProperty,false,BindingPriority.Animation) is {} block)blockers.Add(block);
        }else sheets[^1].Card.IsVisible=false;
        sheets.Add(sheet);
        IsVisible=true;Children.Add(card);
        if(cancel.CanBeCanceled)sheet.Registration=cancel.Register(()=>Dispatcher.UIThread.Post(()=>End(sheet,false)));
        Dispatcher.UIThread.Post(()=>{
            if(!Current(content)||cancel.IsCancellationRequested)return;
            // A newly visible overlay can inherit the hidden grid's zero-height text measure.
            foreach(var text in card.GetVisualDescendants().OfType<TextBlock>())
                if(text.IsEffectivelyVisible&&text.Bounds.Height==0&&!string.IsNullOrEmpty(text.Text))text.InvalidateMeasure();
            if(window.IsActive&&focus?.Focus()!=true)close.Focus();
        },DispatcherPriority.Input);
        return sheet.Done.Task;
    }

    void OnOwnerChanged(object? sender,AvaloniaPropertyChangedEventArgs e){
        if(owner!=null&&(e.Property==IsVisibleProperty||e.Property==Window.WindowStateProperty)&&
           (!owner.IsVisible||owner.WindowState==WindowState.Minimized))DismissAll();
    }
    void OnDeactivate(object? sender,EventArgs e){
        if(sheets.Find(s=>s.DismissOnDeactivate) is {} sheet)End(sheet,false);
    }
    internal void DismissAll(){if(sheets.Count>0)End(sheets[0],false);}
    internal void DismissTop(){if(sheets.Count>0)End(sheets[^1],false);}
    internal void Finish(Control content,bool accepted){
        if(sheets.Find(s=>ReferenceEquals(s.Content,content)) is {} sheet)End(sheet,accepted);
    }
    void End(Sheet target,bool accepted){
        int index=sheets.IndexOf(target);
        if(clearing||index<0)return;
        clearing=true;
        try{
            var window=owner;
            while(sheets.Count>index){
                var sheet=sheets[^1];sheets.RemoveAt(sheets.Count-1);
                sheet.Registration.Dispose();
                Children.Remove(sheet.Card);
                if(sheet.Content.Parent is ScrollViewer view)view.Content=null;
                else if(sheet.Content.Parent is Grid grid)grid.Children.Remove(sheet.Content);
                sheet.Done.TrySetResult(sheet==target&&accepted&&!sheet.Cancel.IsCancellationRequested);
            }
            if(sheets.Count>0)sheets[^1].Card.IsVisible=true;
            else{
                IsVisible=false;
                foreach(var block in blockers)block.Dispose();
                blockers.Clear();
                if(window!=null){window.Deactivated-=OnDeactivate;window.PropertyChanged-=OnOwnerChanged;}
                owner=null;
            }
            if(window?.IsActive==true&&window.IsVisible&&target.Previous is Control previous&&
                previous.IsEffectivelyVisible&&previous.IsEffectivelyEnabled&&TopLevel.GetTopLevel(previous)==window)previous.Focus();
        }finally{clearing=false;}
    }

    internal Task<bool> Message(string message,bool confirm){
        var body=new StackPanel{Spacing=20};
        body.Children.Add(Portal.Text(message,15));
        var accept=Portal.Button(confirm?"Подтвердить":"Понятно",primary:true);
        accept.Click+=(_,_)=>Finish(body,true);
        var decline=Portal.Button("Отмена");
        decline.Click+=(_,_)=>Finish(body,false);
        if(confirm){
            Grid.SetColumn(accept,1);
            body.Children.Add(new Grid{ColumnDefinitions=new("*,*"),ColumnSpacing=10,Children={decline,accept}});
        }else body.Children.Add(accept);
        return ShowAsync(confirm?"Подтверждение":"Сообщение",body,confirm?decline:accept);
    }
}
