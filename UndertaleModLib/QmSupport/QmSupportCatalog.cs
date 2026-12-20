using System;
using System.Collections.Generic;
using System.Linq;

namespace UndertaleModLib.QmSupport;

/// <summary>One documented parameter of a qmdata/qmlua GML function.</summary>
public sealed class QmParameterInfo
{
    public string Name { get; }
    public string Type { get; }
    public bool Optional { get; }
    public string Description { get; }
    public string DescriptionZh { get; }

    public QmParameterInfo(string name, string type, string description, string descriptionZh = null, bool optional = false)
    {
        Name = name;
        Type = type;
        Optional = optional;
        Description = description ?? "";
        DescriptionZh = descriptionZh ?? description ?? "";
    }
}

/// <summary>Metadata for one qm_* or ql_* function exposed to GML.</summary>
public sealed class QmFunctionInfo
{
    public string Name { get; }
    public string Kind { get; } // "qmdata" or "qmlua"
    public string Category { get; }
    public string ReturnType { get; }
    public string Description { get; }
    public string DescriptionZh { get; }
    public IReadOnlyList<QmParameterInfo> Parameters { get; }
    public bool IsQmlua => Kind == "qmlua";

    public QmFunctionInfo(string name, string kind, string category, string returnType,
        string description, string descriptionZh, IReadOnlyList<QmParameterInfo> parameters)
    {
        Name = name;
        Kind = kind;
        Category = category;
        ReturnType = returnType;
        Description = description ?? "";
        DescriptionZh = descriptionZh ?? description ?? "";
        Parameters = parameters ?? Array.Empty<QmParameterInfo>();
    }

    public int MinArguments => Parameters.Count(p => !p.Optional);
    public int MaxArguments => Parameters.Count;
}

/// <summary>A built-in GML snippet for managing qmdata/qmlua high-performance objects.</summary>
public sealed class QmSnippetInfo
{
    public string Name { get; }
    public string Kind { get; }
    public string Body { get; }

    public QmSnippetInfo(string name, string kind, string body)
    {
        Name = name;
        Kind = kind;
        Body = body;
    }
}

/// <summary>
/// Static catalog of qmdata (qm_*) and qmlua (ql_*) GML APIs. This is intentionally kept in
/// UndertaleModLib so both UI heads (WPF and Avalonia), the compiler sugar layer, the analyzer and
/// the one-click installer share one source of truth.
/// </summary>
public static class QmSupportCatalog
{
    private static readonly Dictionary<string, QmFunctionInfo> Functions =
        new(StringComparer.Ordinal);
    private static readonly List<QmFunctionInfo> AllList = new();
    private static readonly List<QmSnippetInfo> SnippetList = new();

    // ---------------------------------------------------------------------
    // qmdata method table (mirror of qmdata/gml/methods.def; keep in sync).
    // ---------------------------------------------------------------------
    private static readonly (string Suffix, int ArgCount)[] QmMethods =
    {
        ("init", 0), ("version", 0), ("last_error", 0), ("last_error_string", 0),
        ("clear_error", 0), ("free", 1), ("kind", 1), ("is_valid", 1),
        ("vec_new", 1), ("vec_size", 1), ("vec_push", 2), ("vec_set", 3),
        ("vec_insert", 3), ("vec_get", 2), ("vec_get_type", 2), ("vec_pop", 1),
        ("vec_remove", 2), ("vec_resize", 2), ("vec_reserve", 2), ("vec_clear", 1),
        ("stack_new", 0), ("stack_size", 1), ("stack_push", 2), ("stack_pop", 1),
        ("stack_top", 1), ("stack_clear", 1), ("stack_to_vector", 1),
        ("map_new", 1), ("struct_new", 1), ("map_set", 3), ("map_get", 2),
        ("map_get_type", 2), ("map_has", 2), ("map_delete", 2), ("map_size", 1),
        ("map_keys", 1), ("map_clear", 1), ("struct_set", 3), ("struct_get", 2),
        ("struct_get_type", 2), ("struct_has", 2), ("struct_delete", 2),
        ("struct_size", 1), ("struct_keys", 1), ("struct_clear", 1),
        ("md_new", 1), ("md_rank", 1), ("md_dim", 2), ("md_size", 1), ("md_count", 1),
        ("md_is_sparse", 1), ("md_get", 2), ("md_get_type", 2), ("md_set", 3),
        ("md_delete", 2), ("md_exists", 2), ("md_clear", 1),
        ("read", 2), ("read_type", 2), ("write", 3), ("write_create", 3),
        ("exists", 2), ("delete", 2), ("clear", 1),
        ("json_parse", 1), ("json_load", 1), ("json_stringify", 2), ("json_save", 3),
        ("yaml_parse", 1), ("yaml_load", 1), ("yaml_stringify", 2), ("yaml_save", 3),
        ("xml_parse", 1), ("xml_load", 1), ("xml_stringify", 2), ("xml_save", 3),
        ("load", 1), ("save", 3), ("stringify", 2),
        ("bind", 4), ("unbind", 2), ("unbind_all", 1), ("purge_bindings", 0),
        ("bindings_count", 1), ("sync", 1), ("pull", 2),
    };

