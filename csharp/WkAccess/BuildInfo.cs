namespace WkAccess;

internal static class BuildInfo
{
    internal const string ModName = "WkAccess";
    internal const string ModDevName = "Game-A11y";
    /// <summary>发布版本号（跟着 release\ 里的稳定包走；AssemblyVersion / AssemblyFileVersion
    /// 与日志启动行都用它）。2026-10-03 起与发布包同名：v26.10.3.1 之前一直是 08.22.6（陈旧值，
    /// 玩家在日志里看到的"版本"其实是它）。发版前必须同步改成当天的包名；同日重发带 .1 后缀的
    /// 版本时也照包名写（如 26.10.4.1）。2026-10-04 的 .2：随包补上争渡、保益两份读屏桥 DLL，
    /// 代码一行未动，版本号照包名走。同日的 .3：设置菜单播报改成**序号后置**
    /// （"战斗辅助 1/8"，用户要求：先听见名字），并随包附上更新过的卸载器。</summary>
    internal const string ModVersion = "26.10.4.3";
    internal const string ModCopyright = "Copyright (c) 2025-2026 inkydragon @ Github";
    internal const string ModDescription = "A CSharp accessbility mod for BlackMyth: Wukong.";
}