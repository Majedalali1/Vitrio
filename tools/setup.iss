; VitrioSetup.exe. After "dotnet publish … -o publish":
;   python tools/setup-art.py publish/art
;   ISCC /DVersion=3.9.0 tools\setup.iss          -> publish\VitrioSetup.exe
; The program updates itself afterwards; the setup is for the first time, and for taking it away again.
; "VitrioSetup.exe" without a dash on purpose: in a release's list it must come after Vitrio.exe, because copies
; up to 3.3 take the first .exe there as their update.

#ifndef Version
  #error Say which version: /DVersion=3.9.0
#endif
#ifndef Exe
  #define Exe "..\publish\Vitrio.exe"
#endif
#ifndef Out
  #define Out "..\publish"
#endif
; A try-out that needs no admin rights and touches nothing real: /DTry=folder
#ifdef Try
  #define Names "Local\VitrioTry_"
  #define SettingsDir Try + "\settings"
  #define Before "Local\VitrioTry_Before"
#else
  #define Names "Global\Vitrio_"
  #define SettingsDir "{userappdata}\Vitrio"
  ; what copies up to 3.3 call themselves while they run
  #define Before "Global\GameHUD_SingleInstance"
#endif

[Setup]
#ifdef Try
AppId=VitrioTry
PrivilegesRequired=lowest
DefaultDirName={#Try}\program
UsePreviousAppDir=no
#else
AppId={{7C1B4E52-93A6-4D0E-8F27-5A1D6E0B9C34}
PrivilegesRequired=admin
DefaultDirName={autopf}\Vitrio
#endif
AppName=Vitrio
AppVersion={#Version}
AppVerName=Vitrio
AppPublisher=Majed Alali
AppPublisherURL=https://github.com/Majedalali1/Vitrio
AppSupportURL=https://github.com/Majedalali1/Vitrio/issues
VersionInfoVersion={#Version}
VersionInfoDescription=Vitrio Setup
UninstallDisplayIcon={app}\Vitrio.exe
UninstallDisplayName=Vitrio
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
WizardStyle=modern dynamic
WizardImageFile={#Out}\art\side.png
WizardSmallImageFile={#Out}\art\small.png
WizardImageFileDynamicDark={#Out}\art\side.png
WizardSmallImageFileDynamicDark={#Out}\art\small.png
SetupIconFile=..\Assets\app.ico
DisableProgramGroupPage=yes
DisableReadyPage=yes
ShowLanguageDialog=yes
LanguageDetectionMethod=uilanguage
; Vitrio.exe is already packed: packing it again only takes time.
Compression=zip/1
SolidCompression=no
; We ask the running program ourselves, so that it gives the fans back before it goes.
CloseApplications=no
UsedUserAreasWarning=no
OutputDir={#Out}
OutputBaseFilename=VitrioSetup

[Languages]
Name: ar; MessagesFile: compiler:Languages\Arabic.isl
Name: en; MessagesFile: compiler:Default.isl

[CustomMessages]
ar.StillOpen=Vitrio ما زال مفتوحًا.%n%nأغلقه من أيقونته بجانب الساعة: الزر الأيمن ثم «خروج»، وبعدها اضغط «إعادة المحاولة».
en.StillOpen=Vitrio is still open.%n%nClose it from its icon next to the clock: right-click, then Exit. Then press Retry.
ar.Closing=إغلاق Vitrio…
en.Closing=Closing Vitrio…
ar.Settings=هل تريد حذف إعداداتك أيضًا؟%n%nتشمل وقت اللعب والمحادثات والخلفيات التي أضفتها. إذا اخترت «لا» فستجدها كما هي إن ثبّتّ البرنامج مرة أخرى.
en.Settings=Delete your settings, too?%n%nThat includes play time, chats and wallpapers you added. If you choose No, they'll be there if you install the program again.

[Tasks]
Name: desktop; Description: "{cm:CreateDesktopIcon}"

[Files]
Source: "{#Exe}"; DestDir: "{app}"; DestName: "Vitrio.exe"; Flags: ignoreversion; AfterInstall: TellProgram

#ifdef Try
  #define Menu Try + "\menu"
  #define Desk Try + "\desk"
  #define UserMenu Try + "\menu"
  #define UserDesk Try + "\desk"
#else
  #define Menu "{autoprograms}"
  #define Desk "{autodesktop}"
  #define UserMenu "{userprograms}"
  #define UserDesk "{userdesktop}"
#endif

[Icons]
; Not a second one next to a shortcut from before, which leads here by now.
Name: "{#Menu}\Vitrio"; Filename: "{app}\Vitrio.exe"; Check: IsNew('{#UserMenu}')
Name: "{#Desk}\Vitrio"; Filename: "{app}\Vitrio.exe"; Tasks: desktop; Check: IsNew('{#UserDesk}')

[Run]
Filename: "{app}\Vitrio.exe"; Description: "{cm:LaunchProgram,Vitrio}"; Flags: nowait postinstall skipifsilent runascurrentuser

[UninstallDelete]
; What an update leaves until the next start.
Type: files; Name: "{app}\Vitrio.old.exe"
Type: dirifempty; Name: "{app}"

[Code]
function OpenEvent(Access: LongWord; Inherit: BOOL; Name: String): THandle; external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(Event: THandle): BOOL; external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(Event: THandle): BOOL; external 'CloseHandle@kernel32.dll stdcall';

function Running: Boolean;
begin
  Result := CheckForMutexes('{#Names}SingleInstance,{#Before}');
end;

{ The file is free once the wallpaper and the fan guard, which are processes of their own, are gone as well. }
function Busy(File: String): Boolean;
var
  S: TFileStream;
begin
  Result := False;
  if FileExists(File) then
    try
      S := TFileStream.Create(File, fmOpenReadWrite or fmShareExclusive);
      S.Free;
    except
      Result := True;
    end;
end;

{ Asks the program to close, the way its own Exit does. False if it's still there and the user gave up. }
function CloseProgram: Boolean;
var
  E: THandle;
  I: Integer;
begin
  Result := True;
  repeat
    E := OpenEvent(2, False, '{#Names}Quit');
    if E <> 0 then begin
      SetEvent(E);
      CloseHandle(E);
    end;
    { A copy up to 3.3 doesn't know that event: then the message comes at once. }
    if Running and (E = 0) then I := 0 else I := 60;
    while (I > 0) and (Running or Busy(ExpandConstant('{app}\Vitrio.exe'))) do begin
      Sleep(250);
      I := I - 1;
    end;
    if not Running then Exit;
  until SuppressibleMsgBox(CustomMessage('StillOpen'), mbError, MB_RETRYCANCEL, IDCANCEL) <> IDRETRY;
  Result := False;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  WizardForm.PreparingLabel.Caption := CustomMessage('Closing');
  if not CloseProgram then Result := CustomMessage('StillOpen');
end;

procedure AskProgram(What: String);
var
  Code: Integer;
begin
#ifdef Try
  What := What + ' "{#Try}\links"';
#endif
  Exec(ExpandConstant('{app}\Vitrio.exe'), What, '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

procedure TellProgram;
begin
  AskProgram('--setup-done');
end;

function IsNew(Folder: String): Boolean;
begin
  Result := not FileExists(ExpandConstant(Folder) + '\Vitrio.lnk');
end;

function InitializeUninstall: Boolean;
begin
  Result := CloseProgram;
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
begin
  if Step = usUninstall then AskProgram('--setup-remove');
  if Step = usPostUninstall then
    if DirExists(ExpandConstant('{#SettingsDir}')) then
      if SuppressibleMsgBox(CustomMessage('Settings'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
        DelTree(ExpandConstant('{#SettingsDir}'), True, True, True);
end;