    // qmlua GML methods (ql_* wrappers from methods.def plus bridge/surface helpers).
    private static readonly (string Suffix, int ArgCount)[] QlMethods =
    {
        ("init", 0), ("version", 0), ("shutdown", 0), ("is_init", 0),
        ("run", 1), ("run_file", 1), ("last_error", 0), ("step", 1),
        ("obj_new", 1), ("obj_destroy", 1), ("obj_valid", 1), ("obj_count", 0),
        ("obj_handle_at", 1), ("obj_get_num", 3), ("obj_get_bool", 3), ("obj_get_string", 3),
        ("obj_set_num", 3), ("obj_set_bool", 3), ("obj_set_string", 3),
        ("obj_set_depth", 2), ("obj_get_depth", 2), ("obj_set_layer", 2), ("obj_get_layer", 2),
        ("obj_call0", 2), ("obj_call1", 3), ("obj_call2", 4), ("obj_clear", 0),
        ("band_mark_dirty", 0), ("band_dirty", 0), ("band_reset_gm", 0), ("band_add_gm", 2),
        ("band_build", 0), ("band_count", 0), ("band_depth", 1), ("band_layer", 1), ("band_draw", 1),
        ("collision_reset", 0), ("collision_add_gm", 8), ("collision_step", 0),
        ("collision_count", 1), ("collision_other", 2), ("collision_other_gm", 2),
        ("collision_other_object", 2),
        ("bridge_create", 0), ("bridge_start", 0), ("bridge_stop", 0), ("bridge_step", 0),
        ("bridge_draw", 0), ("bridge_cleanup", 0), ("bridge_mark_dirty", 0), ("bridge_sync", 0),
        ("bridge_end_step", 0),
        ("surface_create", 2), ("surface_free", 1), ("surface_resize", 3),
        ("surface_exists", 1), ("surface_get_width", 1), ("surface_get_height", 1),
        ("surface_set_target", 1), ("surface_reset_target", 0),
    };

    static QmSupportCatalog()
    {
        foreach ((string suffix, int argc) in QmMethods)
            AddQm(suffix, argc);
        foreach ((string suffix, int argc) in QlMethods)
            AddQl(suffix, argc);

        AddSnippets();
    }

    public static IReadOnlyList<QmFunctionInfo> All => AllList;
    public static IReadOnlyList<QmFunctionInfo> QmDataFunctions =>
        AllList.Where(f => f.Kind == "qmdata").ToArray();
    public static IReadOnlyList<QmFunctionInfo> QmLuaFunctions =>
        AllList.Where(f => f.Kind == "qmlua").ToArray();
    public static IReadOnlyList<QmSnippetInfo> Snippets => SnippetList;

    public static bool TryGetFunction(string name, out QmFunctionInfo info)
        => Functions.TryGetValue(name ?? "", out info);

    public static bool IsQmDataMethod(string suffix) => Functions.ContainsKey("qm_" + suffix);
    public static bool IsQmLuaMethod(string suffix) => Functions.ContainsKey("ql_" + suffix);

    /// <summary>Returns true if the name is a known qm_* or ql_* API name.</summary>
    public static bool IsApiFunction(string name) => Functions.ContainsKey(name ?? "");

    /// <summary>Returns the sugared namespace form (qm.vec_push / ql.obj_new), or the name itself.</summary>
    public static string ToSugaredName(string name)
    {
        if (name.StartsWith("qm_", StringComparison.Ordinal) && Functions.ContainsKey(name))
            return "qm." + name.Substring(3);
        if (name.StartsWith("ql_", StringComparison.Ordinal) && Functions.ContainsKey(name))
            return "ql." + name.Substring(3);
        return name;
    }

    // ---------------------------------------------------------------------
    // Metadata construction
    // ---------------------------------------------------------------------

    private static void AddQm(string suffix, int argc)
    {
        string name = "qm_" + suffix;
        (string[] names, string[] types) = QmParameters(suffix, argc);
        List<QmParameterInfo> parameters = new(names.Length);
        for (int i = 0; i < names.Length; i++)
            parameters.Add(new QmParameterInfo(names[i], types[i], "", ""));

        // Placeholder path APIs accept up to 8 optional numeric arguments.
        if (suffix is "read" or "read_type" or "exists" or "delete" or "write" or "write_create")
        {
            parameters.Add(new QmParameterInfo("placeholder_args", "Real...",
                "Optional numeric arguments for @[?] placeholders (at most 8).",
                "用于 @[?] 占位符的可选数值参数（最多 8 个）。", optional: true));
        }

        string category = QmCategory(suffix);
        string ret = QmReturnType(suffix);
        (string en, string zh) = DescribeQm(suffix);
        QmFunctionInfo info = new(name, "qmdata", category, ret, en, zh, parameters);
        Functions[name] = info;
        AllList.Add(info);
    }

