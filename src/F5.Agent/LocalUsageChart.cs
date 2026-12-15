using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using F5.Shared;
namespace F5.AgentInternal;

/// <summary>Наблюдаемые замеры игр и лаунчеров из существующего коллектора, ограниченные по времени и объёму.</summary>
internal sealed class LocalUsageChart : Control {
    readonly Queue<(DateTimeOffset At,double? Cpu,double? Gpu)> samples=new();
    static readonly Pen GridPen=new(Brush.Parse("#303A58"),1),CpuPen=new(NeonUi.Violet,2),GpuPen=new(NeonUi.Cyan,2);
    string? run;long sequence;
    internal LocalUsageChart(){IsVisible=false;}
    internal void Record(UsageSample? usage){
        if(usage==null){samples.Clear();run=null;sequence=0;IsVisible=false;InvalidateVisual();return;}
        if(run!=usage.RunId||sequence+1!=usage.Sequence)samples.Clear();
        run=usage.RunId;sequence=usage.Sequence;
        var resources=usage.Resources??[];
        double? cpu=resources.Length>0&&resources.All(r=>r.CpuPercent.HasValue)?Math.Clamp(resources.Sum(r=>r.CpuPercent!.Value),0,100):null;
        double? gpu=resources.Length>0&&resources.All(r=>r.GpuPercent.HasValue)?Math.Clamp(resources.Max(r=>r.GpuPercent!.Value),0,100):null;
        samples.Enqueue((DateTimeOffset.UtcNow,cpu,gpu));while(samples.Count>90)samples.Dequeue();
        IsVisible=samples.Any(s=>s.Cpu!=null||s.Gpu!=null);
        InvalidateVisual();
    }
    public override void Render(DrawingContext context){
        base.Render(context);var w=Bounds.Width;var h=Bounds.Height;if(w<2||h<2)return;
        foreach(var y in new[]{.1,.35,.6,.85})context.DrawLine(GridPen,new Point(0,h*y),new Point(w,h*y));
        var end=DateTimeOffset.UtcNow;var visible=samples.Where(s=>end-s.At<=TimeSpan.FromMinutes(5)).ToArray();
        void Line(Func<(DateTimeOffset At,double? Cpu,double? Gpu),double?> get,Pen pen){
            Point? previous=null;
            foreach(var s in visible){
                var value=get(s);if(value==null){previous=null;continue;}
                var p=new Point(Math.Clamp(w*(1-(end-s.At).TotalSeconds/300),0,w),h*(.85-.75*value.Value/100));
                if(previous is {} old)context.DrawLine(pen,old,p);else context.DrawLine(pen,p,new Point(Math.Min(w,p.X+2),p.Y));
                previous=p;
            }
        }
        Line(s=>s.Cpu,CpuPen);Line(s=>s.Gpu,GpuPen);
    }
}
