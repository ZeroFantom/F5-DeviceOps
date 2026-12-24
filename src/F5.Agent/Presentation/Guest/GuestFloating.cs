using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform;
using System.Runtime.InteropServices;
namespace F5.AgentInternal;

// All calculations use physical screen pixels. DIPs are converted using the destination screen.
internal static class GuestFloating {
    internal record Layout(PixelPoint Button,PixelPoint Open,int Width,int Height,bool Down,bool Right);
    [StructLayout(LayoutKind.Sequential)]struct Cursor {public int X,Y;}
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]static extern bool GetCursorPos(out Cursor cursor);
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")]static extern IntPtr GetStyle64(IntPtr hwnd,int index);
    [DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")]static extern IntPtr SetStyle64(IntPtr hwnd,int index,IntPtr style);
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")]static extern int GetStyle32(IntPtr hwnd,int index);
    [DllImport("user32.dll",EntryPoint="SetWindowLongW")]static extern int SetStyle32(IntPtr hwnd,int index,int style);
    internal static void NoActivate(Window w){
        try{
            var hwnd=w.TryGetPlatformHandle()?.Handle??IntPtr.Zero;if(hwnd==IntPtr.Zero)return;
            const int index=-20, noActivate=0x08000000;
            if(IntPtr.Size==8)SetStyle64(hwnd,index,new IntPtr(GetStyle64(hwnd,index).ToInt64()|noActivate));
            else SetStyle32(hwnd,index,GetStyle32(hwnd,index)|noActivate);
        }catch{/* Non-activation is best effort; foreground watcher remains authoritative. */}
    }
    static PixelPoint CursorAt(Window w,PointerEventArgs e)=>GetCursorPos(out var p)?new(p.X,p.Y):w.PointToScreen(e.GetPosition(w));
    static int Pixels(double dip,double scale)=>Math.Max(1,(int)Math.Ceiling(dip*scale));
    static long Distance(PixelRect r,PixelPoint p){
        long x=p.X<r.X?r.X-(long)p.X:p.X>=r.Right?p.X-(long)r.Right+1:0;
        long y=p.Y<r.Y?r.Y-(long)p.Y:p.Y>=r.Bottom?p.Y-(long)r.Bottom+1:0;
        return x*x+y*y;
    }
    internal static Screen? ScreenAt(Window w,PixelPoint p)=>w.Screens.All.OrderBy(s=>Distance(s.Bounds,p)).FirstOrDefault()??w.Screens.Primary;
    internal static PixelPoint Clamp(PixelRect r,PixelPoint p,int width,int height,int margin=8){
        int left=r.X+Math.Min(margin,Math.Max(0,(r.Width-width)/2)),top=r.Y+Math.Min(margin,Math.Max(0,(r.Height-height)/2));
        int right=Math.Max(left,r.Right-width-(left-r.X)),bottom=Math.Max(top,r.Bottom-height-(top-r.Y));
        return new(Math.Clamp(p.X,left,right),Math.Clamp(p.Y,top,bottom));
    }
    internal static PixelPoint Fit(Window w,PixelPoint p){
        var s=ScreenAt(w,p);return s==null?p:Clamp(s.WorkingArea,p,Pixels(w.Width,s.Scaling),Pixels(w.Height,s.Scaling));
    }
    // Match native resize events to the requested frame, even on a scaled display.
    internal static double FrameDip(double start,double end,double progress,double scale)=>
        Math.Round((start+(end-start)*progress)*scale)/scale;
    internal static Layout Chat(PixelRect area,PixelPoint anchor,int button,int width,int height){
        button=Math.Min(button,Math.Min(area.Width,area.Height));
        width=Math.Max(button,Math.Min(width,Math.Max(button,area.Width-16)));
        height=Math.Max(button,Math.Min(height,Math.Max(button,area.Height-16)));
        var a=Clamp(area,anchor,button,button);
        int below=area.Bottom-a.Y,above=a.Y+button-area.Y;
        int right=area.Right-a.X,left=a.X+button-area.X;
        bool down=below>=height||below>=above,expandRight=right>=width||right>=left;
        var open=Clamp(area,new PixelPoint(expandRight?a.X:a.X+button-width,down?a.Y:a.Y+button-height),width,height);
        return new(a,open,width,height,down,expandRight);
    }
    internal static bool Dismiss(PixelRect[] screens,PixelRect bounds,PixelPoint origin,PixelPoint cursor,int threshold=32){
        if(screens.Length==0)return false;
        // A shared edge between monitors is not a dismissal edge.
        var left=screens.Any(r=>cursor.X>=r.X&&cursor.X<=r.X+4&&cursor.Y>=r.Y&&cursor.Y<r.Bottom&&!screens.Any(t=>Distance(t,new PixelPoint(r.X-5,cursor.Y))==0));
        var right=screens.Any(r=>cursor.X>=r.Right-5&&cursor.X<r.Right&&cursor.Y>=r.Y&&cursor.Y<r.Bottom&&!screens.Any(t=>Distance(t,new PixelPoint(r.Right+4,cursor.Y))==0));
        var top=screens.Any(r=>cursor.Y>=r.Y&&cursor.Y<=r.Y+4&&cursor.X>=r.X&&cursor.X<r.Right&&!screens.Any(t=>Distance(t,new PixelPoint(cursor.X,r.Y-5))==0));
        var bottom=screens.Any(r=>cursor.Y>=r.Bottom-5&&cursor.Y<r.Bottom&&cursor.X>=r.X&&cursor.X<r.Right&&!screens.Any(t=>Distance(t,new PixelPoint(cursor.X,r.Bottom+4))==0));
        long visible=0;foreach(var r in screens){int x=Math.Max(0,Math.Min(r.Right,bounds.Right)-Math.Max(r.X,bounds.X)),y=Math.Max(0,Math.Min(r.Bottom,bounds.Bottom)-Math.Max(r.Y,bounds.Y));visible+=(long)x*y;}
        bool crossed=visible<(long)bounds.Width*bounds.Height;
        return crossed&&(left&&origin.X-cursor.X>=threshold||right&&cursor.X-origin.X>=threshold||top&&origin.Y-cursor.Y>=threshold||bottom&&cursor.Y-origin.Y>=threshold);
    }
    // Capture only the explicitly draggable header, not input fields or close buttons.
    internal static void Drag(Window w,Control grip,Action<PixelPoint> moved,Action? dismiss=null,Action? click=null,Func<bool>? permitted=null){
        IPointer? pointer=null;PixelPoint start=default,initial=default;bool dragging=false;
        grip.PointerPressed+=(_,e)=>{
            if(pointer!=null||permitted?.Invoke()==false||!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed)return;
            pointer=e.Pointer;start=CursorAt(w,e);initial=w.Position;dragging=false;pointer.Capture(grip);e.Handled=true;
        };
        grip.PointerMoved+=(_,e)=>{
            if(pointer!=e.Pointer)return;
            var at=CursorAt(w,e);int dx=at.X-start.X,dy=at.Y-start.Y;
            if(!dragging&&Math.Abs(dx)+Math.Abs(dy)<7)return;
            dragging=true;w.Position=new PixelPoint(initial.X+dx,initial.Y+dy);e.Handled=true;
        };
        grip.PointerReleased+=(_,e)=>{
            if(pointer!=e.Pointer)return;
            var at=CursorAt(w,e);var p=pointer;pointer=null;p.Capture(null);e.Handled=true;
            if(!dragging){click?.Invoke();return;}
            var s=ScreenAt(w,at);var scale=s?.Scaling??1;
            var bounds=new PixelRect(w.Position,new PixelSize(Pixels(w.Width,scale),Pixels(w.Height,scale)));
            if(dismiss!=null&&Dismiss(w.Screens.All.Select(x=>x.Bounds).ToArray(),bounds,start,at,Pixels(32,scale))){dismiss();return;}
            if(s!=null)w.Position=Clamp(s.WorkingArea,w.Position,bounds.Width,bounds.Height);
            moved(w.Position);
        };
        grip.PointerCaptureLost+=(_,_)=>{if(pointer==null)return;pointer=null;if(dragging){w.Position=Fit(w,w.Position);moved(w.Position);}};
    }
    internal static void SelfTest(){
        void Assert(bool ok){if(!ok)throw new InvalidOperationException("Guest floating layout failed");}
        foreach(double scale in new[]{1,1.25,1.5,2}){
            double previous=380;
            for(int i=0;i<=100;i++){
                double width=FrameDip(380,64,1-Math.Pow(1-i/100d,3),scale);
                Assert(width<=previous&&width>=64&&Math.Round(width*scale)==width*scale);
                previous=width;
            }
            Assert(previous==64);
        }
        var area=new PixelRect(0,0,1920,1040);
        var up=Chat(area,new PixelPoint(1840,970),64,380,510);var down=Chat(area,new PixelPoint(20,20),64,380,510);
        Assert(!up.Down&&!up.Right&&up.Open.Y<up.Button.Y&&up.Open.X<up.Button.X);
        Assert(down.Down&&down.Right&&down.Open.Y==down.Button.Y&&down.Open.X==down.Button.X);
        var tiny=Chat(new PixelRect(-800,0,800,400),new PixelPoint(-50,390),64,380,510);
        Assert(tiny.Height<=400&&tiny.Open.X>=-800&&tiny.Open.Y>=0&&tiny.Open.Y+tiny.Height<=400);
        Assert(Dismiss([area],new PixelRect(1880,50,300,120),new PixelPoint(1600,70),new PixelPoint(1919,70)));
        Assert(!Dismiss([area,new PixelRect(1920,0,1920,1040)],new PixelRect(1880,50,300,120),new PixelPoint(1600,70),new PixelPoint(1919,70)));
        Assert(!Dismiss([area],new PixelRect(1700,50,220,120),new PixelPoint(1600,70),new PixelPoint(1919,70)));
        Assert(!Dismiss([area],new PixelRect(1880,50,300,120),new PixelPoint(1910,70),new PixelPoint(1919,70)));
        Console.WriteLine("PASS: floating widget direction, monitor edges, clipping and drag dismissal");
    }
}