    private static void AddQl(string suffix, int argc)
    {
        string name = "ql_" + suffix;
        (string[] names, string[] types) = QlParameters(suffix, argc);
        List<QmParameterInfo> parameters = new(names.Length);
        for (int i = 0; i < names.Length; i++)
            parameters.Add(new QmParameterInfo(names[i], types[i], "", ""));

        string category = QlCategory(suffix);
        string ret = QlReturnType(suffix);
        (string en, string zh) = DescribeQl(suffix);
        QmFunctionInfo info = new(name, "qmlua", category, ret, en, zh, parameters);
        Functions[name] = info;
        AllList.Add(info);
    }

    private static string QmCategory(string s)
    {
        if (s.StartsWith("vec_", StringComparison.Ordinal)) return "Vector";
        if (s.StartsWith("stack_", StringComparison.Ordinal)) return "Stack";
        if (s.StartsWith("map_", StringComparison.Ordinal)) return "HashMap";
        if (s.StartsWith("struct_", StringComparison.Ordinal)) return "Struct";
        if (s.StartsWith("md_", StringComparison.Ordinal)) return "MultiDimArray";
        if (s.StartsWith("json_", StringComparison.Ordinal)) return "JSON";
        if (s.StartsWith("yaml_", StringComparison.Ordinal)) return "YAML";
        if (s.StartsWith("xml_", StringComparison.Ordinal)) return "XML";
        if (s is "bind" or "unbind" or "unbind_all" or "purge_bindings" or "bindings_count" or "sync" or "pull")
            return "Binding";
        if (s is "read" or "read_type" or "write" or "write_create" or "exists" or "delete" or "clear")
            return "Path";
        if (s is "load" or "save" or "stringify") return "Serialization";
        return "Core";
    }

    private static string QlCategory(string s)
    {
        if (s.StartsWith("obj_", StringComparison.Ordinal)) return "Object";
        if (s.StartsWith("band_", StringComparison.Ordinal)) return "DepthBand";
        if (s.StartsWith("collision_", StringComparison.Ordinal)) return "Collision";
        if (s.StartsWith("bridge_", StringComparison.Ordinal)) return "Bridge";
        if (s.StartsWith("surface_", StringComparison.Ordinal)) return "Surface";
        if (s is "run" or "run_file" or "last_error" or "step") return "Script";
        return "Core";
    }

    private static string QmReturnType(string s)
    {
        if (s is "version" or "last_error_string") return "String";
        if (s.EndsWith("_stringify", StringComparison.Ordinal)) return "String";
        if (s is "json_stringify" or "yaml_stringify" or "xml_stringify") return "String";
        if (s.EndsWith("_new", StringComparison.Ordinal) || s is "json_parse" or "yaml_parse" or "xml_parse"
            or "json_load" or "yaml_load" or "xml_load" or "load" or "map_keys" or "struct_keys" or "stack_to_vector")
            return "Handle";
        if (s is "read" or "vec_get" or "vec_pop" or "stack_pop" or "stack_top" or "map_get" or "struct_get"
            or "md_get")
            return "Variant";
        if (s is "last_error" or "kind" or "is_valid" or "free" or "clear_error" or "vec_size" or "vec_push"
            or "vec_set" or "vec_insert" or "vec_get_type" or "vec_remove" or "vec_resize" or "vec_reserve"
            or "vec_clear" or "stack_size" or "stack_push" or "stack_clear" or "map_set" or "map_get_type"
            or "map_has" or "map_delete" or "map_size" or "map_clear" or "struct_set" or "struct_get_type"
            or "struct_has" or "struct_delete" or "struct_size" or "struct_clear" or "md_rank" or "md_dim"
            or "md_size" or "md_count" or "md_is_sparse" or "md_get_type" or "md_set" or "md_delete"
            or "md_exists" or "md_clear" or "read_type" or "write" or "write_create" or "exists" or "delete"
            or "clear" or "json_save" or "yaml_save" or "xml_save" or "save" or "bind" or "unbind"
            or "unbind_all" or "bindings_count" or "sync" or "pull")
            return "Real";
        if (s is "purge_bindings" or "init") return "Bool";
        return "Real";
    }

    private static string QlReturnType(string s)
    {
        if (s is "version" or "last_error" or "obj_get_string" or "band_draw") return "String";
        if (s is "obj_get_num" or "obj_get_bool") return "Variant";
        if (s is "obj_new" or "obj_handle_at" or "surface_create") return "Real";
        if (s.StartsWith("surface_get_", StringComparison.Ordinal)) return "Real";
        return "Real";
    }

