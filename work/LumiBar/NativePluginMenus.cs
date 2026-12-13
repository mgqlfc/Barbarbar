using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
namespace LumiBar;
internal static partial class Native
{
    [DllImport("user32.dll")] private static extern bool PostMessage(nint hwnd,uint message,nuint wParam,nint lParam);
    internal static int TrayMenu(SettingsWindow host)
    {
        var root=CreatePopupMenu();var commands=new Dictionary<int,(PluginMenuView Menu,PluginMenuItem Item)>();var next=1000;
        static string Caption(string label)=>label.Replace("&","&&");
        void Add(nint target,PluginMenuView plugin,PluginMenuItem[] entries){
            foreach(var item in entries){
                if(item.Kind=="separator"){AppendMenu(target,0x800,0,null);continue;}
                if(item.Kind=="submenu")AddSubmenu(target,plugin,item.Children!,item.Label,item.Enabled);
                else{var id=next++;commands[id]=(plugin,item);AppendMenu(target,(item.Enabled?0u:1u)|(item.Checked==true?8u:0u),(nuint)id,Caption(item.Label));}
            }
        }
        void AddSubmenu(nint parent,PluginMenuView plugin,PluginMenuItem[] entries,string label,bool enabled=true)
        {
            var child=CreatePopupMenu();
            if(child==0)return;
            var attached=false;
            try
            {
                Add(child,plugin,entries);
                attached=AppendMenu(parent,0x10u|(enabled?0u:1u),(nuint)child,Caption(label));
            }
            finally{if(!attached)DestroyMenu(child);}
        }
        try{
            if(root==0)return 0;
            AppendMenu(root,0,1,"天气");AppendMenu(root,0,2,"音乐与歌词");AppendMenu(root,0,3,"设置");
            var menus=App.Instance.PluginMenuViews().Select(x=>(Menu:x,Items:PluginMenuRegistry.ForLocation(x.Items,"tray"))).Where(x=>x.Items.Length>0).ToArray();
            if(menus.Length>0){AppendMenu(root,0x800,0,null);foreach(var (plugin,items) in menus)AddSubmenu(root,plugin,items,plugin.DisplayName);}
            AppendMenu(root,0x800,0,null);AppendMenu(root,0,4,Brand.QuitLabel);
            GetCursorPos(out var pointer);var hwnd=WinRT.Interop.WindowNative.GetWindowHandle(host);SetForegroundWindow(hwnd);
            int selected;
            using(new TrayMenuTheme(host.Root.RequestedTheme==ElementTheme.Dark,AccessibilityMode.HighContrast))
                selected=TrackPopupMenu(root,0x100|2,pointer.X,pointer.Y,0,hwnd,0);
            PostMessage(hwnd,0,0,0);
            if(commands.TryGetValue(selected,out var command)){App.Instance.InvokePluginMenu(command.Menu,command.Item,"tray");return 0;}return selected;
        }catch(Exception ex){App.Log("plugin-tray-menu",ex);return 0;}finally{if(root!=0)DestroyMenu(root);}
    }
}

// TrackPopupMenu reads the native process preference instead of XAML's theme.
// Limit the override to the lifetime of this menu and all its nested menus.
internal sealed class TrayMenuTheme : IDisposable
{
    private enum Mode { Default, AllowDark, ForceDark, ForceLight }
    private Mode? _previous;

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("uxtheme.dll",EntryPoint="#135")]
    private static extern Mode SetPreferredAppMode(Mode mode);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("uxtheme.dll",EntryPoint="#136")]
    private static extern void FlushMenuThemes();

    internal TrayMenuTheme(bool dark,bool highContrast)
    {
        // The ordinal has a different signature on older releases.
        if(highContrast||!OperatingSystem.IsWindowsVersionAtLeast(10,0,22000))return;
        try
        {
            _previous=SetPreferredAppMode(dark?Mode.ForceDark:Mode.ForceLight);
            FlushMenuThemes();
        }
        catch(Exception e) when(e is EntryPointNotFoundException or DllNotFoundException){Dispose();}
    }

    public void Dispose()
    {
        if(_previous is not {} previous)return;
        _previous=null;
        SetPreferredAppMode(previous);
        try{FlushMenuThemes();}
        catch(EntryPointNotFoundException){ /* The preference has already been restored. */ }
    }
}
