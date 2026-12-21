[Setup]
AppId=SuperAssist.IME.Public.x64
AppName=超级助手输入法
AppVerName=超级助手输入法 1.3.0
AppVersion=1.3.0
AppPublisher=SuperAssist IME
AppPublisherURL=https://github.com/ganyaqi888-crypto/SuperAssist-IME
VersionInfoVersion=1.3.0.0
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
OutputBaseFilename=SuperAssist-IME-1.3.0-windows-x64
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
WelcomeLabel2=包含离线拼音、个人学习、剪贴板同步、资料库、中英翻译、听写和图片识字。联网功能需自行配置。%n%n请先添加中文（简体，中国）和微软拼音。更新前请切换到其他键盘，在通知区退出桌面助手并关闭使用旧版输入法的程序。
FinishedHeadingLabel=安装完成
FinishedLabel=按 Win + 空格选择“超级助手输入法”。如果没有出现，请先添加中文（简体，中国），再从开始菜单启用。
ButtonNext=下一步(&N)
ButtonInstall=安装(&I)
ButtonCancel=取消
ButtonFinish=完成

[Tasks]
Name: "autostart"; Description: "登录 Windows 时在通知区运行桌面助手"; Flags: unchecked

[Files]
#include "files.iss"
#include "desktop-files.iss"
Source: "SuperAssist.Setup.exe"; DestDir: "{app}\ime"; Flags: ignoreversion uninsrestartdelete; AfterInstall: RegisterTip

[Icons]
Name: "{group}\超级助手输入法"; Filename: "{app}\settings\SuperAssist.Settings.exe"
Name: "{userstartup}\超级助手输入法"; Filename: "{app}\settings\SuperAssist.Settings.exe"; Parameters: "--tray"; Tasks: autostart
Name: "{group}\启用超级助手输入法"; Filename: "{app}\ime\SuperAssist.Setup.exe"
Name: "{group}\开源许可"; Filename: "{app}\ime\licenses\LICENSE.txt"

[Run]
Filename: "{app}\settings\SuperAssist.Settings.exe"; Description: "打开超级助手输入法"; Flags: postinstall nowait skipifsilent runasoriginaluser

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