    private static (string[] Names, string[] Types) QmParameters(string s, int argc)
    {
        // Explicit names for the path/serialization/binding APIs first.
        switch (s)
        {
            case "free": return (new[] { "handle" }, new[] { "Handle" });
            case "kind": return (new[] { "handle" }, new[] { "Handle" });
            case "is_valid": return (new[] { "handle" }, new[] { "Handle" });
            case "vec_new": return (new[] { "capacity" }, new[] { "Real" });
            case "vec_push": return (new[] { "handle", "value" }, new[] { "Handle", "Variant" });
            case "vec_set": return (new[] { "handle", "index", "value" }, new[] { "Handle", "Real", "Variant" });
            case "vec_insert": return (new[] { "handle", "index", "value" }, new[] { "Handle", "Real", "Variant" });
            case "vec_get": return (new[] { "handle", "index" }, new[] { "Handle", "Real" });
            case "vec_get_type": return (new[] { "handle", "index" }, new[] { "Handle", "Real" });
            case "vec_remove": return (new[] { "handle", "index" }, new[] { "Handle", "Real" });
            case "vec_resize": return (new[] { "handle", "size" }, new[] { "Handle", "Real" });
            case "vec_reserve": return (new[] { "handle", "capacity" }, new[] { "Handle", "Real" });
            case "md_new": return (new[] { "shape" }, new[] { "String" });
            case "md_dim": return (new[] { "handle", "axis" }, new[] { "Handle", "Real" });
            case "md_get": return (new[] { "handle", "indices" }, new[] { "Handle", "String" });
            case "md_get_type": return (new[] { "handle", "indices" }, new[] { "Handle", "String" });
            case "md_set": return (new[] { "handle", "indices", "value" }, new[] { "Handle", "String", "Variant" });
            case "md_delete": return (new[] { "handle", "indices" }, new[] { "Handle", "String" });
            case "md_exists": return (new[] { "handle", "indices" }, new[] { "Handle", "String" });
            case "read": return (new[] { "doc", "path" }, new[] { "Handle", "String" });
            case "read_type": return (new[] { "doc", "path" }, new[] { "Handle", "String" });
            case "write": return (new[] { "doc", "path", "value" }, new[] { "Handle", "String", "Variant" });
            case "write_create": return (new[] { "doc", "path", "value" }, new[] { "Handle", "String", "Variant" });
            case "exists": return (new[] { "doc", "path" }, new[] { "Handle", "String" });
            case "delete": return (new[] { "doc", "path" }, new[] { "Handle", "String" });
            case "clear": return (new[] { "doc" }, new[] { "Handle" });
            case "json_parse": case "yaml_parse": case "xml_parse":
                return (new[] { "text" }, new[] { "String" });
            case "json_load": case "yaml_load": case "xml_load": case "load":
                return (new[] { "path" }, new[] { "String" });
            case "json_stringify": case "yaml_stringify": case "xml_stringify": case "stringify":
                return (new[] { "doc", "pretty" }, new[] { "Handle", "Bool" });
            case "json_save": case "yaml_save": case "xml_save": case "save":
                return (new[] { "doc", "path", "pretty" }, new[] { "Handle", "String", "Bool" });
            case "bind": return (new[] { "doc", "path", "instance", "field" }, new[] { "Handle", "String", "Real", "String" });
            case "unbind": return (new[] { "instance", "field" }, new[] { "Real", "String" });
            case "unbind_all": return (new[] { "instance" }, new[] { "Real" });
            case "bindings_count": return (new[] { "instance" }, new[] { "Real" });
            case "sync": return (new[] { "instance" }, new[] { "Real" });
            case "pull": return (new[] { "instance", "field" }, new[] { "Real", "String" });
        }

        if (s.StartsWith("vec_", StringComparison.Ordinal))
        {
            string op = s.Substring(4);
            return op is "size" or "pop" or "clear"
                ? (new[] { "handle" }, new[] { "Handle" })
                : (GenericNames(argc), GenericTypes(argc));
        }
        if (s.StartsWith("stack_", StringComparison.Ordinal))
        {
            string op = s.Substring(6);
            if (op is "size" or "pop" or "top" or "clear" or "to_vector")
                return (new[] { "handle" }, new[] { "Handle" });
            if (op == "push")
                return (new[] { "handle", "value" }, new[] { "Handle", "Variant" });
        }
        if (s.StartsWith("map_", StringComparison.Ordinal) || s.StartsWith("struct_", StringComparison.Ordinal))
        {
            string op = s.StartsWith("map_", StringComparison.Ordinal) ? s.Substring(4) : s.Substring(7);
            switch (op)
            {
                case "new": return (new[] { "capacity" }, new[] { "Real" });
                case "set": return (new[] { "handle", "key", "value" }, new[] { "Handle", "Variant", "Variant" });
                case "get": case "get_type": case "has": case "delete":
                    return (new[] { "handle", "key" }, new[] { "Handle", "Variant" });
                case "size": case "keys": case "clear":
                    return (new[] { "handle" }, new[] { "Handle" });
            }
        }
        if (s.StartsWith("md_", StringComparison.Ordinal))
        {
            string op = s.Substring(3);
            switch (op)
            {
                case "rank": case "size": case "count": case "is_sparse": case "clear":
                    return (new[] { "handle" }, new[] { "Handle" });
            }
        }

        return (GenericNames(argc), GenericTypes(argc));
    }

