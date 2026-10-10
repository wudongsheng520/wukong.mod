using WkAccess.A11y;

namespace WkAccess.A11yMod;

/// <summary>
/// 设置持久化（WkConfig.json）：与 复查记录.txt / story-coords.json 同处 mod 目录，重装/热重载不丢。
/// 只存扁平键值（bool / 数值 / 字符串）。缺字段回退默认；文件损坏回退默认且不覆盖用户文件。
/// 自含极简 JSON（不引第三方库，仓库内无 Json.NET/System.Text.Json）。
/// <para>字符串那一类 2026-10-11 补上（<see cref="TryGetString"/>/<see cref="SetString"/>），
/// 用户是自定义键位：<c>key.kb.scan.interact</c> = <c>"O"</c>，见 <c>KeyConfig</c>。</para>
/// </summary>
public static class WkConfig
{
    public static string FilePath => Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, ModName, "WkConfig.json");

    static readonly Dictionary<string, object> _values = new();

    public static void Load()
    {
        _values.Clear();
        try
        {
            if (!File.Exists(FilePath))
            {
                A11yLog.Info("[WkConfig] 无配置文件，用默认值");
                return;
            }
            var text = File.ReadAllText(FilePath, System.Text.Encoding.UTF8);
            var obj = ParseObject(text);
            if (obj == null)
            {
                A11yLog.Warning("[WkConfig] 配置文件不是 JSON 对象，用默认值");
                return;
            }
            foreach (var kv in obj) _values[kv.Key] = kv.Value;
            A11yLog.Info($"[WkConfig] 配置加载: {_values.Count} 项");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[WkConfig] 配置读取失败，回退默认值: {ex.Message}");
            _values.Clear();
        }
    }

    public static void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var sb = new System.Text.StringBuilder();
            sb.Append("{\n");
            int i = 0;
            foreach (var kv in _values)
            {
                if (i++ > 0) sb.Append(",\n");
                sb.Append("  \"").Append(Escape(kv.Key)).Append("\": ").Append(Encode(kv.Value));
            }
            sb.Append("\n}\n");
            File.WriteAllText(FilePath, sb.ToString(), System.Text.Encoding.UTF8);
            A11yLog.Debug("[WkConfig] 配置已保存");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[WkConfig] 配置保存失败: {ex.Message}");
        }
    }

    public static bool Has(string key) => _values.ContainsKey(key);

    public static bool TryGetBool(string key, out bool value)
    {
        if (_values.TryGetValue(key, out var v) && v is bool b) { value = b; return true; }
        value = false; return false;
    }

    public static int TryGetInt(string key, int def)
    {
        if (_values.TryGetValue(key, out var v))
        {
            if (v is int i) return i;
            if (v is double d) return (int)Math.Round(d);
        }
        return def;
    }

    /// <summary>读字符串（2026-10-11 加，键位表落盘要用：<c>WkConfig.json</c> 里存"键位 ID → 键名"）。
    /// 解析器本来就能读字符串、<see cref="Encode"/> 本来就能写字符串，只差这一对读写口。</summary>
    public static bool TryGetString(string key, out string value)
    {
        if (_values.TryGetValue(key, out var v) && v is string s) { value = s; return true; }
        value = ""; return false;
    }

    public static void SetBool(string key, bool value) { _values[key] = value; Save(); }
    public static void SetInt(string key, int value) { _values[key] = value; Save(); }
    public static void SetString(string key, string value) { _values[key] = value; Save(); }

    /// <summary>删掉一个键（键位"恢复默认"用它把改键记录清干净；文件里不留垃圾键）。</summary>
    public static bool Remove(string key)
    {
        if (!_values.Remove(key)) return false;
        Save();
        return true;
    }

    // ── 极简 JSON（只服务本配置的扁平键值）──

    static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    static string Encode(object v)
    {
        if (v is bool b) return b ? "true" : "false";
        if (v is double d) return d.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        if (v is int i) return i.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return "\"" + Escape(v.ToString() ?? "") + "\"";
    }

    static Dictionary<string, object>? ParseObject(string text)
    {
        var p = new Parser(text);
        var obj = new Dictionary<string, object>();
        p.SkipWs();
        if (p.Peek() != '{') return null;
        p.Pos++;
        p.SkipWs();
        if (p.Peek() == '}') { p.Pos++; return obj; }
        while (true)
        {
            p.SkipWs();
            string key = p.ReadString();
            p.SkipWs();
            if (p.Peek() != ':') return null;
            p.Pos++;
            p.SkipWs();
            obj[key] = p.ReadValue();
            p.SkipWs();
            char c = p.Peek();
            if (c == ',') { p.Pos++; continue; }
            if (c == '}') { p.Pos++; return obj; }
            return null;
        }
    }

    sealed class Parser
    {
        public string Text;
        public int Pos;
        public Parser(string t) { Text = t; Pos = 0; }

        public void SkipWs()
        {
            while (Pos < Text.Length && char.IsWhiteSpace(Text[Pos])) Pos++;
        }

        public char Peek() => Pos < Text.Length ? Text[Pos] : '\0';

        public string ReadString()
        {
            if (Peek() != '"') throw new Exception("期望字符串");
            Pos++;
            var sb = new System.Text.StringBuilder();
            while (Pos < Text.Length)
            {
                char c = Text[Pos++];
                if (c == '"') return sb.ToString();
                if (c == '\\')
                {
                    char e = Text[Pos++];
                    if (e == 'n') sb.Append('\n');
                    else if (e == 't') sb.Append('\t');
                    else if (e == 'r') sb.Append('\r');
                    else sb.Append(e);
                }
                else sb.Append(c);
            }
            throw new Exception("字符串未闭合");
        }

        public object ReadValue()
        {
            char c = Peek();
            if (c == '"') return ReadString();
            if (c == 't') { Pos += 4; return true; }
            if (c == 'f') { Pos += 5; return false; }
            int start = Pos;
            while (Pos < Text.Length && (char.IsDigit(Text[Pos]) || Text[Pos] == '-' || Text[Pos] == '+'
                   || Text[Pos] == '.' || Text[Pos] == 'e' || Text[Pos] == 'E')) Pos++;
            var numStr = Text.Substring(start, Pos - start);
            if (numStr.IndexOf('.') >= 0 || numStr.IndexOf('e') >= 0 || numStr.IndexOf('E') >= 0)
                return double.Parse(numStr, System.Globalization.CultureInfo.InvariantCulture);
            return int.Parse(numStr, System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
