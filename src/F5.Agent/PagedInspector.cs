using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using F5.Shared;
using System.Globalization;
using Control = Avalonia.Controls.Control;
using Button = Avalonia.Controls.Button;
using TextBox = Avalonia.Controls.TextBox;
using ComboBox = Avalonia.Controls.ComboBox;
using ListBox = Avalonia.Controls.ListBox;
using Orientation = Avalonia.Layout.Orientation;

namespace F5.AgentInternal;

// A filtered view never changes the source snapshot. The selected object is resolved from the visible page.
internal sealed record InspectorItem(string Name,string Group,string State,string Description);
internal static class InspectorQuery {
    internal record Page<T>(T[] Items,int Total,int Index,int Pages);
    internal static Page<T> Read<T>(IEnumerable<T> source,Func<T,string> searchable,Func<T,string> name,Func<T,bool> filter,string? query,int order,Func<T,long>? metric,int index,int size){
        size=Math.Clamp(size,1,100);
        var q=(query??"").Trim();
        var rows=source.Where(x=>filter(x)&&(q.Length==0||searchable(x).Contains(q,StringComparison.OrdinalIgnoreCase)));
        var comparer=StringComparer.Create(CultureInfo.GetCultureInfo("ru-RU"),true);
        rows=order switch{1=>rows.OrderBy(name,comparer),2=>rows.OrderByDescending(name,comparer),3 when metric!=null=>rows.OrderByDescending(metric).ThenBy(name,comparer),4 when metric!=null=>rows.OrderBy(metric).ThenBy(name,comparer),_=>rows};
        var all=rows.ToArray();var pages=Math.Max(1,(all.Length+size-1)/size);index=Math.Clamp(index,0,pages-1);
        return new(all.Skip(index*size).Take(size).ToArray(),all.Length,index,pages);
    }
    internal static void SelfTest(){
        var rows=Enumerable.Range(1,105).Select(i=>new LiveProcess(i,"Process "+i,"1",i*1024L,i%2==0)).ToArray();
        Page<LiveProcess> Q(string query,int order,int page,int size,bool close=false)=>Read(rows,x=>$"{x.Name} {x.Pid}",x=>x.Name,x=>!close||x.CanClose,query,order,x=>x.MemoryBytes,page,size);
        if(Q("",3,0,25).Items[0].Pid!=105||Q("",4,4,25).Items.Length!=5||Q("",4,99,25).Index!=4||Q("105",0,0,25).Items.Single().Pid!=105||Q("not found",0,10,25).Total!=0||Q("",0,0,100,true).Total!=52||rows[0].Pid!=1)throw new InvalidOperationException("Inspector filtering, sorting or paging failed");
        Console.WriteLine("PASS: inspector filtering, numeric ordering, page clamp and source preservation");
    }
}
internal sealed class PagedInspector<T> where T:class {
    readonly Func<T,string> name,description,group,searchable;
    readonly Func<T,long>? metric;
    readonly TextBox query=new(){Watermark="Поиск по списку",MinWidth=150,MinHeight=38};
    readonly ComboBox filter=new(){MinWidth=130,MinHeight=38},sort=new(){MinWidth=130,MinHeight=38},size=new(){MinWidth=80,MinHeight=38};
    readonly ListBox list=new(){MinHeight=95,MaxHeight=310};
    readonly TextBlock info=new(){Foreground=Brush.Parse("#A9A4BA"),TextWrapping=TextWrapping.Wrap};
    readonly Button prev=Ui.Button("Назад"),next=Ui.Button("Далее");
    T[] source=[],shown=[];int index;bool updating;
    internal Control View {get;}
    internal T? Selected=>list.SelectedIndex>=0&&list.SelectedIndex<shown.Length?shown[list.SelectedIndex]:null;
    internal event Action? SelectionChanged;
    internal PagedInspector(Func<T,string> name,Func<T,string> description,Func<T,string> group,Func<T,string>? searchable=null,Func<T,long>? metric=null,string metricLabel="Значение"){
        this.name=name;this.description=description;this.group=group;this.searchable=searchable??description;this.metric=metric;
        filter.ItemsSource=new[]{"Все категории"};filter.SelectedIndex=0;
        var order=new List<string>{"Исходный порядок","Название А–Я","Название Я–А"};if(metric!=null){order.Add(metricLabel+" ↓");order.Add(metricLabel+" ↑");}sort.ItemsSource=order;sort.SelectedIndex=0;
        size.ItemsSource=new[]{"10","25","50","100"};size.SelectedIndex=1;
        var controls=new WrapPanel{Orientation=Orientation.Horizontal};foreach(var control in new Control[]{query,filter,sort}){control.Margin=new Thickness(0,0,6,6);controls.Children.Add(control);}
        var bottom=new WrapPanel{Orientation=Orientation.Horizontal};bottom.Children.Add(prev);bottom.Children.Add(next);size.Margin=new Thickness(0,0,6,6);bottom.Children.Add(size);
        var panel=new StackPanel{Spacing=8};panel.Children.Add(controls);panel.Children.Add(list);panel.Children.Add(info);panel.Children.Add(bottom);
        View=new Border{Background=Brush.Parse("#1B1A2A"),BorderBrush=Brush.Parse("#38334B"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(14),Padding=new Thickness(12),Child=panel};
        query.TextChanged+=(_,_)=>Changed();filter.SelectionChanged+=(_,_)=>Changed();sort.SelectionChanged+=(_,_)=>Changed();size.SelectionChanged+=(_,_)=>Changed();
        list.SelectionChanged+=(_,_)=>SelectionChanged?.Invoke();prev.Click+=(_,_)=>{index--;Render();};next.Click+=(_,_)=>{index++;Render();};Render();
    }
    void Changed(){if(updating)return;index=0;Render();}
    internal void SetItems(IEnumerable<T> items){
        source=items.ToArray();var current=filter.SelectedItem as string;updating=true;
        var categories=new[]{"Все категории"}.Concat(source.Select(group).Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase)).ToArray();
        filter.ItemsSource=categories;filter.SelectedIndex=Math.Max(0,Array.IndexOf(categories,current));updating=false;Render();
    }
    internal void Clear(){updating=true;query.Text="";sort.SelectedIndex=0;filter.SelectedIndex=0;index=0;updating=false;SetItems([]);}
    void Render(){
        var selected=filter.SelectedIndex>0?filter.SelectedItem as string:null;
        var pageSize=int.TryParse(size.SelectedItem as string,out var n)?n:25;
        var result=InspectorQuery.Read(source,searchable,name,x=>selected==null||string.Equals(group(x),selected,StringComparison.OrdinalIgnoreCase),query.Text,sort.SelectedIndex,metric,index,pageSize);
        index=result.Index;list.SelectedIndex=-1;shown=result.Items;list.ItemsSource=shown.Select(description).ToArray();
        info.Text=result.Total==0?(source.Length==0?"Нет данных":"Нет совпадений")+" · всего "+source.Length:$"{index*pageSize+1}–{index*pageSize+shown.Length} из {result.Total} · страница {index+1}/{result.Pages} · всего {source.Length}";
        prev.IsEnabled=index>0;next.IsEnabled=index+1<result.Pages;SelectionChanged?.Invoke();
    }
}
