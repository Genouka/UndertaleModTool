using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;

namespace UndertaleModLib.QmSupport;

public sealed class QmInstallOptions
{
    public bool IncludeQmData { get; set; } = true;
    public bool IncludeQmLua { get; set; } = true;

    /// <summary>Deploy qmdata.dll/qmlua.dll next to data.win (Windows runtime).</summary>
    public bool DeployWindowsDlls { get; set; } = true;

    /// <summary>Directory containing data.win / the game executable.</summary>
    public string TargetDirectory { get; set; }

    /// <summary>True selects 64-bit DLLs, false selects 32-bit DLLs.</summary>
    public bool Is64Bit { get; set; } = true;
}

public sealed class QmInstallResult
{
    public int QmDataScripts { get; set; }
    public int QmLuaScripts { get; set; }
    public bool BridgeObjectCreated { get; set; }
    public bool QmDataDllDeployed { get; set; }
    public bool QmLuaDllDeployed { get; set; }
    public List<string> Messages { get; } = new();

    public string Summary
    {
        get
        {
            StringBuilder sb = new();
            sb.Append($"qmdata scripts: {QmDataScripts}, qmlua scripts: {QmLuaScripts}");
            if (BridgeObjectCreated) sb.Append(", QmBridgeLayer ready");
            if (QmDataDllDeployed) sb.Append(", qmdata.dll deployed");
            if (QmLuaDllDeployed) sb.Append(", qmlua.dll deployed");
            return sb.ToString();
        }
    }
}

/// <summary>
/// One-click qmdata/qmlua installer for a loaded <see cref="UndertaleData"/>.
/// Imports the bundled Windows GML wrappers as scripts and (for qmlua) creates/updates the
/// persistent <c>QmBridgeLayer</c> controller object and its Create/Step/Draw/CleanUp/EndStep
/// event handlers. Optionally extracts the architecture-matched Windows DLLs next to data.win.
/// </summary>
public static class QmSupportInstaller
{
    private const string ResourceMarker = "QmSupport.Resources.";
    private const string BridgeObjectName = "QmBridgeLayer";

    public static QmInstallResult Install(UndertaleData data, QmInstallOptions options = null,
        Action<Action> mainThreadAction = null)
    {
        if (data is null)
            throw new ArgumentNullException(nameof(data));

        options ??= new QmInstallOptions();
        if (options.IncludeQmData && data.Code is null)
            throw new InvalidOperationException("The loaded data has no code entries.");
        if (mainThreadAction is null)
            mainThreadAction = static f => f();

        QmInstallResult result = new();
        CodeImportGroup imports = new(data)
        {
            AutoCreateAssets = true,
            MainThreadAction = mainThreadAction,
        };

        bool hasQmData = false;
        bool hasQmLua = false;
        foreach (string resource in GetGmlResources())
        {
            string name = GetScriptName(resource);
            string body = ReadResourceText(resource);

            if (options.IncludeQmData && resource.StartsWith("qmdata.", StringComparison.Ordinal))
            {
                imports.QueueReplace("gml_Script_" + name, body);
                result.QmDataScripts++;
                hasQmData = true;
            }
            else if (options.IncludeQmLua && resource.StartsWith("qmlua.", StringComparison.Ordinal))
            {
                imports.QueueReplace("gml_Script_" + name, body);
                result.QmLuaScripts++;
                hasQmLua = true;
            }
        }

        if (options.IncludeQmLua && hasQmLua)
        {
            // Creating the persistent bridge controller and its event handlers mutates observable
            // data collections, so it must run on the UI thread when called from a worker thread.
            mainThreadAction(() =>
            {
                UndertaleGameObject bridge = data.GameObjects.ByName(BridgeObjectName);
                if (bridge is null)
                {
                    bridge = new UndertaleGameObject
                    {
                        Name = data.Strings.MakeString(BridgeObjectName),
                        Visible = true,
                        Solid = false,
                        Persistent = true,
                        Depth = 0,
                    };
                    data.GameObjects.Add(bridge);
                    result.BridgeObjectCreated = true;
                }
                else
                {
                    bridge.Persistent = true;
                }

                imports.QueueReplace(bridge.EventHandlerFor(EventType.Create, data), "ql_bridge_create();");
                imports.QueueReplace(bridge.EventHandlerFor(EventType.Step, EventSubtypeStep.Step, data), "ql_bridge_step();");
                imports.QueueReplace(bridge.EventHandlerFor(EventType.Draw, EventSubtypeDraw.Draw, data), "ql_bridge_draw();");
                imports.QueueReplace(bridge.EventHandlerFor(EventType.CleanUp, data), "ql_bridge_cleanup();");
                imports.QueueReplace(bridge.EventHandlerFor(EventType.Step, EventSubtypeStep.EndStep, data), "ql_bridge_end_step();");
            });
        }

        imports.Import();

        if (options.DeployWindowsDlls && !string.IsNullOrWhiteSpace(options.TargetDirectory))
        {
            Directory.CreateDirectory(options.TargetDirectory);
            if (hasQmData)
            {
                DeployDll(options.TargetDirectory, "qmdata", options.Is64Bit, "qmdata.dll");
                result.QmDataDllDeployed = true;
                result.Messages.Add("qmdata.dll -> " + Path.Combine(options.TargetDirectory, "qmdata.dll"));
            }
            if (hasQmLua)
            {
                DeployDll(options.TargetDirectory, "qmlua", options.Is64Bit, "qmlua.dll");
                result.QmLuaDllDeployed = true;
                result.Messages.Add("qmlua.dll -> " + Path.Combine(options.TargetDirectory, "qmlua.dll"));
            }
        }

        result.Messages.Add(result.Summary);
        return result;
    }

