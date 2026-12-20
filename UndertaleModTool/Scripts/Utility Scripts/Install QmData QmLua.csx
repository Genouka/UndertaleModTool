// ==UndertaleModTool==
// @name        Install QmData + QmLua
// @name:zh-Hans 安装 QmData + QmLua
// @name:zh-CN  安装 QmData + QmLua
// ==/UndertaleModTool==
using System;
using System.IO;
using UndertaleModLib.QmSupport;

EnsureDataLoaded();

if (!ScriptQuestion("Install qmdata and qmlua into the loaded data file?\nThis adds wrapper scripts, the persistent QmBridgeLayer object, and copies qmdata.dll/qmlua.dll next to data.win."))
    return;

string targetDirectory = string.IsNullOrEmpty(FilePath) ? null : Path.GetDirectoryName(FilePath);
bool is64Bit = QmSupportInstaller.DetectExecutableIs64Bit(targetDirectory, Data.GeneralInfo?.FileName?.Content) ?? true;
QmInstallOptions options = new()
{
    IncludeQmData = true,
    IncludeQmLua = true,
    DeployWindowsDlls = !string.IsNullOrWhiteSpace(targetDirectory),
    TargetDirectory = targetDirectory,
    Is64Bit = is64Bit,
};

QmInstallResult result = QmSupportInstaller.Install(Data, options);
string details = result.Summary;
if (result.Messages.Count > 0)
    details += "\n" + string.Join("\n", result.Messages);
ScriptMessage("QmData / QmLua installed.\n" + details);