    private static (string[] Names, string[] Types) QlParameters(string s, int argc)
    {
        switch (s)
        {
            case "run": return (new[] { "code" }, new[] { "String" });
            case "run_file": return (new[] { "path" }, new[] { "String" });
            case "step": return (new[] { "delta_time" }, new[] { "Real" });
            case "obj_new": return (new[] { "class_name" }, new[] { "String" });
            case "obj_destroy": case "obj_valid": case "obj_handle_at":
                return (new[] { "handle" }, new[] { "Handle" });
            case "obj_get_num": case "obj_get_bool":
                return (new[] { "handle", "field", "fallback" }, new[] { "Handle", "String", "Variant" });
            case "obj_get_string":
                return (new[] { "handle", "field", "fallback" }, new[] { "Handle", "String", "String" });
            case "obj_set_num": case "obj_set_bool":
                return (new[] { "handle", "field", "value" }, new[] { "Handle", "String", "Variant" });
            case "obj_set_string":
                return (new[] { "handle", "field", "value" }, new[] { "Handle", "String", "String" });
            case "obj_set_depth": case "obj_set_layer":
                return (new[] { "handle", "value" }, new[] { "Handle", "Real" });
            case "obj_get_depth": case "obj_get_layer":
                return (new[] { "handle", "fallback" }, new[] { "Handle", "Real" });
            case "obj_call0": return (new[] { "handle", "method" }, new[] { "Handle", "String" });
            case "obj_call1": return (new[] { "handle", "method", "arg0" }, new[] { "Handle", "String", "Real" });
            case "obj_call2": return (new[] { "handle", "method", "arg0", "arg1" }, new[] { "Handle", "String", "Real", "Real" });
            case "band_add_gm": return (new[] { "depth", "layer" }, new[] { "Real", "Real" });
            case "band_depth": case "band_layer": case "band_draw":
                return (new[] { "index" }, new[] { "Real" });
            case "collision_add_gm":
                return (new[] { "id", "object_index", "x", "y", "left", "top", "right", "bottom" },
                    new[] { "Real", "Real", "Real", "Real", "Real", "Real", "Real", "Real" });
            case "collision_count":
                return (new[] { "handle" }, new[] { "Handle" });
            case "collision_other": case "collision_other_gm": case "collision_other_object":
                return (new[] { "handle", "index" }, new[] { "Handle", "Real" });
            case "surface_create": return (new[] { "width", "height" }, new[] { "Real", "Real" });
            case "surface_free": case "surface_exists": case "surface_get_width":
            case "surface_get_height": case "surface_set_target":
                return (new[] { "surface" }, new[] { "Real" });
            case "surface_resize":
                return (new[] { "surface", "width", "height" }, new[] { "Real", "Real", "Real" });
        }
        return (GenericNames(argc), GenericTypes(argc));
    }

    private static string[] GenericNames(int argc)
    {
        string[] names = new string[argc];
        for (int i = 0; i < argc; i++)
            names[i] = "arg" + i;
        return names;
    }

    private static string[] GenericTypes(int argc)
    {
        string[] types = new string[argc];
        for (int i = 0; i < argc; i++)
            types[i] = i == 0 ? "Handle" : "Variant";
        return types;
    }