    /// <summary>
    /// Embedded manifest names look like <c>QmSupport.Resources.qmdata.qm_vec_new.gml</c>;
    /// script names must be the bare stem (<c>qm_vec_new</c>) for cross-wrapper calls to resolve.
    /// </summary>
    public static string GetScriptName(string resource)
    {
        string relative = resource.StartsWith(ResourceMarker, StringComparison.Ordinal)
            ? resource.Substring(ResourceMarker.Length)
            : resource;
        if (relative.StartsWith("qmdata.", StringComparison.Ordinal))
            relative = relative.Substring("qmdata.".Length);
        else if (relative.StartsWith("qmlua.", StringComparison.Ordinal))
            relative = relative.Substring("qmlua.".Length);
        if (relative.EndsWith(".gml", StringComparison.OrdinalIgnoreCase))
            relative = relative.Substring(0, relative.Length - 4);
        return relative;
    }

    /// <summary>Returns the bundled GML wrapper filenames (e.g. "qmdata.qm_vec_get.gml").</summary>
    public static IReadOnlyList<string> GetGmlResources()
    {
        Assembly asm = typeof(QmSupportInstaller).Assembly;
        List<string> list = new();
        foreach (string fullName in asm.GetManifestResourceNames())
        {
            int idx = fullName.IndexOf(ResourceMarker, StringComparison.Ordinal);
            if (idx < 0) continue;
            string relative = fullName.Substring(idx + ResourceMarker.Length);
            // Default MSBuild manifest names use dots for directories: qmdata.qm_init.gml.
            if (!relative.StartsWith("qmdata.", StringComparison.Ordinal) &&
                !relative.StartsWith("qmlua.", StringComparison.Ordinal))
                continue;
            if (!relative.EndsWith(".gml", StringComparison.OrdinalIgnoreCase))
                continue;
            list.Add(relative);
        }
        list.Sort(StringComparer.Ordinal);
        return list;
    }

    public static string ReadResourceText(string relativeName)
    {
        Assembly asm = typeof(QmSupportInstaller).Assembly;
        foreach (string fullName in asm.GetManifestResourceNames())
        {
            if (fullName.EndsWith(ResourceMarker + relativeName, StringComparison.Ordinal))
            {
                using Stream stream = asm.GetManifestResourceStream(fullName);
                using StreamReader reader = new(stream, Encoding.UTF8);
                return reader.ReadToEnd();
            }
        }
        throw new InvalidOperationException("Embedded qmdata/qmlua resource not found: " + relativeName);
    }

    private static void DeployDll(string targetDirectory, string baseName, bool is64Bit, string destinationName)
    {
        Assembly asm = typeof(QmSupportInstaller).Assembly;
        string resourceName = baseName + (is64Bit ? "_x64.dll" : "_x86.dll");
        string fullName = null;
        foreach (string name in asm.GetManifestResourceNames())
        {
            if (name.EndsWith(ResourceMarker + resourceName, StringComparison.Ordinal))
            {
                fullName = name;
                break;
            }
        }
        if (fullName is null)
            throw new InvalidOperationException("Embedded runtime DLL not found: " + resourceName);

        string destination = Path.Combine(targetDirectory, destinationName);
        string temporary = destination + ".tmp";
        using (Stream input = asm.GetManifestResourceStream(fullName)!)
        using (FileStream output = File.Create(temporary))
            input.CopyTo(output);
        File.Move(temporary, destination, overwrite: true);
    }

    /// <summary>
    /// Best-effort detection of a sibling game executable's PE bitness (x86 vs x64) so the matching
    /// DLL can be deployed automatically. Returns null when no executable can be inspected.
    /// </summary>
    public static bool? DetectExecutableIs64Bit(string directory, string preferredExeName = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
                return null;

            IEnumerable<string> candidates;
            if (!string.IsNullOrWhiteSpace(preferredExeName))
            {
                string preferred = Path.Combine(directory, preferredExeName);
                candidates = File.Exists(preferred) ? new[] { preferred } : Array.Empty<string>();
                if (!candidates.Any())
                    candidates = Directory.EnumerateFiles(directory, "*.exe");
            }
            else
            {
                candidates = Directory.EnumerateFiles(directory, "*.exe");
            }

            foreach (string exe in candidates.Where(p => !Path.GetFileName(p).StartsWith("UndertaleModTool", StringComparison.OrdinalIgnoreCase)))
            {
                bool? result = ReadPeIs64Bit(exe);
                if (result.HasValue)
                    return result;
            }
        }
        catch
        {
            // Detection is best effort; caller falls back to 64-bit.
        }
        return null;
    }

    private static bool? ReadPeIs64Bit(string path)
    {
        using FileStream fs = File.OpenRead(path);
        using BinaryReader reader = new(fs);
        if (fs.Length < 0x40) return null;
        if (reader.ReadUInt16() != 0x5A4D) return null; // MZ
        fs.Position = 0x3C;
        int peOffset = reader.ReadInt32();
        if (peOffset < 0 || peOffset + 6 > fs.Length) return null;
        fs.Position = peOffset;
        if (reader.ReadUInt32() != 0x00004550) return null; // PE\0\0
        ushort machine = reader.ReadUInt16();
        if (machine == 0x014C) return false; // IMAGE_FILE_MACHINE_I386
        if (machine == 0x8664 || machine == 0xAA64) return true; // AMD64 / ARM64
        return null;
    }
}
