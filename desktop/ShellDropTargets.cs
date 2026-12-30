using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace Berry;

// Explorer owns both taskbar buttons and notification icons. Add a drop
// surface only for the lifetime of an external OLE drag. No idle polling,
// input hooks or changes to Explorer's own drop handlers.
internal sealed class ShellDropTargets : IDisposable
{
    const uint CaptureStart=8, CaptureEnd=9, SkipOwnProcess=2;
    delegate void WinEvent(IntPtr hook,uint kind,IntPtr window,int obj,int child,uint thread,uint time);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min,uint max,IntPtr module,
        WinEvent callback,uint process,uint thread,uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr window,StringBuilder text,int max);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string name,string? title);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window,out Bounds rect);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(System.Drawing.Point point);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window,uint flags);
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread,ref GuiInfo info);
    [StructLayout(LayoutKind.Sequential)] struct Bounds {public int Left,Top,Right,Bottom;}
    [StructLayout(LayoutKind.Sequential)] struct GuiInfo
    {
        public int Size,Flags;
        public IntPtr Active,Focus,Capture,Menu,Move,Caret;
        public Bounds CaretRect;
    }

    readonly Func<FloatDrop> create;
    readonly string trayName;
    readonly WinEvent callback;
    readonly DispatcherTimer check=new() {Interval=TimeSpan.FromMilliseconds(200)};
    readonly DispatcherTimer finish=new() {Interval=TimeSpan.FromMilliseconds(125)};
    readonly Dictionary<Rect,FloatDrop> windows=new();
    IntPtr hook,source;
    uint captureThread;
    int generation;
    bool locating;
    long nextScan;

    internal ShellDropTargets(Func<FloatDrop> create,string trayName)
    {
        this.create=create;
        this.trayName=trayName;
        var dispatcher=Dispatcher.CurrentDispatcher;
        callback=(handle,kind,window,obj,child,thread,time)=>{
            if(hook!=IntPtr.Zero && !dispatcher.HasShutdownStarted)
                dispatcher.BeginInvoke(new Action(()=>CaptureChanged(kind,window,thread)));
        };
        check.Tick+=(_,_)=>CheckDrag();
        finish.Tick+=(_,_)=>Clear();
        hook=SetWinEventHook(CaptureStart,CaptureEnd,IntPtr.Zero,callback,0,0,SkipOwnProcess);
        if(hook==IntPtr.Zero) throw new IOException("系统暂不支持图标拖放");
    }

    void CaptureChanged(uint kind,IntPtr window,uint thread)
    {
        if(hook==IntPtr.Zero) return;
        try
        {
            if(kind==CaptureEnd)
            {
                // OLE can release capture before delivering the final Drop.
                if(source!=IntPtr.Zero && thread==captureThread && (window==source || window==IntPtr.Zero))
                    finish.Start();
                return;
            }
            var name=new StringBuilder(64);
            GetClassName(window,name,name.Capacity);
            if(name.ToString()!="CLIPBRDWNDCLASS") return;
            Clear();
            source=window;
            captureThread=thread;
            check.Start();
            Locate();
        }
        catch(Exception) { Clear(); }
    }

    bool Captured()
    {
        var info=new GuiInfo {Size=Marshal.SizeOf(typeof(GuiInfo))};
        return source!=IntPtr.Zero && GetGUIThreadInfo(captureThread,ref info) && info.Capture==source;
    }

    void CheckDrag()
    {
        if(!Captured()) {finish.Start();return;}
        if(!locating && DateTime.UtcNow.Ticks>=nextScan) Locate();
    }

    async void Locate()
    {
        if(locating) return;
        locating=true;
        int ticket=generation;
        try
        {
            var slots=await Task.Run(()=>FindSlots(ShellMenu.Exe,trayName));
            if(ticket!=generation || !Captured() || finish.IsEnabled) return;
            foreach(var rect in windows.Keys.Except(slots.Keys).ToArray())
            {
                windows[rect].Close();
                windows.Remove(rect);
            }
            foreach(var pair in slots)
            {
                if(windows.ContainsKey(pair.Key) || !Exposed(pair.Key)) continue;
                var target=create();
                windows.Add(pair.Key,target);
                target.ShowOverIcon(pair.Key,pair.Value);
            }
            nextScan=DateTime.UtcNow.AddMilliseconds(650).Ticks;
        }
        catch(Exception) { if(ticket==generation) Clear(); }
        finally {locating=false;}
    }

    // A full-screen application may be covering an otherwise valid taskbar.
    // Never put a drop target over that application.
    static bool Exposed(Rect bounds)
    {
        var point=new System.Drawing.Point((int)(bounds.Left+bounds.Width/2),(int)(bounds.Top+bounds.Height/2));
        var name=new StringBuilder(80);
        GetClassName(GetAncestor(WindowFromPoint(point),2),name,name.Capacity);
        return name.ToString() is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or
            "TopLevelWindowForOverflowXamlIsland" or "NotifyIconOverflowWindow";
    }

    // Read only the matching shell controls. UI Automation returns physical
    // screen pixels, even when monitors have different scales or negative X.
    internal static Dictionary<Rect,PlacementMode> FindSlots(string exe,string trayName)
    {
        var result=new Dictionary<Rect,PlacementMode>();
        var match=new OrCondition(
            new PropertyCondition(AutomationElement.AutomationIdProperty,"Appid: "+exe,PropertyConditionFlags.IgnoreCase),
            new AndCondition(new PropertyCondition(AutomationElement.AutomationIdProperty,"NotifyItemIcon"),
                new PropertyCondition(AutomationElement.NameProperty,trayName)));
        foreach(string kind in new[]{"Shell_TrayWnd","Shell_SecondaryTrayWnd","TopLevelWindowForOverflowXamlIsland","NotifyIconOverflowWindow"})
        {
            IntPtr hwnd=IntPtr.Zero;
            while((hwnd=FindWindowEx(IntPtr.Zero,hwnd,kind,null))!=IntPtr.Zero)
            {
                if(!IsWindowVisible(hwnd) || !GetWindowRect(hwnd,out var r) || r.Right<=r.Left || r.Bottom<=r.Top) continue;
                var bar=new Rect(r.Left,r.Top,r.Right-r.Left,r.Bottom-r.Top);
                try
                {
                    var root=AutomationElement.FromHandle(hwnd);
                    foreach(AutomationElement item in root.FindAll(TreeScope.Descendants,match))
                    {
                        var info=item.Current;
                        if(info.IsOffscreen || info.ControlType!=ControlType.Button) continue;
                        var bounds=Rect.Intersect(bar,info.BoundingRectangle);
                        if(bounds.IsEmpty || bounds.Width<8 || bounds.Height<8) continue;
                        var monitor=System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(
                            (int)(bounds.X+bounds.Width/2),(int)(bounds.Y+bounds.Height/2))).Bounds;
                        var screen=new Rect(monitor.X,monitor.Y,monitor.Width,monitor.Height);
                        bounds.Intersect(screen);
                        if(bounds.IsEmpty || bounds.Width<8 || bounds.Height<8) continue;
                        result[bounds]=Placement(bar,screen);
                    }
                }
                catch(Exception) { /* Explorer may recreate its window during a layout change. */ }
            }
        }
        return result;
    }

    static PlacementMode Placement(Rect bar,Rect screen) =>
        bar.Width>=bar.Height
            ? (bar.Top+bar.Height/2>screen.Top+screen.Height/2 ? PlacementMode.Top : PlacementMode.Bottom)
            : (bar.Left+bar.Width/2>screen.Left+screen.Width/2 ? PlacementMode.Left : PlacementMode.Right);

    void Clear()
    {
        generation++;
        source=IntPtr.Zero;
        captureThread=0;
        nextScan=0;
        check.Stop();
        finish.Stop();
        foreach(var target in windows.Values) target.Close();
        windows.Clear();
    }

    public void Dispose()
    {
        if(hook!=IntPtr.Zero) UnhookWinEvent(hook);
        hook=IntPtr.Zero;
        Clear();
    }
}
