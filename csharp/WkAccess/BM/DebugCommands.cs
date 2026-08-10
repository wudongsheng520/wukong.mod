using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM.Locale;
using WkAccess.BM.Navigation;
using WkAccess.BM.UI;
using UnrealEngine.Engine;
using b1.ECS;
namespace WkAccess.BM;

/// <summary>
/// 调试信息打印函数集合。快捷键通过 KeyBindings 引用此处的函数。
/// </summary>
internal static class DebugCommands
{
    public static void PrintGameBuildInfo()
    {
        A11yLog.Debug($"[[Game Build Info]]");
        A11yLog.Debug($"    ExeName    : {FApp.GetProjectName()}-{BuildEnv.BuildEnginePath}-{FApp.GetBuildConfiguration()}");
        A11yLog.Debug($"    Version    : {GSVersionUtil.GetAppVersionWithRevision()}");
        A11yLog.Debug($"    BuildTime  : {BuildEnv.BuildTime}");
        A11yLog.Debug($"    Environment: {DebugConfig.Environment}");

        A11yLog.Debug($"    [[Source]]");
        A11yLog.Debug($"    Branch     : {BuildEnv.GitBranchName}");
        A11yLog.Debug($"    Commit     : {BuildEnv.GitVersion}");
        A11yLog.Debug($"    P4Version  : {BuildEnv.P4Version}");
        A11yLog.Debug($"    EngineP4   : {BuildEnv.BuildEngineP4Ver}");
    }



    public static void PrintModBuildInfo()
    {
        var asm = typeof(BuildInfo).Assembly;
        var meta = asm.GetCustomAttributes(false)
                      .OfType<System.Reflection.AssemblyMetadataAttribute>()
                      .ToDictionary(a => a.Key, a => a.Value);

        A11yLog.Debug($"[[Mod Build Info]]");
        A11yLog.Debug($"    Version : {ModVersion}");
        var hash = meta.TryGetValue("GitHash", out var h) ? h : "unknown";
        var dirty = meta.TryGetValue("IsDirty", out var d) && d == "true";
        A11yLog.Debug($"    GitHash : {hash}{(dirty ? "+dev" : "")}");
        A11yLog.Debug($"    Built   : {(meta.TryGetValue("BuildTime", out var t) ? t : "unknown")}");
        A11yLog.Debug($"    DLL     : {typeof(BuildInfo).Assembly.GetName().Name}.dll");
    }
}