    private static (string En, string Zh) DescribeQm(string s)
    {
        switch (s)
        {
            case "init":
                return ("Initializes qmdata (loads qmdata.dll and defines its external functions on Windows).",
                    "初始化 qmdata（Windows 下加载 qmdata.dll 并注册外部函数）。");
            case "version":
                return ("Returns the qmdata library version string.", "返回 qmdata 库版本字符串。");
            case "last_error":
                return ("Returns the last qmdata error code (0 = no error).", "返回最近一次 qmdata 错误码（0 表示无错误）。");
            case "last_error_string":
                return ("Returns the last qmdata error message.", "返回最近一次 qmdata 错误信息。");
            case "clear_error":
                return ("Clears the qmdata error state.", "清除 qmdata 错误状态。");
            case "free":
                return ("Frees a qmdata document/container handle and its bindings.", "释放 qmdata 文档/容器句柄及其绑定。");
            case "kind":
                return ("Returns the document kind (1 Vector, 2 Stack, 3 HashMap, 4 Struct, 5 JSON, 6 XML, 7 YAML, 8 mdarray; -1 invalid).",
                    "返回文档类型（1 Vector、2 Stack、3 HashMap、4 Struct、5 JSON、6 XML、7 YAML、8 多维数组；-1 无效）。");
            case "is_valid":
                return ("Returns whether the handle is still alive.", "返回句柄是否仍然有效。");
            case "vec_new":
                return ("Creates a native Vector with optional reserved capacity.", "创建原生 Vector，可预分配容量。");
            case "vec_push":
                return ("Appends a scalar value to a Vector.", "向 Vector 末尾追加标量值。");
            case "vec_get":
                return ("Reads a Vector element (supports negative indices).", "读取 Vector 元素（支持负下标）。");
            case "vec_set":
                return ("Overwrites an existing Vector element.", "覆盖已有 Vector 元素。");
            case "md_new":
                return ("Creates a sparse-on-demand multi-dimensional array. shape is comma-separated axis lengths, e.g. \"4,5,6\".",
                    "创建按需稀疏的多维数组；shape 为逗号分隔各轴长度，如 \"4,5,6\"。");
            case "md_get":
                return ("Reads an mdarray cell by comma-separated indices (negative indices allowed).",
                    "按逗号分隔下标读取多维数组单元格（支持负下标）。");
            case "md_set":
                return ("Writes an mdarray cell; writing undefined deletes it. Dense/sparse conversion is automatic.",
                    "写入多维数组单元格；写入 undefined 等于删除；自动在稀疏/稠密间切换。");
            case "read":
                return ("Reads a scalar by path. Supports @[?] placeholders with extra numeric arguments to reuse the parsed path cache.",
                    "按路径读取标量；支持 @[?] 占位符并追加数值参数，以复用路径解析缓存。");
            case "read_type":
                return ("Returns the value type at a path (including containers), -1 when missing.",
                    "返回路径处的值类型（含容器），不存在返回 -1。");
            case "write":
                return ("Writes an existing scalar path; does not create missing nodes.", "写入已存在的标量路径，不创建缺失节点。");
            case "write_create":
                return ("Writes a path, creating missing intermediate keys/elements where supported.",
                    "写入路径，并在支持时创建缺失的中间键/元素。");
            case "exists":
                return ("Checks whether a path exists (supports @[?] placeholders).", "检查路径是否存在（支持 @[?] 占位符）。");
            case "delete":
                return ("Deletes a node at a path (supports @[?] placeholders).", "删除路径节点（支持 @[?] 占位符）。");
            case "clear":
                return ("Clears a Vector/Stack/HashMap/Struct/mdarray root.", "清空 Vector/Stack/HashMap/Struct/多维数组根。");
            case "bind":
                return ("Binds a scalar document path to a GML instance field and immediately pushes the value. Field names cannot start with __qm_.",
                    "将文档标量路径绑定到 GML 实例字段并立即推送初值；字段名不能以 __qm_ 开头。");
            case "pump":
                return ("Applies queued Windows binding writes to GML instances (automatic in wrappers).",
                    "将 Windows 延迟写入队列应用到 GML 实例（包装函数自动调用）。");
            case "sync":
                return ("Re-pushes all bindings for an instance (-1 = all instances).", "重新推送实例的全部绑定（-1 表示全部实例）。");
            case "pull":
                return ("Pulls an instance field value back into all bound document paths.", "从实例字段读回并写入所有绑定它的文档路径。");
        }

        if (s.StartsWith("vec_", StringComparison.Ordinal))
            return ("Native Vector operation (qmdata high-performance container).", "原生 Vector 操作（qmdata 高性能容器）。");
        if (s.StartsWith("stack_", StringComparison.Ordinal))
            return ("Native Stack operation (qmdata high-performance container).", "原生 Stack 操作（qmdata 高性能容器）。");
        if (s.StartsWith("map_", StringComparison.Ordinal))
            return ("Native HashMap operation (qmdata high-performance container).", "原生 HashMap 操作（qmdata 高性能容器）。");
        if (s.StartsWith("struct_", StringComparison.Ordinal))
            return ("Native Struct operation (qmdata high-performance container).", "原生 Struct 操作（qmdata 高性能容器）。");
        if (s.StartsWith("md_", StringComparison.Ordinal))
            return ("Multi-dimensional array operation (hash-sparse / dense auto-switching).", "多维数组操作（哈希稀疏/稠密切换）。");
        if (s.StartsWith("json_", StringComparison.Ordinal))
            return ("JSON parse/load/stringify/save.", "JSON 解析/加载/序列化/保存。");
        if (s.StartsWith("yaml_", StringComparison.Ordinal))
            return ("YAML parse/load/stringify/save.", "YAML 解析/加载/序列化/保存。");
        if (s.StartsWith("xml_", StringComparison.Ordinal))
            return ("XML parse/load/stringify/save (paths start with /root).", "XML 解析/加载/序列化/保存（路径以 /root 开头）。");
        if (s is "load" or "save" or "stringify")
            return ("Format-automatic load/save/stringify.", "按格式自动加载/保存/序列化。");
        if (s is "unbind" or "unbind_all" or "purge_bindings" or "bindings_count")
            return ("GML instance binding management.", "GML 实例绑定管理。");
        return ("qmdata operation.", "qmdata 操作。");
    }

