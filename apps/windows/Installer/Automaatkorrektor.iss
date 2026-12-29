; The Windows installer. Build it with build.ps1, which passes Version and Files.
; /DTest makes a separate product, so that installing can be tried beside the real one.
#ifdef Test
  #define Name "Automaatkorrektor.Test"
  #define Id "7D0B7C1E-52A5-4E0C-9C55-5C3B7F0E9A41"
#else
  #define Name "Automaatkorrektor"
  #define Id "3F6A1D92-8C4E-4B7B-A1D6-2E9F50C7B8D3"
#endif
#define Program "Automaatkorrektor.exe"

[Setup]
; Windows recognises an earlier version by AppId: never change it.
AppId={{{#Id}}
AppName={#Name}
AppVersion={#Version}
AppVerName={#Name} {#Version}
AppPublisher=Rene Pruul
AppPublisherURL=https://github.com/RenePruul/automaatkorrektor
VersionInfoVersion={#Version}
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\{#Name}
DisableDirPage=yes
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.14393
OutputBaseFilename={#Name}-{#Version}-paigaldus
SetupIconFile=..\App\Icon\automaatkorrektor.ico
UninstallDisplayIcon={app}\{#Program}
UninstallDisplayName={#Name}
WizardStyle=modern
WizardImageFile=Images\finished.png
WizardSmallImageFile=Images\small.png
Compression=lzma2/max
SolidCompression=yes

[Languages]
Name: "et"; MessagesFile: "compiler:Default.isl,Estonian.isl"

[Files]
Source: "{#Files}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#Name}"; Filename: "{app}\{#Program}"

[Run]
Filename: "{app}\{#Program}"; Description: "{cm:LaunchProgram,{#Name}}"; Flags: nowait postinstall skipifsilent

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  ApprovedKey = 'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run';

// The application closes itself, as with its own Quit button, and this waits for it.
// When it may not, as for a copy started as an administrator, the user has to close it. False when the user gives up.
function CloseApplication: Boolean;
var
  Code: Integer;
begin
  Result := True;
  while FileExists(ExpandConstant('{app}\{#Program}'))
    and Exec(ExpandConstant('{app}\{#Program}'), '--quit', '', SW_HIDE, ewWaitUntilTerminated, Code)
    and (Code = 1) do
    if SuppressibleMsgBox(CustomMessage('StillRunning'), mbError, MB_RETRYCANCEL, IDCANCEL) <> IDRETRY then
    begin
      Result := False;
      Exit;
    end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if not CloseApplication then
    Result := CustomMessage('StillRunning');
end;

// The application makes this entry itself when the user turns the setting on.
procedure RemoveAutostart;
var
  Command: String;
begin
  if RegQueryStringValue(HKCU, RunKey, '{#Name}', Command)
    and (Pos(Lowercase(ExpandConstant('"{app}\{#Program}"')), Lowercase(Command)) = 1) then
  begin
    RegDeleteValue(HKCU, RunKey, '{#Name}');
    RegDeleteValue(HKCU, ApprovedKey, '{#Name}');
  end;
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Data: String;
begin
  if Step = usUninstall then
  begin
    if not CloseApplication then
      Abort; // Nothing has been removed yet.
    RemoveAutostart;
  end
  else if Step = usPostUninstall then
  begin
    Data := ExpandConstant('{userappdata}\{#Name}');
    if DirExists(Data)
      and (SuppressibleMsgBox(CustomMessage('RemoveData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES) then
      DelTree(Data, True, True, True);
  end;
end;
