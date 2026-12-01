#if !WKA_STABLE
using System;
using System.IO;
using System.Text;
using UnrealEngine.Plugins.EnhancedInput;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;

namespace WkAccess.BM.Diag;

/// <summary>
/// 一次性导出「输入映射上下文」的键位表（开发工具，2026-12-02，行旅图调研用）。
///
/// <para><b>为什么要它</b>：pak 里 <c>IMC_*.uasset</c> 大多是 Oodle 压缩，而本作把 Oodle
/// <b>静态编译</b>进了 <c>b1-Win64-Shipping.exe</c>——机器上根本没有 <c>oo2core_9_win64.dll</c>，
/// 离线解包工具读不了。游戏自己解压得动，于是让 mod 在游戏里读一遍、落成文本。</para>
///
/// <para><b>不是轮询</b>：<see cref="GameFrameTick"/> 上挂一个 1 秒间隔的登记项，**成功导出一次就退表**
/// （<see cref="GameFrameTick.Unregister"/>），之后再不参与任何每帧调用。失败只等引擎起来（world 非空），
/// 引擎起来之后再失败也会退表并在日志里留言。</para>
///
/// <para><b>输出</b>：mod 目录 <c>imc-dump.txt</c>，每行一条 <c>键 -> 动作</c>，带可改键信息。
/// 数据已归档在 <c>tools/ImcDump/imc-dump-20261202.txt</c>，所以默认<b>关着</b>（见 <see cref="Enabled"/>）——
/// 开着的话每次进游戏都会往 mod 目录重写一遍这个文件。</para>
///
/// <para>稳定版（<c>-p:Stable=true</c>）不编译本文件。</para>
/// </summary>
internal static class ImcDumpOnce
{
    /// <summary>开关：2026-12-02 数据已归档，关掉不再每次进游戏重写文件。
    /// 想重导（比如游戏更新改了键位）改成 <c>true</c> 即可。故意不用 <c>const</c>，免得编译器报 CS0162。</summary>
    static readonly bool Enabled = false;
    /// <summary>全部 IMC 的包路径（2026-12-02 从 pak 列出来的 40 个，去掉了配置数据资产）。</summary>
    static readonly string[] ImcPaths =
    {
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/DS/IMC_Chord_DS.IMC_Chord_DS",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/DS/IMC_Interact_DS.IMC_Interact_DS",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/DS/IMC_Skill_DS.IMC_Skill_DS",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/DS/IMC_SpellAndUseItem_DS.IMC_SpellAndUseItem_DS",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/DS/IMC_SprintAndDodge_DS.IMC_SprintAndDodge_DS",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/DS/IMC_SprintAndDodge_Release_DS.IMC_SprintAndDodge_Release_DS",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/DS/IMC_TakePhoto_DS.IMC_TakePhoto_DS",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/DS/IMC_Vigor_DS.IMC_Vigor_DS",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/MH/IMC_Chord_MH.IMC_Chord_MH",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/MH/IMC_Interact_MH.IMC_Interact_MH",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/MH/IMC_Skill_MH.IMC_Skill_MH",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/MH/IMC_SpellAndUseItem_MH.IMC_SpellAndUseItem_MH",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/MH/IMC_SprintAndDodge_MH.IMC_SprintAndDodge_MH",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/MH/IMC_SprintAndDodge_Release_MH.IMC_SprintAndDodge_Release_MH",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/MH/IMC_TakePhoto_MH.IMC_TakePhoto_MH",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/MH/IMC_Vigor_MH.IMC_Vigor_MH",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/IMC_820_GM.IMC_820_GM",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/IMC_BattleMap.IMC_BattleMap",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/IMC_BattleTriggerUI.IMC_BattleTriggerUI",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/IMC_BattleUI_Skip.IMC_BattleUI_Skip",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/IMC_Camera.IMC_Camera",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/IMC_Cloud.IMC_Cloud",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/IMC_CricketBattleUI.IMC_CricketBattleUI",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/IMC_GM.IMC_GM",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/IMC_GSUI.IMC_GSUI",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/IMC_GSUIInteractSkip.IMC_GSUIInteractSkip",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/IMC_GSUI_TOP.IMC_GSUI_TOP",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/IMC_Interact.IMC_Interact",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/IMC_Interact_None.IMC_Interact_None",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/IMC_LoadingScreen.IMC_LoadingScreen",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/IMC_Move.IMC_Move",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/IMC_RemoteCamera.IMC_RemoteCamera",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/IMC_Replay.IMC_Replay",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/IMC_Ride.IMC_Ride",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/IMC_Skill.IMC_Skill",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/IMC_SpellAndUseItem.IMC_SpellAndUseItem",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/IMC_SprintAndDodge.IMC_SprintAndDodge",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/IMC_Unfreeze.IMC_Unfreeze",
        "/Game/00Main/DataAsset/Input/InputMappingContext_V2/IMC_Vigor.IMC_Vigor",
    };

