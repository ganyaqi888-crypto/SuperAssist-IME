[Setup]
AppId=SuperAssist.IME.Public.x64
AppName=超级助手输入法
AppVerName=超级助手输入法 1.6.3
AppVersion=1.6.3
AppPublisher=SuperAssist IME
AppPublisherURL=https://github.com/ganyaqi888-crypto/SuperAssist-IME
VersionInfoVersion=1.6.3.0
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
OutputBaseFilename=SuperAssist-IME-1.6.3-windows-x64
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
WelcomeLabel2=包含离线拼音、个人学习、剪贴板同步、资料库、中英翻译、实时听写和鼠标手写。联网功能需自行配置。%n%n请先添加中文（简体，中国）和微软拼音。更新前请切换到其他键盘，在通知区退出桌面助手并关闭使用旧版输入法的程序。
FinishedHeadingLabel=安装完成
FinishedLabel=按 Win + 空格选择“超级助手输入法”。如果没有出现，请先添加中文（简体，中国），再从开始菜单启用。
ButtonNext=下一步(&N)
ButtonInstall=安装(&I)
ButtonCancel=取消
ButtonFinish=完成

[Tasks]
Name: "autostart"; Description: "登录 Windows 时在通知区运行桌面助手"; Flags: unchecked

Name: "localindex"; Description: "沿用本机已有且通过校验的词频数据（仅旧版用户）"; Flags: unchecked
Name: "localhistory"; Description: "导入本机旧版选词记录和输入偏好（跳过已有文件）"; Flags: unchecked

[Dirs]
Name: "{app}\ime\engines"

[InstallDelete]
Type: files; Name: "{app}\settings\models\ocr\det.onnx"
Type: files; Name: "{app}\settings\models\ocr\rec.onnx"
Type: files; Name: "{app}\settings\models\ocr\characters.txt"
Type: dirifempty; Name: "{app}\settings\models\ocr"

[Files]
#include "files.iss"
#include "desktop-files.iss"
Source: "SuperAssist.Setup.exe"; DestDir: "{app}\ime"; Flags: ignoreversion uninsrestartdelete; AfterInstall: RegisterTip

[Icons]
Name: "{group}\超级助手输入法"; Filename: "{app}\settings\SuperAssist.Settings.exe"
Name: "{userstartup}\超级助手输入法"; Filename: "{app}\settings\SuperAssist.Settings.exe"; Parameters: "--tray"; Tasks: autostart
Name: "{group}\翻译"; Filename: "{app}\settings\SuperAssist.Settings.exe"; Parameters: "--translate"
Name: "{group}\启用超级助手输入法"; Filename: "{app}\ime\SuperAssist.Setup.exe"
Name: "{group}\开源许可"; Filename: "{app}\ime\licenses\LICENSE.txt"

[Run]
Filename: "{app}\settings\SuperAssist.Settings.exe"; Parameters: "--migrate-legacy"; Tasks: localhistory; Flags: runhidden waituntilterminated runasoriginaluser
Filename: "{app}\settings\SuperAssist.Settings.exe"; Description: "打开超级助手输入法"; Flags: postinstall nowait skipifsilent runasoriginaluser

[UninstallDelete]
Type: files; Name: "{app}\ime\english.txt"
Type: files; Name: "{app}\ime\dicts\quick.tsv"
Type: files; Name: "{app}\ime\dicts\cangjie.tsv"
Type: files; Name: "{app}\ime\dicts\wubi86.tsv"
Type: files; Name: "{app}\ime\dicts\wubi98.tsv"
Type: files; Name: "{app}\ime\SuperAssist.Local.1127.bin"
Type: files; Name: "{app}\ime\SuperAssist.Local.Context.1127.bin"

[Code]
// Avoid replacing an identical input DLL mapped into another application.
function NeedsPayload(const RelName, Expected: String): Boolean;
var
  Dest: String;
begin
  Result := True;
  Dest := ExpandConstant('{app}\ime\') + RelName;
  if FileExists(Dest) then
    try
      Result := CompareText(GetSHA256OfFile(Dest), Expected) <> 0;
    except
      Result := True;
    end;
end;

// Do not replace mapped runtime components when the bytes already match.
function NeedsDesktopFile(const RelName, Expected: String): Boolean;
var
  Dest: String;
begin
  Result := True;
  Dest := ExpandConstant('{app}\') + RelName;
  if FileExists(Dest) then
    try
      Result := CompareText(GetSHA256OfFile(Dest), Expected) <> 0;
    except
      Result := True;
    end;
end;

function Manager: String;
begin
  Result := ExpandConstant('{app}\ime\SuperAssist.Setup.exe');
end;

procedure RegisterTip;
var
  Code: Integer;
begin
  if WizardIsTaskSelected('localindex') then
    if not Exec(ExpandConstant('{app}\settings\SuperAssist.Settings.exe'),'--local-index',ExpandConstant('{app}\settings'),SW_HIDE,ewWaitUntilTerminated,Code) or (Code <> 0) then
      Log('Local index unavailable. Using the bundled model.');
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
