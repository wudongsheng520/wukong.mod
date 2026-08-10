namespace WkAccess.A11y.UE;

public static class WkUtils
{
    public static UWorld? GetWorld()
    {
        var uobjectRef = GCHelper.FindRef(FGlobals.GWorld);
        return uobjectRef?.Managed as UWorld;
    }

    public static APawn? GetControlledPawn()
    {
        // 2026-08-09 修复：世界/控制器未就绪时返回 null（原直接解引用会 NRE，导致当轮轮询作废）
        var world = GetWorld();
        if (world == null) return null;
        var controller = UGSE_EngineFuncLib.GetFirstLocalPlayerController(world);
        return controller?.GetControlledPawn();
    }

    /// <summary>安全获取 UObject 的 UE4 运行时类名，获取不到时回退到 C# 类型名。</summary>
    public static string GetClassName(UObject obj)
    {
        try
        {
            var unrealName = obj.GetClass()?.GetName();
            if (!string.IsNullOrEmpty(unrealName)) return unrealName!;
        }
        catch { }
        return obj.GetType().Name;
    }
}