    static GameFrameTick.Entry? _entry;
    static bool _done;

    /// <summary>挂上一次性的导出（ModMain.Init 里调；热重载后若已导出过就不再来一遍）。</summary>
    public static void Arm()
    {
        if (!Enabled) return;
        if (_done) return;
        _entry ??= GameFrameTick.Register("IMC 一次性导出", 1000, Try);
        A11yLog.Info("[IMC导出] 已挂上一次性导出（引擎就绪后跑一次，成功即退表）");
    }

    static void Try()
    {
        try
        {
            // 引擎还没起来（world 为空）→ 下一拍再来
            if (WkUtils.GetWorld() == null) return;

            var sb = new StringBuilder();
            sb.AppendLine("# 黑神话：悟空 输入映射上下文（IMC）键位表");
            sb.AppendLine("# 由 mod 在游戏内一次性导出 @ " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("# 格式：  [序号] 键 -> 输入动作   可改键=是/否  改键项名");
            sb.AppendLine();

            int ctxOk = 0, ctxFail = 0, total = 0;
            foreach (var path in ImcPaths)
            {
                string name = path.Substring(path.LastIndexOf('/') + 1);
                int dot = name.IndexOf('.');
                if (dot > 0) name = name.Substring(0, dot);

                UInputMappingContext? imc;
                try
                {
                    imc = UnrealEngine.Runtime.UObject.LoadObject<UInputMappingContext>(
                        null, path, null, UnrealEngine.Runtime.ELoadFlags.None);
                }
                catch (Exception ex)
                {
                    ctxFail++;
                    sb.AppendLine($"## {name}  <加载异常> {ex.GetType().Name}: {ex.Message}");
                    continue;
                }
                if (imc == null)
                {
                    ctxFail++;
                    sb.AppendLine($"## {name}  <加载失败，对象为空>");
                    continue;
                }

                var maps = GetMappings(imc);
                int n = 0;
                sb.AppendLine($"## {name}");
                foreach (var item in maps)
                {
                    n++;
                    try
                    {
                        var m = (FEnhancedActionKeyMapping)item;
                        string act = m.Action != null ? m.Action.GetName() : "?";
                        string key = SafeKey(m);
                        string pm = m.IsPlayerMappable ? "是" : "否";
                        string opt = "";
                        try { opt = m.PlayerMappableOptions.Name.ToString() ?? ""; } catch { }
                        sb.AppendLine($"  [{n}] {key} -> {act}   可改键={pm}{(opt.Length > 0 ? "  改键项=" + opt : "")}");
                    }
                    catch (Exception ex)
                    {
                        sb.AppendLine($"  [{n}] <读取异常> {ex.GetType().Name}: {ex.Message}");
                    }
                }
                sb.AppendLine($"  （共 {n} 条）");
                total += n;
                ctxOk++;
                sb.AppendLine();
            }

            string file = Path.Combine(A11yLog.ModDir, "imc-dump.txt");
            File.WriteAllText(file, sb.ToString(), new UTF8Encoding(false));
            A11yLog.Info($"[IMC导出] ✅ 完成：{ctxOk} 个上下文 / {total} 条映射 / 失败 {ctxFail} → {file}");

            _done = true;
            GameFrameTick.Unregister(_entry);
            _entry = null;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[IMC导出] 异常（下一拍再试）: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// 取 IMC 的 Mappings。绑定里这个属性是 protected（<c>TArrayReadOnly&lt;FEnhancedActionKeyMapping&gt;</c>），
    /// 反射拿 getter 再当普通 <see cref="System.Collections.IEnumerable"/> 遍历；元素是
    /// 盒子化的 <c>FEnhancedActionKeyMapping</c> 结构，直接强转即可。
    /// </summary>
    static System.Collections.IEnumerable GetMappings(UInputMappingContext imc)
    {
        const System.Reflection.BindingFlags F =
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
            | System.Reflection.BindingFlags.Instance;
        var pi = typeof(UInputMappingContext).GetProperty("Mappings", F);
        if (pi?.GetValue(imc) is System.Collections.IEnumerable e) return e;
        return Array.Empty<object>();
    }

    /// <summary>键名：先要 FKey 的 FName（"M" / "LeftMouseButton" / "Gamepad_FaceButton_Bottom"），拿不到退回 ToString。</summary>
    static string SafeKey(in FEnhancedActionKeyMapping m)
    {
        try
        {
            var fname = m.Key.GetFName();
            var t = fname.ToString();
            if (!string.IsNullOrEmpty(t)) return t!;
        }
        catch { }
        try { return m.Key.ToString() ?? "?"; } catch { return "?"; }
    }
}
#endif
