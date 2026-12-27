using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience {
    // Capture the author at the call site. Text pasted into a question or received from
    // the model (even a whole paragraph beginning with "Вы:") cannot create another author.
    sealed record ChatLine(bool Mine,string Body);
    sealed class ChatLog {
        readonly StackPanel feed=new(){Spacing=9};
        readonly List<ChatLine> lines=[];
        internal readonly ScrollViewer Scroll;
        readonly bool floating;
        int total;
        double BubbleWidth=>Math.Clamp(feed.Bounds.Width*.78,248,690);
        internal ChatLog(bool floating){
            this.floating=floating;
            Scroll=new ScrollViewer{Content=feed,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
            AutomationProperties.SetName(Scroll,"История разговора");
            feed.SizeChanged+=(_,e)=>{
                if(e.PreviousSize.Width==e.NewSize.Width)return;
                foreach(var bubble in feed.Children)bubble.MaxWidth=BubbleWidth;
            };
            // Keep the newest reply in view on resize unless the player scrolled up.
            Scroll.ScrollChanged+=(_,e)=>{
                if(e.ViewportDelta.Y==0)return;
                var before=Scroll.Extent.Height-e.ExtentDelta.Y-(Scroll.Viewport.Height-e.ViewportDelta.Y)
                    -(Scroll.Offset.Y-e.OffsetDelta.Y);
                if(before<24)Scroll.ScrollToEnd();
            };
        }
        internal ChatLine[] Snapshot()=>lines.ToArray();
        internal void Clear(){
            lines.Clear();feed.Children.Clear();total=0;
        }
        internal void Add(string message,bool mine=false){
            if(string.IsNullOrWhiteSpace(message))return;
            var follow=mine||Scroll.Extent.Height-Scroll.Offset.Y-Scroll.Viewport.Height<32;
            if(message.Length>8000)message=message[^8000..];
            while(total+message.Length>8000){
                total-=lines[0].Body.Length;lines.RemoveAt(0);feed.Children.RemoveAt(0);
            }
            var line=new ChatLine(mine,message);
            lines.Add(line);total+=message.Length;
            feed.Children.Add(Bubble(line));
            if(follow)Dispatcher.UIThread.Post(()=>{
                if(Scroll.IsEffectivelyVisible)Scroll.ScrollToEnd();
            },DispatcherPriority.Loaded);
        }
        Border Bubble(ChatLine line){
            var author=line.Mine?"Вы":"Помощник F5";
            var label=GuestPortalUi.Text(author,12,line.Mine?NeonUi.Violet:NeonUi.Cyan,true);
            var content=new SelectableTextBlock{
                Text=DisplayText(line.Body),TextWrapping=TextWrapping.Wrap,
                FontSize=floating?14:15,LineHeight=floating?19:21,Foreground=NeonUi.Ink,Focusable=true
            };
            AutomationProperties.SetName(content,author+" · "+line.Body);
            var inset=floating?12:24;
            return new Border{
                MaxWidth=BubbleWidth,Child=new StackPanel{Spacing=3,Children={label,content}},
                HorizontalAlignment=line.Mine?HorizontalAlignment.Right:HorizontalAlignment.Left,
                Margin=line.Mine?new(inset,0,12,0):new(0,0,inset,0),Padding=new(14,9),
                Background=line.Mine?NeonUi.Gradient("#4C3A78","#3B3060"):NeonUi.Gradient("#202431","#1C202A"),
                CornerRadius=line.Mine?new(16,16,5,16):new(16,16,16,5)
            };
        }
        // Avalonia 11 can repeatedly measure an empty wrapping paragraph.
        internal static string DisplayText(string text)=>text.Length==0?"":
            string.Join("\n",text.ReplaceLineEndings("\n").Split('\n').Select(line=>line.Length==0?" ":line));
    }
}
