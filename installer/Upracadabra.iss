#ifndef AppVersion
  #error AppVersion must come from the release script
#endif
#ifndef PublishDir
  #error PublishDir must name the reviewed dotnet publish directory
#endif
#ifndef CandidateDir
  #error CandidateDir must name the separate candidate output directory
#endif
#define ProductAppId "{{D7A67FE3-EC90-4F6C-9E39-27EA940C0197}"

[Setup]
AppId={#ProductAppId}
AppName=Upracadabra!
AppVersion={#AppVersion}
#ifdef DevPreview
; Keep DisplayVersion numeric so normal Setup can compare and upgrade this copy.
AppVerName=Upracadabra! {#AppVersion} preview
UninstallDisplayName=Upracadabra! {#AppVersion} preview
VersionInfoTextVersion={#AppVersion}-preview
VersionInfoProductTextVersion={#AppVersion}-preview
#endif
AppPublisher=JRFworks
AppPublisherURL=https://github.com/JRFworks/upracadabra
AppSupportURL=https://github.com/JRFworks/upracadabra/issues
VersionInfoProductName=Upracadabra!
VersionInfoProductVersion={#AppVersion}
VersionInfoVersion={#AppVersion}.0
DefaultDirName={autopf}\Upracadabra
DefaultGroupName=Upracadabra!
DisableDirPage=no
DisableProgramGroupPage=yes
UsePreviousAppDir=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
SetupArchitecture=x64
WizardStyle=modern dynamic
SetupIconFile=..\src\Upracadabra.App\Assets\upracadabra.ico
UninstallDisplayIcon={app}\Upracadabra.exe
AppMutex=Local\JRF.Upracadabra.Instance
SetupMutex=Global\JRF.Upracadabra.InnoSetup
CloseApplications=no
RestartApplications=no
AlwaysRestart=no
RestartIfNeededByRun=no
Compression=lzma2
SolidCompression=yes
OutputDir={#CandidateDir}
#ifdef DevPreview
OutputBaseFilename=Upracadabra-Setup-{#AppVersion}-preview-win-x64
#else
OutputBaseFilename=Upracadabra-Setup-{#AppVersion}-win-x64-stable
#endif
Uninstallable=yes

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb,*.cs,*.ps1,*.log,snapshot.json"

[Icons]
Name: "{commonprograms}\Upracadabra!"; Filename: "{app}\Upracadabra.exe"; WorkingDir: "{app}"; AppUserModelID: "JRF.Upracadabra"

[Run]
Filename: "{app}\Upracadabra.exe"; Description: "Launch Upracadabra!"; Flags: nowait postinstall skipifsilent runasoriginaluser

[Code]
const
  NewRegistration = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{D7A67FE3-EC90-4F6C-9E39-27EA940C0197}_is1';
  ProfileList = 'Software\Microsoft\Windows NT\CurrentVersion\ProfileList';
  LegacyMachineRegistration = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\MSI:JRF.Upracadabra';

function GetFileAttributesW(const Name: String): LongWord;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function OpenEventW(Access: LongWord; Inherit: Boolean; Name: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(Handle: THandle): Boolean;
  external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

function NormalPath(const Path: String): String;
begin
  Result := RemoveBackslashUnlessRoot(ExpandFileName(Path));
end;

function ContainsPath(const Parent, Child: String): Boolean;
begin
  Result := (CompareText(NormalPath(Parent), NormalPath(Child)) = 0) or
    (CompareText(Copy(AddBackslash(NormalPath(Child)), 1, Length(AddBackslash(NormalPath(Parent)))), AddBackslash(NormalPath(Parent))) = 0);
end;

function HasFiles(const Path: String): Boolean;
var Find: TFindRec;
begin
  Result := False;
  if FindFirst(AddBackslash(Path) + '*', Find) then begin
    try
      repeat
        if (Find.Name <> '.') and (Find.Name <> '..') then begin Result := True; Break; end;
      until not FindNext(Find);
    finally FindClose(Find); end;
  end;
end;

procedure ReplaceKnownPathToken(var Value: String; const Token, Replacement: String);
var Index: Integer;
begin
  Index := Pos(UpperCase(Token), UpperCase(Value));
  while Index > 0 do begin
    Delete(Value, Index, Length(Token)); Insert(Replacement, Value, Index);
    Index := Pos(UpperCase(Token), UpperCase(Value));
  end;
end;

function ExpandProfilePath(var Profile: String): Boolean;
begin
  ReplaceKnownPathToken(Profile, '%SystemDrive%', ExtractFileDrive(ExpandConstant('{sys}')));
  ReplaceKnownPathToken(Profile, '%SystemRoot%', ExpandConstant('{win}'));
  ReplaceKnownPathToken(Profile, '%windir%', ExpandConstant('{win}'));
  Result := (Pos('%', Profile) = 0) and (Length(Profile) > 3) and (Copy(Profile, 2, 2) = ':\');
end;

function ProtectedProfileError(const Path: String): String;
var Keys: TArrayOfString; Profile: String; Index: Integer;
begin
  Result := '';
  if not RegGetSubkeyNames(HKLM64, ProfileList, Keys) then begin
    Result := 'Windows profile locations could not be checked. Setup cannot safely use a custom folder.'; Exit;
  end;
  for Index := 0 to GetArrayLength(Keys) - 1 do begin
    if RegQueryStringValue(HKLM64, ProfileList + '\' + Keys[Index], 'ProfileImagePath', Profile) then begin
      if not ExpandProfilePath(Profile) then begin Result := 'A Windows profile location could not be resolved safely.'; Exit; end;
      if ContainsPath(Path, Profile) or ContainsPath(Profile, Path) then begin
        Result := 'Choose an application folder outside Windows user profiles. This protects every user''s data and retained per-user installations, including when another administrator approves UAC.'; Exit;
      end;
    end;
  end;
end;

function DestinationError: String;
var Path, DataPath, Existing, Parent, Next: String;
begin
  Result := '';
  Path := NormalPath(WizardDirValue);
  DataPath := NormalPath(ExpandConstant('{localappdata}\Upracadabra\data'));
  if (Length(Path) <= 3) or (Copy(Path, 2, 2) <> ':\') then begin Result := 'Choose a local application folder, not a drive root or network path.'; Exit; end;
  Result := ProtectedProfileError(Path); if Result <> '' then Exit;
  Existing := ExpandConstant('{autopf}\JRF.Upracadabra');
  if ContainsPath(Path, Existing) or ContainsPath(Existing, Path) then begin Result := 'Choose a folder separate from the retained legacy machine installation.'; Exit; end;
  if ContainsPath(Path, DataPath) or ContainsPath(DataPath, Path) then begin Result := 'The application folder must be separate from Upracadabra data.'; Exit; end;
  Parent := Path;
  while Length(Parent) > 0 do begin
    if DirExists(Parent) and ((GetFileAttributesW(Parent) and $400) <> 0) then begin Result := 'The destination cannot be redirected through a filesystem link.'; Exit; end;
    Next := ExtractFileDir(Parent); if Next = Parent then Break; Parent := Next;
  end;
  if RegQueryStringValue(HKLM64, NewRegistration, 'InstallLocation', Existing) then begin
    if CompareText(NormalPath(Existing), Path) <> 0 then begin Result := 'Updates use the registered application folder. For relocation, back up data and uninstall normally first.'; Exit; end;
  end else if DirExists(Path) and HasFiles(Path) then
    Result := 'Choose an empty new application folder. Existing installations and other files will not be overwritten.';
end;

// The outer Setup loader starts before UAC. A private event is signalled only
// after post-UAC initialization guards, before Inno checks AppMutex.
// This preserves original-user relaunch and prevents a mutex handshake deadlock.
procedure AcknowledgeHandoff;
var Name: String; Handle: THandle; Index: Integer;
begin
  Name := ExpandConstant('{param:UPRACADABRAHANDOFF|}');
  if Name = '' then Exit;
  if (Length(Name) <> Length('Local\JRF.Upracadabra.InstallerReady.') + 32) or
    (Copy(Name, 1, Length('Local\JRF.Upracadabra.InstallerReady.')) <> 'Local\JRF.Upracadabra.InstallerReady.') then
    RaiseException('Invalid Upracadabra handoff signal.');
  for Index := Length(Name) - 31 to Length(Name) do
    if Pos(Name[Index], '0123456789abcdef') = 0 then RaiseException('Invalid Upracadabra handoff signal.');
  Handle := OpenEventW(2, False, Name);
  if Handle = 0 then RaiseException('The initiating Upracadabra window is no longer waiting. Close this wizard and retry from the app.');
  try
    if not SetEvent(Handle) then RaiseException('Installer handoff could not be acknowledged.');
  finally CloseHandle(Handle); end;
  // Give the initiating app time to exit normally before Inno's mutex dialog.
  Index := 0;
  while CheckForMutexes('Local\JRF.Upracadabra.Instance') and (Index < 200) do begin
    Sleep(50); Index := Index + 1;
  end;
end;

function InitializeSetup: Boolean;
var Current: String; CurrentVersion, CandidateVersion: Int64;
begin
  Result := False;
  if RegKeyExists(HKLM64, LegacyMachineRegistration) then begin
    MsgBox('The previous machine MSI installation is still registered. Close Upracadabra, verify its data backup, and remove that exact MSI normally before installing here. Setup will not uninstall it automatically.', mbInformation, MB_OK);
    Exit;
  end;
  if RegQueryStringValue(HKLM64, NewRegistration, 'DisplayVersion', Current) then begin
    if (not StrToVersion(Current, CurrentVersion)) or (not StrToVersion('{#AppVersion}', CandidateVersion)) then begin
      MsgBox('The registered version cannot be safely compared. Inspect the installation before continuing.', mbError, MB_OK); Exit;
    end;
    if ComparePackedVersion(CurrentVersion, CandidateVersion) > 0 then begin
      MsgBox('A newer Upracadabra version is already installed. Downgrading is not supported.', mbError, MB_OK); Exit;
    end;
  end;
  AcknowledgeHandoff;
  Result := True;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var Error: String;
begin
  Result := True;
  if CurPageID = wpSelectDir then begin
    Error := DestinationError;
    if Error <> '' then begin MsgBox(Error, mbError, MB_OK); Result := False; end;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := DestinationError;
end;
