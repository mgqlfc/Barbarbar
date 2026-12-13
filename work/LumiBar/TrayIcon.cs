using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace LumiBar;
internal sealed class TrayIcon : IDisposable
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] private struct Data {
        public uint Size; public nint Window;public uint Id,Flags,Callback;public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Tip;
        public uint State,StateMask;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)]public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)]public string InfoTitle;
        public uint InfoFlags;public Guid Guid;public nint BalloonIcon;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Identifier
    {
        public uint Size;
        public nint Window;
        public uint Id;
        public Guid Guid;
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)]private static extern bool Shell_NotifyIcon(uint message,ref Data data);
    [DllImport("shell32.dll")]private static extern int Shell_NotifyIconGetRect(ref Identifier identifier,out Native.Rect rect);
    [DllImport("user32.dll")]private static extern nint LoadIcon(nint instance,nint id);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern nint LoadImage(nint instance,string path,uint type,int x,int y,uint flags);
    [DllImport("user32.dll")]private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern uint RegisterWindowMessage(string message);
    [DllImport("comctl32.dll")]private static extern bool SetWindowSubclass(nint h,Subclass proc,nuint id,nuint data);
    [DllImport("comctl32.dll")]private static extern bool RemoveWindowSubclass(nint h,Subclass proc,nuint id);
    [DllImport("comctl32.dll")]private static extern nint DefSubclassProc(nint h,uint msg,nuint w,nint l);
    [DllImport("user32.dll")]private static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll")]private static extern nint RegisterPowerSettingNotification(nint recipient,in Guid setting,uint flags);
    [DllImport("user32.dll")]private static extern bool UnregisterPowerSettingNotification(nint registration);
    private static readonly Guid SessionDisplayStatus=new("2B84C20E-AD23-4DDF-93DB-05FFBD7EFCA5");
    private delegate nint Subclass(nint h,uint msg,nuint w,nint l,nuint id,nuint data);
    private readonly Subclass _proc;private Data _data;private readonly uint _taskbarCreated;private readonly Action<bool> _action;
    private readonly DispatcherQueue _dispatcher;
    private readonly bool _ownIcon,_subclassed;
    private readonly Action<bool> _displayChanged;
    private readonly nint _displayRegistration;
    private bool _disposed;
    public TrayIcon(Window host,Action<bool> action,Action<bool> displayChanged)
    {
        _dispatcher=host.DispatcherQueue;
        _displayChanged=displayChanged;
        _action=action;_taskbarCreated=RegisterWindowMessage("TaskbarCreated");_proc=Callback;
        var icon=LoadTrayIcon();
        _ownIcon=icon!=0;
        _data=new(){Size=(uint)Marshal.SizeOf<Data>(),Window=WinRT.Interop.WindowNative.GetWindowHandle(host),Id=1,Flags=1|2|4,Callback=0x8001,Icon=icon!=0?icon:LoadIcon(0,(nint)32512),Tip=$"{Brand.Name} · {Brand.Tagline}\n左键打开设置，右键快捷菜单",Info="",InfoTitle=""};
        _subclassed=SetWindowSubclass(_data.Window,_proc,1,0);
        if(_subclassed)
        {
            _displayRegistration=RegisterPowerSettingNotification(_data.Window,in SessionDisplayStatus,0);
            Shell_NotifyIcon(0,ref _data);
        }
    }
    private static nint LoadTrayIcon()
    {
        var width=GetSystemMetrics(49);
        var height=GetSystemMetrics(50);
        foreach(var file in new[]{"BarBarBarTray.ico","LumiBar.ico"})
        {
            var icon=LoadImage(0,Path.Combine(AppContext.BaseDirectory,"Assets",file),1,width,height,0x10);
            if(icon==0)continue;
            App.Trace("tray-icon",$"{file} {width}x{height}");
            return icon;
        }
        return 0;
    }
    private bool TryBounds(out Native.Rect rect)
    {
        rect=default;
        if(_disposed||!_subclassed)return false;
        var id=new Identifier{Size=(uint)Marshal.SizeOf<Identifier>(),Window=_data.Window,Id=_data.Id};
        return Shell_NotifyIconGetRect(ref id,out rect)==0&&rect.Width>0&&rect.Height>0;
    }
    internal bool Contains(int x,int y)=>TryBounds(out var rect)&&x>=rect.Left&&x<rect.Right&&y>=rect.Top&&y<rect.Bottom;
    internal bool PointerWithin()=>TryBounds(out var rect)&&Native.PointerWithin(rect);
    private nint Callback(nint h,uint msg,nuint w,nint l,nuint id,nuint data)
    {
        try
        {
            if(msg==0x82)Dispose(); // WM_NCDESTROY
            else if(!_disposed&&msg==0x218&&w==0x8013&&l!=0&&
                Marshal.PtrToStructure<Guid>(l)==SessionDisplayStatus&&Marshal.ReadInt32(l,16)==sizeof(int))
            {
                var state=Marshal.ReadInt32(l,20);
                if(state is >=0 and <=2)_dispatcher.TryEnqueue(()=>{if(!_disposed)_displayChanged(state!=0);});
            }
            else if(!_disposed&&_taskbarCreated!=0&&msg==_taskbarCreated)Shell_NotifyIcon(0,ref _data);
            else if(!_disposed&&msg==0x8001)
            {
                var mouse=(uint)((long)l&0xffff);
                if(mouse is 0x202 or 0x205)_dispatcher.TryEnqueue(()=>
                {
                    if(_disposed||App.Instance.Exiting)return;
                    try{_action(mouse==0x205);}
                    catch(Exception ex){App.Log("tray-action",ex);}
                });
            }
        }
        catch(Exception ex){App.Log("tray-callback",ex);}
        return DefSubclassProc(h,msg,w,l);
    }
    public void Dispose()
    {
        if(_disposed)return;
        _disposed=true;
        if(_displayRegistration!=0)UnregisterPowerSettingNotification(_displayRegistration);
        if(_subclassed)
        {
            Shell_NotifyIcon(2,ref _data);
            RemoveWindowSubclass(_data.Window,_proc,1);
        }
        if(_ownIcon)DestroyIcon(_data.Icon);
    }
}
