using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using System.Drawing;
using System.Runtime.InteropServices;

namespace F5.AgentInternal;

internal static partial class MsiSettings {
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr hwnd,ref Point point);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd,out ClientBounds bounds);
    [StructLayout(LayoutKind.Sequential)] struct ClientBounds {public int Left,Top,Right,Bottom;}
    [StructLayout(LayoutKind.Sequential)] struct Placement {
        public int Length,Flags,Show;
        public Point Min,Max;
        public ClientBounds Normal;
    }
    [DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr hwnd,ref Placement placement);
    internal static Size WorkingSize(IntPtr hwnd){
        if(!IsIconic(hwnd))return GetClientRect(hwnd,out var area)?new Size(area.Right,area.Bottom):Size.Empty;
        // A minimized WPF window reports the icon area (160x28) but retains its UIA layout.
        var placement=new Placement{Length=Marshal.SizeOf<Placement>()};
        if(!GetWindowPlacement(hwnd,ref placement))return Size.Empty;
        var normal=placement.Normal;
        return new Size(normal.Right-normal.Left,normal.Bottom-normal.Top);
    }
    internal static bool Inside(Point point,Size area)=>point.X is >=0 and <=32767&&point.Y is >=0 and <=32767&&
        point.X<area.Width&&point.Y<area.Height;
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr hwnd,uint msg,IntPtr keys,IntPtr position);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd,int attribute,out int flags,int size);
    // Windows shell cloaks windows on inactive virtual desktops. Never switch desktops.
    static bool ShellHidden(IntPtr hwnd)=>DwmGetWindowAttribute(hwnd,14,out var flags,sizeof(int))==0&&(flags&2)!=0;
    internal static bool BackgroundWindow(IntPtr hwnd,int pid)=>GuestAppPilot.MsiWindow(hwnd,pid)&&
        GetForegroundWindow()!=hwnd&&(!IsWindowVisible(hwnd)||IsIconic(hwnd)||ShellHidden(hwnd));

    // Only the two device buttons in the verified DCv2 client area. Never inject global input here.
    static bool SelectInBackground(AutomationElement root,AutomationElement button,int pid,Action guard){
        var hwnd=new IntPtr(root.Properties.NativeWindowHandle.ValueOrDefault);
        if(!BackgroundWindow(hwnd,pid)||button.Properties.ProcessId.ValueOrDefault!=pid||
            button.ControlType!=ControlType.Button||button.Name is not ("Switch motherboard setting" or "Switch DRAM setting")||
            !button.IsEnabled||!Automation.FreeWindowPolicy.SafeRoot(root,pid))return false;
        var rect=button.BoundingRectangle;
        if(rect.Width is <6 or >400||rect.Height is <6 or >400)return false;
        var point=new Point(rect.Left+rect.Width/2,rect.Top+rect.Height/2);
        var size=WorkingSize(hwnd);
        if(!ScreenToClient(hwnd,ref point)||!Inside(point,size))return false;
        var position=new IntPtr(point.X|(point.Y<<16));
        guard();
        if(button.BoundingRectangle!=rect||WorkingSize(hwnd)!=size||!BackgroundWindow(hwnd,pid))return false;
        const uint Move=0x200,Down=0x201,Up=0x202;
        return PostMessageW(hwnd,Move,IntPtr.Zero,position)&&PostMessageW(hwnd,Down,new IntPtr(1),position)&&
            PostMessageW(hwnd,Up,IntPtr.Zero,position);
    }

    // DCv2 TogglePattern changes the highlight without routing the page-selection click.
    // Bind one mouse event to the live UIA button, never a stored screen coordinate.
    static bool SelectDevice(AutomationElement root,AutomationElement button,int pid,Action guard){
        if(button.ControlType!=ControlType.Button||button.Name is not ("Switch motherboard setting" or "Switch DRAM setting"))return false;
        var hwnd=new IntPtr(root.Properties.NativeWindowHandle.ValueOrDefault);
        if(!GuestAppPilot.MsiWindow(hwnd,pid))return false;
        guard();
        if(GetForegroundWindow()!=hwnd){
            SetForegroundWindow(hwnd);
            for(int i=0;i<20&&GetForegroundWindow()!=hwnd;i++)Thread.Sleep(100);
        }
        if(GetForegroundWindow()!=hwnd||!button.IsEnabled||button.IsOffscreen)return false;
        var rect=button.BoundingRectangle;
        if(rect.Width<6||rect.Height<6||rect.Width>400||rect.Height>400)return false;
        var point=new Point(rect.Left+rect.Width/2,rect.Top+rect.Height/2);
        var original=Mouse.Position;
        bool Clear()=>GetForegroundWindow()==hwnd&&GetAsyncKeyState(1)>=0&&GetAsyncKeyState(2)>=0&&
            GetAsyncKeyState(16)>=0&&GetAsyncKeyState(17)>=0&&GetAsyncKeyState(18)>=0;
        if(!Clear())return false;
        try{
            Mouse.Position=point;
            Thread.Sleep(180);
            guard();
            if(!Clear()||Mouse.Position!=point||!Automation.FreeWindowPolicy.SafeRoot(root,pid))return false;
            var hit=root.Automation.FromPoint(point);
            for(int i=0;i<6&&hit!=null&&hit.Properties.ProcessId.ValueOrDefault==pid;i++,hit=hit.Parent){
                if(!button.Equals(hit))continue;
                if(!hit.IsEnabled||hit.IsOffscreen||!hit.BoundingRectangle.Contains(point)||!Clear()||Mouse.Position!=point)return false;
                Mouse.Click(MouseButton.Left);
                return true;
            }
            return false;
        }finally{
            if(Mouse.Position==point)Mouse.Position=original;
        }
    }
}