    private static (string En, string Zh) DescribeQl(string s)
    {
        switch (s)
        {
            case "init":
                return ("Initializes qmlua (LuaJIT state and qmlua.dll external functions).", "初始化 qmlua（LuaJIT 状态及 qmlua.dll 外部函数）。");
            case "shutdown":
                return ("Shuts down Lua and releases bridge objects/state.", "关闭 Lua 并释放桥接对象与状态。");
            case "run":
                return ("Runs Lua source code.", "运行 Lua 源码。");
            case "run_file":
                return ("Loads and runs a Lua script file.", "加载并运行 Lua 脚本文件。");
            case "last_error":
                return ("Returns the last qmlua error message.", "返回最近一次 qmlua 错误信息。");
            case "step":
                return ("Advances Lua update callbacks by delta time (QmBridgeLayer calls this automatically).",
                    "按 delta time 步进 Lua update 回调（QmBridgeLayer 自动调用）。");
            case "obj_new":
                return ("Spawns a Lua class object (Qm.spawn) and returns its numeric handle, or 0 on failure.",
                    "生成 Lua 类对象（Qm.spawn）并返回数值句柄，失败返回 0。");
            case "obj_destroy":
                return ("Destroys a Lua object handle immediately. For per-frame spawns prefer pooling objects and reusing them.",
                    "立即销毁 Lua 对象句柄；逐帧创建时建议用对象池复用。");
            case "obj_valid":
                return ("Returns whether an object handle is still alive.", "返回对象句柄是否仍然有效。");
            case "obj_handle_at":
                return ("Returns the handle of active object at index (stable snapshot order within a frame).",
                    "返回活跃对象列表中指定索引的句柄（同一帧内顺序稳定）。");
            case "obj_get_num":
                return ("Reads a numeric/bool Lua object field with a fallback.", "读取 Lua 对象数值/布尔字段，可提供 fallback。");
            case "obj_set_num":
                return ("Writes a numeric Lua object field.", "写入 Lua 对象数值字段。");
            case "obj_get_string":
                return ("Reads a string Lua object field with a fallback.", "读取 Lua 对象字符串字段，可提供 fallback。");
            case "obj_set_string":
                return ("Writes a string Lua object field.", "写入 Lua 对象字符串字段。");
            case "obj_call0":
                return ("Calls obj:method() in Lua; returns 1 on success, 0 on error.", "调用 Lua 对象方法 obj:method()；成功返回 1，失败返回 0。");
            case "obj_call1":
                return ("Calls obj:method(arg0) in Lua; at most two numeric arguments are supported.",
                    "调用 Lua 对象方法 obj:method(arg0)；最多支持两个数值参数。");
            case "obj_call2":
                return ("Calls obj:method(arg0, arg1) in Lua; return values are ignored, use fields for results.",
                    "调用 Lua 对象方法 obj:method(arg0, arg1)；忽略返回值，结果请写字段。");
            case "collision_add_gm":
                return ("Adds a GM instance (id, object_index, x, y, bbox l/t/r/b) to this frame's collision set.",
                    "向本帧碰撞集合添加 GM 实例（id、object_index、x、y、包围盒四边）。");
            case "collision_step":
                return ("Runs Lua-vs-Lua and Lua-vs-GM collision detection and callbacks. QmBridgeLayer calls this automatically in End Step.",
                    "执行 Lua 与 Lua、Lua 与 GM 的碰撞检测及回调；QmBridgeLayer 在 End Step 自动调用。");
            case "collision_count":
                return ("Number of collision hits for an object in the current frame.", "返回当前帧对象的碰撞命中数量。");
            case "collision_other":
                return ("Returns the other Lua object handle for a hit, or 0 for a GM hit.", "返回命中的另一 Lua 对象句柄；GM 命中返回 0。");
            case "collision_other_gm":
                return ("Returns the GM instance id for a hit, or 0 for a Lua hit.", "返回命中的 GM 实例 id；Lua 命中返回 0。");
            case "collision_other_object":
                return ("Returns the GM object_index for a GM hit, or 0 otherwise.", "返回命中的 GM 对象 object_index；否则返回 0。");
            case "band_add_gm":
                return ("Registers a GM depth/layer anchor for ordering Lua object draws.", "注册 GM 深度/图层锚点，用于安排 Lua 对象绘制顺序。");
            case "band_build":
                return ("Rebuilds depth bands after object/band changes.", "对象或深度带变化后重建深度带。");
            case "band_draw":
                return ("Returns the encoded draw command string for a band (used by QmBridgeLayer).",
                    "返回深度带的编码绘制命令字符串（QmBridgeLayer 使用）。");
            case "band_mark_dirty":
                return ("Marks the depth-band layout dirty for the next sync.", "标记深度带布局为脏，下次同步时重建。");
            case "bridge_create":
                return ("Initializes the persistent QmBridgeLayer controller state.", "初始化持久 QmBridgeLayer 控制器状态。");
            case "bridge_step":
                return ("Bridge Step event: syncs bands and advances Lua updates.", "桥接 Step 事件：同步深度带并步进 Lua 更新。");
            case "bridge_draw":
                return ("Bridge Draw event: replays qmlua draw commands in depth order.", "桥接 Draw 事件：按深度顺序回放 qmlua 绘制命令。");
            case "bridge_cleanup":
                return ("Bridge Clean Up event: releases controller state.", "桥接 Clean Up 事件：释放控制器状态。");
            case "bridge_end_step":
                return ("Bridge End Step event: collects GM instances for collision and runs ql_collision_step.",
                    "桥接 End Step 事件：收集 GM 实例碰撞集合并调用 ql_collision_step。");
            case "surface_create":
                return ("Creates a real GML surface for Lua draw commands.", "为 Lua 绘制创建真实的 GML surface。");
            case "surface_free":
                return ("Frees a GML surface created by ql_surface_create.", "释放 ql_surface_create 创建的 GML surface。");
            case "surface_resize":
                return ("Resizes a GML surface created by ql_surface_create.", "调整 ql_surface_create 创建的 surface 大小。");
            case "surface_set_target":
                return ("Sets a GML surface as the current draw target for the bridge.", "将 GML surface 设为桥接当前绘制目标。");
            case "surface_reset_target":
                return ("Resets the GML draw target to the application surface.", "将绘制目标恢复为应用表面。");
        }

        if (s.StartsWith("obj_", StringComparison.Ordinal))
            return ("qmlua high-performance object operation (handles live in Lua/native memory).",
                "qmlua 高性能对象操作（对象存于 Lua/原生内存，由数值句柄访问）。");
        if (s.StartsWith("band_", StringComparison.Ordinal))
            return ("Depth-band ordering operation.", "深度带排序操作。");
        if (s.StartsWith("bridge_", StringComparison.Ordinal))
            return ("QmBridgeLayer bridge lifecycle/event operation.", "QmBridgeLayer 桥接生命周期/事件操作。");
        if (s.StartsWith("surface_", StringComparison.Ordinal))
            return ("GML surface owner operation for Lua drawing.", "供 Lua 绘制使用的 GML surface 管理操作。");
        return ("qmlua operation.", "qmlua 操作。");
    }

