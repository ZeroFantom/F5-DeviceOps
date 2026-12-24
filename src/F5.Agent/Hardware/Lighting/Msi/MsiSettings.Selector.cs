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
