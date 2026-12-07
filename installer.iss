[Setup]
AppId={{A894F9B4-FA21-41BE-BE72-E29A5E19F5B8}
AppName=Precue
AppVersion=0.1.0
DefaultDirName={localappdata}\Programs\Precue
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DisableWelcomePage=yes
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyMemo=yes
DisableStartupPrompt=yes
WizardStyle=modern
ChangesAssociations=yes
CloseApplications=no
UninstallDisplayName=Precue
UninstallDisplayIcon={app}\Precue.exe
OutputDir=dist
OutputBaseFilename=Precue-Setup-0.1.0-win-x64
Compression=lzma2
SolidCompression=yes

[Files]
Source: "dist\win-x64\Precue.exe"; DestDir: "{app}"; Flags: ignoreversion

[Registry]
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.flp\shell\FlpDetector.Scan"; ValueType: string; ValueName: "MUIVerb"; ValueData: "Scan with Precue"
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.flp\shell\FlpDetector.Scan"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Single"
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.flp\shell\FlpDetector.Scan"; ValueType: string; ValueName: "NeverDefault"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.flp\shell\FlpDetector.Scan\command"; ValueType: string; ValueName: ""; ValueData: """{app}\Precue.exe"" --scan ""%1"""

Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.fst\shell\FlpDetector.Scan"; ValueType: string; ValueName: "MUIVerb"; ValueData: "Scan with Precue"
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.fst\shell\FlpDetector.Scan"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Single"
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.fst\shell\FlpDetector.Scan"; ValueType: string; ValueName: "NeverDefault"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.fst\shell\FlpDetector.Scan\command"; ValueType: string; ValueName: ""; ValueData: """{app}\Precue.exe"" --scan ""%1"""

Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.bmp\shell\FlpDetector.Scan"; ValueType: string; ValueName: "MUIVerb"; ValueData: "Scan with Precue"
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.bmp\shell\FlpDetector.Scan"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Single"
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.bmp\shell\FlpDetector.Scan"; ValueType: string; ValueName: "NeverDefault"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.bmp\shell\FlpDetector.Scan\command"; ValueType: string; ValueName: ""; ValueData: """{app}\Precue.exe"" --scan ""%1"""

Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.dib\shell\FlpDetector.Scan"; ValueType: string; ValueName: "MUIVerb"; ValueData: "Scan with Precue"
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.dib\shell\FlpDetector.Scan"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Single"
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.dib\shell\FlpDetector.Scan"; ValueType: string; ValueName: "NeverDefault"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.dib\shell\FlpDetector.Scan\command"; ValueType: string; ValueName: ""; ValueData: """{app}\Precue.exe"" --scan ""%1"""

Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.zip\shell\FlpDetector.Scan"; ValueType: string; ValueName: "MUIVerb"; ValueData: "Scan with Precue"
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.zip\shell\FlpDetector.Scan"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Single"
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.zip\shell\FlpDetector.Scan"; ValueType: string; ValueName: "NeverDefault"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.zip\shell\FlpDetector.Scan\command"; ValueType: string; ValueName: ""; ValueData: """{app}\Precue.exe"" --scan ""%1"""

[Code]
function ProjectExtension(Index: Integer): String;
begin
  case Index of
    0: Result := '.flp';
    1: Result := '.fst';
    2: Result := '.bmp';
    3: Result := '.dib';
    4: Result := '.zip';
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Index: Integer;
  Key, Registered, Expected: String;
begin
  if CurUninstallStep <> usUninstall then
    Exit;

  Expected := '"' + ExpandConstant('{app}\Precue.exe') + '" --scan "%1"';
  for Index := 0 to 4 do
  begin
    { Leave a newer registration in place if a different copy took ownership. }
    Key := 'Software\Classes\SystemFileAssociations\' + ProjectExtension(Index) + '\shell\FlpDetector.Scan';
    if RegQueryStringValue(HKCU, Key + '\command', '', Registered) and
       (CompareText(Registered, Expected) = 0) then
      RegDeleteKeyIncludingSubkeys(HKCU, Key);
  end;
end;
