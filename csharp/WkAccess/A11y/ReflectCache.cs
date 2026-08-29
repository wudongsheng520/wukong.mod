using System.Collections.Concurrent;
using System.Reflection;

namespace WkAccess.A11y;

/// <summary>
/// 反射句柄缓存（2026-08-27 性能优化，老师方案）：游戏类型在运行期固定不变，
/// FieldInfo/PropertyInfo/MethodInfo 按 (运行时类型, 名字) 缓存后永不失效，
/// 避免轮询/聚焦热路径每次 GetField/GetProperty/GetMethod 的元数据查找。
/// 查询失败（字段/属性不存在，多为多候选名探测）也缓存哨兵，防重复失败查询。
/// 线程安全：ConcurrentDictionary。
/// </summary>
public static class ReflectCache
{
    /// <summary>哨兵：查询失败（反射句柄不存在）。</summary>
    sealed class Missing { public static readonly Missing Instance = new(); }

    static readonly BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    static readonly BindingFlags FlatFlags = Flags | BindingFlags.FlattenHierarchy;

    static readonly ConcurrentDictionary<(Type, string), object> _fields = new();
    static readonly ConcurrentDictionary<(Type, string), object> _fieldsFlat = new();
    static readonly ConcurrentDictionary<(Type, string), object> _props = new();
    static readonly ConcurrentDictionary<(Type, string), object> _methods = new();
    static readonly ConcurrentDictionary<(Type, string), object> _methodsFlat = new();

    // GSUIBiProp 解包句柄缓存（按包装类型）：Value 属性 → MValue 字段
    static readonly ConcurrentDictionary<Type, object> _propValue = new();
    static readonly ConcurrentDictionary<Type, object> _fieldMValue = new();
    static readonly ConcurrentDictionary<Type, FieldInfo[]?> _allInstanceFields = new();

    /// <summary>实例字段（含私有）。失败缓存哨兵。</summary>
    public static FieldInfo? Field(Type t, string name, bool flatten = false)
    {
        var key = (t, name);
        var dic = flatten ? _fieldsFlat : _fields;
        if (dic.TryGetValue(key, out var cached)) return cached as FieldInfo;
        FieldInfo? f = null;
        try { f = flatten ? t.GetField(name, FlatFlags) : t.GetField(name, Flags); } catch { }
        dic.TryAdd(key, f ?? (object)Missing.Instance);
        return f;
    }

    /// <summary>实例属性（含私有）。失败缓存哨兵。</summary>
    public static PropertyInfo? Prop(Type t, string name)
    {
        var key = (t, name);
        if (_props.TryGetValue(key, out var cached)) return cached as PropertyInfo;
        PropertyInfo? p = null;
        try { p = t.GetProperty(name, Flags); } catch { }
        _props.TryAdd(key, p ?? (object)Missing.Instance);
        return p;
    }

    /// <summary>实例方法（含私有）。失败缓存哨兵。</summary>
    public static MethodInfo? Method(Type t, string name, bool flatten = false)
    {
        var key = (t, name);
        var dic = flatten ? _methodsFlat : _methods;
        if (dic.TryGetValue(key, out var cached)) return cached as MethodInfo;
        MethodInfo? m = null;
        try { m = flatten ? t.GetMethod(name, FlatFlags) : t.GetMethod(name, Flags); } catch { }
        dic.TryAdd(key, m ?? (object)Missing.Instance);
        return m;
    }

    /// <summary>读取字段值（null 目标/字段不存在返回 null）。</summary>
    public static object? FieldValue(object? obj, string name, bool flatten = false)
    {
        if (obj == null) return null;
        try
        {
            var f = Field(obj.GetType(), name, flatten);
            return f?.GetValue(obj);
        }
        catch { return null; }
    }

    /// <summary>读取属性值（null 目标/属性不存在返回 null）。</summary>
    public static object? PropValue(object? obj, string name)
    {
        if (obj == null) return null;
        try
        {
            var p = Prop(obj.GetType(), name);
            return p?.GetValue(obj);
        }
        catch { return null; }
    }

    /// <summary>类型全部实例字段（含私有），按类型缓存（全字段枚举兜底路径，2026-08-27）。</summary>
    public static IReadOnlyList<FieldInfo>? InstanceFields(Type t)
    {
        if (_allInstanceFields.TryGetValue(t, out var cached)) return cached;
        FieldInfo[]? arr = null;
        try { arr = t.GetFields(Flags); } catch { }
        _allInstanceFields.TryAdd(t, arr);
        return arr;
    }

    /// <summary>GSUIBiProp 包装取值（Value 属性 → MValue 字段兜底，句柄按包装类型缓存）。</summary>
    public static object? BiPropValue(object? prop)
    {
        if (prop == null) return null;
        var t = prop.GetType();
        if (!_propValue.TryGetValue(t, out var cached))
        {
            PropertyInfo? p = null;
            try { p = t.GetProperty("Value", Flags); } catch { }
            _propValue.TryAdd(t, p ?? (object)Missing.Instance);
            cached = p ?? (object)Missing.Instance;
        }
        if (cached is PropertyInfo pv)
        {
            try
            {
                var v = pv.GetValue(prop);
                if (v != null) return v;
            }
            catch { }
        }
        if (!_fieldMValue.TryGetValue(t, out var fc))
        {
            FieldInfo? f = null;
            try { f = t.GetField("MValue", Flags); } catch { }
            _fieldMValue.TryAdd(t, f ?? (object)Missing.Instance);
            fc = f ?? (object)Missing.Instance;
        }
        if (fc is FieldInfo fv)
        {
            try { return fv.GetValue(prop); } catch { }
        }
        return null;
    }
}
