; The installer of Blooper Player (Inno Setup): one exe into C:\Program Files\Blooper, or a folder the user
; chooses, with a Start menu shortcut and an uninstaller. Built by publish-installer.ps1, which passes
; Version, Source (the published BlooperPlayer.exe) and Out (the folder for BlooperSetup.exe).
; Without a window: BlooperSetup.exe /VERYSILENT [/DIR="D:\Music tools\Blooper"] [/CURRENTUSER: no admin rights]
; The player updates itself with /SILENT /UPDATE=1 (MainWindow.Update.cs), which starts it again afterwards.

[Setup]
AppId={{6F0B3C1E-52B7-4C0B-9E0D-8A4D6E1F7B25}
AppName=Blooper Player
AppVersion={#Version}
AppVerName=Blooper Player {#Version}
AppPublisher=Ambacht IT
AppPublisherURL=https://github.com/AmbachtIT/Blooper
VersionInfoVersion={#Version}
DefaultDirName={autopf}\Blooper
DisableDirPage=no
DisableProgramGroupPage=yes
DisableWelcomePage=no
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=commandline
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
SetupIconFile=..\src\Blooper.Player\Assets\blooper.ico
UninstallDisplayIcon={app}\BlooperPlayer.exe
WizardStyle=modern
; a player that is running is closed first (it asks about unsaved changes)
CloseApplications=yes
RestartApplications=no
; the exe is compressed already
Compression=lzma2/fast
OutputDir={#Out}
OutputBaseFilename=BlooperSetup

[Messages]
WelcomeLabel2=This will install [name/ver] on your computer.%n%nThe first time you analyze a song, Blooper also downloads the analysis tools and AI models it needs (several GB, into your user folder).

[Tasks]
Name: desktopicon; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

; A folder copy of the player (BlooperPlayer.dll with its libraries: a build copied by hand) is replaced. Its
; scripts folder would be used instead of the scripts in the new exe. BlooperPlayer.dll goes last: it is the check.
[InstallDelete]
Type: files; Name: "{app}\scripts\*.py"; Check: IsFolderCopy
Type: dirifempty; Name: "{app}\scripts"; Check: IsFolderCopy
Type: files; Name: "{app}\Blooper.*"; Check: IsFolderCopy
Type: files; Name: "{app}\ClosedXML*.dll"; Check: IsFolderCopy
Type: files; Name: "{app}\Concentus*.dll"; Check: IsFolderCopy
Type: files; Name: "{app}\DocumentFormat.OpenXml*.dll"; Check: IsFolderCopy
Type: files; Name: "{app}\ExcelNumberFormat.dll"; Check: IsFolderCopy
Type: files; Name: "{app}\MeltySynth.dll"; Check: IsFolderCopy
Type: files; Name: "{app}\Microsoft.Extensions.*.dll"; Check: IsFolderCopy
Type: files; Name: "{app}\NAudio*.dll"; Check: IsFolderCopy
Type: files; Name: "{app}\PdfSharp*.dll"; Check: IsFolderCopy
Type: files; Name: "{app}\RBush.dll"; Check: IsFolderCopy
Type: files; Name: "{app}\SixLabors.Fonts.dll"; Check: IsFolderCopy
Type: files; Name: "{app}\SoundTouch.Net.dll"; Check: IsFolderCopy
Type: files; Name: "{app}\BlooperPlayer.pdb"; Check: IsFolderCopy
Type: files; Name: "{app}\BlooperPlayer.deps.json"; Check: IsFolderCopy
Type: files; Name: "{app}\BlooperPlayer.runtimeconfig.json"; Check: IsFolderCopy
Type: files; Name: "{app}\BlooperPlayer.dll"; Check: IsFolderCopy

[Files]
Source: "{#Source}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Blooper Player"; Filename: "{app}\BlooperPlayer.exe"
Name: "{autodesktop}\Blooper Player"; Filename: "{app}\BlooperPlayer.exe"; Tasks: desktopicon

; the player registers itself for .bloop files when it starts
[Run]
Filename: "{app}\BlooperPlayer.exe"; Description: "{cm:LaunchProgram,Blooper Player}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\BlooperPlayer.exe"; Flags: nowait runasoriginaluser; Check: IsUpdate

[UninstallRun]
Filename: "{app}\BlooperPlayer.exe"; Parameters: "--unregister"; RunOnceId: "Unregister"; Flags: runhidden waituntilterminated

[Code]
function IsUpdate: Boolean;
begin
  Result := ExpandConstant('{param:UPDATE|0}') = '1';
end;

function IsFolderCopy: Boolean;
begin
  Result := FileExists(ExpandConstant('{app}\BlooperPlayer.dll'));
end;
