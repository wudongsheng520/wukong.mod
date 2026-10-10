using UnrealEngine.InputCore;
using WkAccess.A11y;

namespace WkAccess.A11yMod;

/// <summary>
/// <b>键位的自定义值怎么存</b>（2026-10-11，计划第 2 步）：和别的设置挤在同一个文件
/// <c>WkConfig.json</c> 里（不另开文件——多一份文件就多一份"哪个是真的"），一条键位三个键：
///
/// <code>
/// "key.kb.scan.interact": "O",         // 键名，取的是 EKeys 的字段名（人手工改也看得懂）
/// "key.kb.scan.interact.shift": true,  // 这一条要不要按着 Shift
/// "key.kb.scan.interact.ctrl":  false,
/// "key.kb.scan.interact.alt":   false
/// </code>
///
/// <para><b>口径（照 WkConfig 现有的那套）</b>：缺字段 = 用出厂默认（<c>KeyTable</c> 里的 <c>Default*</c>）；
/// 键名认不出（拼错、或以后删了某个键位常量）= 这一条回默认并留一行警告，<b>不动玩家文件</b>；
/// 文件整个坏掉 = <c>WkConfig.Load</c> 已经回默认且不覆盖，这里拿不到值就照默认跑。</para>
///
/// <para><b>什么时候读</b>：装配键位表（<see cref="KeyTable.Init"/>）之后、任何人按键之前
/// （<c>ModMain</c> 里 <c>KeyTable.Init()</c> 紧跟着 <c>KeyConfig.Apply()</c>）。
/// <b>什么时候写</b>：只在玩家真的改了一条键（<see cref="Save"/>/<see cref="ClearAll"/>）——
/// 不是每次启动都刷一遍文件。</para>
/// </summary>
internal static class KeyConfig
{
    const string Prefix = "key.";

    /// <summary>启动时把文件里的改键值贴回表里（没改过的条目保持出厂默认）。
    /// <b>只贴"玩家可改"的那些条目</b>：`J`/`K` 这类固定键位在旧配置里可能留着玩家当年改过的值
    /// （2026-10-11 之前它们在界面里是可改的），一律忽略、按出厂键跑（用户要求：以后固定 J/K）。</summary>
    public static void Apply()
    {
        int changed = 0, ignored = 0;
        foreach (var e in KeyTable.Entries)
        {
            try
            {
                if (!WkConfig.TryGetString(Prefix + e.Id, out var name)) continue;   // 没改过：用默认
                if (!e.PlayerEditable)
                {
                    // 固定键位不吃配置：留着那几条旧记录只会让人以为"改过"，下次保存/恢复默认时清掉
                    ignored++;
                    continue;
                }
                var key = KeyTable.KeyFromName(name);
                if (key == null)
                {
                    A11yLog.Warning($"[键位表] 配置里的键名认不出（{e.Id} = \"{name}\"），这一条回默认");
                    continue;
                }
                e.Key = key.Value;
                e.Shift = Flag(e.Id, "shift", e.DefaultShift);
                e.Ctrl = Flag(e.Id, "ctrl", e.DefaultCtrl);
                e.Alt = Flag(e.Id, "alt", e.DefaultAlt);
                changed++;
            }
            catch (Exception ex)
            {
                A11yLog.Warning($"[键位表] 应用改键值失败 {e.Id}: {ex.Message}");
            }
        }
        KeyTable.RebuildIndex();
        KeyTable.VerifyAfterConfig();   // 贴完玩家的改键再自检一遍（玩家也可能造出"遮蔽"，只报日志）
        if (ignored > 0)
            A11yLog.Info($"[键位表] 忽略 {ignored} 条固定键位的历史改键值（J/K 这类不给改）");
        if (changed > 0)
            A11yLog.Info($"[键位表] 已应用 {changed} 条自定义键位（其余走出厂默认）");
    }

    /// <summary>改键落盘（<see cref="KeyTable.SetKey"/> 之后调）。顺手把"固定键位"的历史记录清掉
    /// （旧版本里 <c>J</c>/<c>K</c> 可改，玩家可能留了记录；现在它们固定，文件里不该再留着）。</summary>
    public static void Save(KeyTable.Entry e)
    {
        try
        {
            WkConfig.SetBool(Prefix + e.Id + ".shift", e.Shift == KeyTable.Req.Yes);
            WkConfig.SetBool(Prefix + e.Id + ".ctrl", e.Ctrl == KeyTable.Req.Yes);
            WkConfig.SetBool(Prefix + e.Id + ".alt", e.Alt == KeyTable.Req.Yes);
            WkConfig.SetString(Prefix + e.Id, KeyTable.KeyName(e.Key));
            DropStale();
            A11yLog.Info($"[键位表] 已落盘：{e.Name} = {KeyTable.Describe(e)}");
        }
        catch (Exception ex) { A11yLog.Warning($"[键位表] 改键落盘失败: {ex.Message}"); }
    }

    /// <summary>把固定键位（<c>playerEditable: false</c>）的历史改键记录从文件里清掉。</summary>
    static void DropStale()
    {
        foreach (var e in KeyTable.Entries)
        {
            if (e.PlayerEditable) continue;
            WkConfig.Remove(Prefix + e.Id + ".shift");
            WkConfig.Remove(Prefix + e.Id + ".ctrl");
            WkConfig.Remove(Prefix + e.Id + ".alt");
            WkConfig.Remove(Prefix + e.Id);
        }
    }

    /// <summary>「键位恢复默认」落盘：把所有改键记录从配置文件里删干净（不留垃圾键）。</summary>
    public static void ClearAll()
    {
        try
        {
            foreach (var e in KeyTable.Entries)
            {
                WkConfig.Remove(Prefix + e.Id + ".shift");
                WkConfig.Remove(Prefix + e.Id + ".ctrl");
                WkConfig.Remove(Prefix + e.Id + ".alt");
                WkConfig.Remove(Prefix + e.Id);
            }
            A11yLog.Info("[键位表] 已清掉配置文件里的自定义键位");
        }
        catch (Exception ex) { A11yLog.Warning($"[键位表] 清自定义键位失败: {ex.Message}"); }
    }

    /// <summary>读一个修饰键开关：字段缺 = 用出厂默认，字段在 = 按它（<c>true</c> 就是"要按着"）。</summary>
    static KeyTable.Req Flag(string id, string which, KeyTable.Req fallback)
    {
        if (!WkConfig.TryGetBool(Prefix + id + "." + which, out var b)) return fallback;
        return b ? KeyTable.Req.Yes : KeyTable.Req.No;
    }
}
