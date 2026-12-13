namespace LumiBar;

// Public copy only. Keep legacy on-disk, launch and IPC identities stable across upgrades.
internal static class Brand
{
    internal const string Name = "Barbarbar";
    internal const string Tagline = "Universal Serial Bars";
    internal const string IndependenceNotice = Name + "（" + Tagline + "）是一款独立的天气与音乐桌面组件，与 USB Implementers Forum（USB-IF）无任何关联、授权或赞助关系。";
    internal const string SettingsTitle = Name + " 设置";
    internal const string QuitLabel = "退出 " + Name;
    internal const string GitHubLabel = "在 GitHub 查看 " + Name;
}