    private static void AddSnippets()
    {
        SnippetList.Add(new QmSnippetInfo("QmData: Vector + cleanup", "qmdata", """
            var _v = qm_vec_new(16);
            qm_vec_push(_v, 0);
            var _first = qm_vec_get(_v, 0);
            qm_free(_v);
            """));
        SnippetList.Add(new QmSnippetInfo("QmData: Path placeholder loop", "qmdata", """
            // @[?] keeps the parsed path template cached; append numeric args instead of concatenating strings.
            for (var i = 0; i < qm_vec_size(_rows); i++) {
                var _name = qm_read(_doc, @.items[?].name, i);
            }
            """));
        SnippetList.Add(new QmSnippetInfo("QmData: Multi-dimensional array", "qmdata", """
            var _grid = qm_md_new("32,32");
            qm_md_set(_grid, "3,4", 7);
            var _value = qm_md_get(_grid, "3,4");
            if (qm_md_exists(_grid, "3,4")) qm_md_delete(_grid, "3,4");
            qm_free(_grid);
            """));
        SnippetList.Add(new QmSnippetInfo("QmData: JSON load + binding", "qmdata", """
            var _save = qm_json_load("save.json");
            qm_bind(_save, @.player.hp, id, "hp");
            // Document writes push to bound fields at wrapper return; pull when the field changes.
            qm_pull(id, "hp");
            qm_json_save(_save, "save.json", true);
            qm_free(_save);
            """));
        SnippetList.Add(new QmSnippetInfo("QmLua: Object pool + cleanup", "qmlua", """
            // Create once, reuse via fields/methods instead of ql_obj_new each Step.
            var _enemy = ql_obj_new("Enemy");
            ql_obj_set_num(_enemy, "x", 100);
            ql_obj_set_num(_enemy, "y", 50);
            ql_obj_set_num(_enemy, "active", 1);
            // ... reuse later with ql_obj_set_num / ql_obj_call1
            ql_obj_destroy(_enemy);
            """));
        SnippetList.Add(new QmSnippetInfo("QmLua: Batched object call", "qmlua", """
            var _n = ql_obj_count();
            for (var i = 0; i < _n; i++) {
                var _h = ql_obj_handle_at(i);
                if (ql_obj_valid(_h)) ql_obj_call2(_h, "set_target", 100, 200);
            }
            """));
        SnippetList.Add(new QmSnippetInfo("QmLua: Collision query", "qmlua", """
            var _hits = ql_collision_count(id);
            for (var i = 0; i < _hits; i++) {
                var _other = ql_collision_other(id, i);
                if (_other != 0) {
                    // Lua object hit
                } else {
                    var _gm = ql_collision_other_gm(id, i);
                    var _obj = ql_collision_other_object(id, i);
                }
            }
            """));
        SnippetList.Add(new QmSnippetInfo("QmLua: Bridge start/stop", "qmlua", """
            ql_init();
            ql_bridge_start();
            // ... ql_run_file("scripts/game.lua");
            // On room/game end:
            ql_bridge_stop();
            ql_shutdown();
            """));
    }
}
