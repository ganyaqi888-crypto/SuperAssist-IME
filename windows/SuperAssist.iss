[Setup]
AppId=SuperAssist.IME.Public.x64
AppName=超级助手输入法
AppVerName=超级助手输入法 1.2.0
AppVersion=1.2.0
AppPublisher=SuperAssist IME
AppPublisherURL=https://github.com/ganyaqi888-crypto/SuperAssist-IME
VersionInfoVersion=1.2.0.0
VersionInfoDescription=SuperAssist IME
DefaultDirName={autopf}\SuperAssist
DefaultGroupName=超级助手输入法
UsePreviousAppDir=no
DisableWelcomePage=no
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0
ChangesEnvironment=no
CloseApplications=no
RestartApplications=no
UninstallDisplayIcon={app}\ime\SuperAssist.Setup.exe
SetupIconFile=SuperAssist.ico
OutputDir=distribution
OutputBaseFilename=SuperAssist-IME-1.2.0-windows-x64
Compression=lzma2/normal
SolidCompression=yes
WizardStyle=modern
SetupMutex=SuperAssistIMEPublicInstaller

[LangOptions]
LanguageName=简体中文
LanguageID=$0804
DialogFontName=Microsoft YaHei UI
WelcomeFontName=Microsoft YaHei UI

[Messages]
SetupWindowTitle=安装 %1
WelcomeLabel1=安装超级助手输入法
WelcomeLabel2=此版本提供 Windows 离线拼音和本机学习。请先在系统中添加中文（简体，中国）和微软拼音。%n%n本安装包不包含 Android 版的翻译、资料库和剪贴板服务。更新前请切换到其他键盘并退出使用本输入法的应用。
FinishedHeadingLabel=安装完成
FinishedLabel=按 Win + 空格选择“超级助手输入法”。如果没有出现，请先添加中文（简体，中国），再从开始菜单启用。
ButtonNext=下一步(&N)
ButtonInstall=安装(&I)
ButtonCancel=取消
ButtonFinish=完成

[Files]
#include "files.iss"
Source: "SuperAssist.Setup.exe"; DestDir: "{app}\ime"; Flags: ignoreversion uninsrestartdelete; AfterInstall: RegisterTip

[Icons]
Name: "{group}\启用超级助手输入法"; Filename: "{app}\ime\SuperAssist.Setup.exe"
Name: "{group}\开源许可"; Filename: "{app}\ime\licenses\LICENSE.txt"

[Code]
function Manager: String;
begin
  Result := ExpandConstant('{app}\ime\SuperAssist.Setup.exe');
end;

procedure RegisterTip;
var
  Code: Integer;
begin
  if not Exec(Manager,'--register',ExpandConstant('{app}\ime'),SW_HIDE,ewWaitUntilTerminated,Code) or (Code <> 0) then
    RaiseException('无法注册输入法，请检查系统语言及安装权限。错误码 ' + IntToStr(Code));
  if not ExecAsOriginalUser(Manager,'--enable',ExpandConstant('{app}\ime'),SW_HIDE,ewWaitUntilTerminated,Code) or (Code <> 0) then
    Log('Enable the keyboard manually from the Start menu.');
end;

procedure CurUninstallStepChanged(Current: TUninstallStep);
var
  Code: Integer;
begin
  if (Current = usUninstall) and FileExists(Manager) then begin
    if not Exec(Manager,'--remove',ExpandConstant('{app}\ime'),SW_HIDE,ewWaitUntilTerminated,Code) or ((Code <> 0) and (Code <> 40)) then
      RaiseException('无法注销输入法。请先切换键盘并退出正在使用它的应用。');
  end;
end;
