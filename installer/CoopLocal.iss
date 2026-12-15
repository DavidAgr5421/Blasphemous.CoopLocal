; Instalador grafico (setup.exe) de Blasphemous CoopLocal - Inno Setup 6 (https://jrsoftware.org/isinfo.php)
; Compilar: iscc installer\CoopLocal.iss   (antes ejecuta installer\make-release.ps1 para preparar dist\payload y dist\deps)
; El setup incluye BepInEx (Modding Tools oficiales) y el Modding API: instala todo sin internet.
#define AppName "Blasphemous CoopLocal"
#ifndef AppVersion
#define AppVersion "1.0.0"
#endif

[Setup]
AppId={{B7A5C3E0-6C6B-4D3B-9E57-0C00FE100001}
AppName={#AppName}
AppVersion={#AppVersion}

DefaultDirName={code:FindGameDir}
DisableProgramGroupPage=yes
DisableDirPage=no
DirExistsWarning=no
AppendDefaultDirName=no
Uninstallable=yes
UninstallFilesDir={app}\Modding\CoopLocal_uninstall
OutputDir=..\dist
OutputBaseFilename=BlasphemousCoopLocal_Setup
Compression=lzma2
SolidCompression=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
WizardStyle=modern

[Languages]
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "deps"; Description: "Instalar / actualizar BepInEx y el Modding API (incluidos en este setup, recomendado)"

[Files]
; Dependencias (BepInEx + Doorstop + MultiFolderLoader + Modding API). No se borran al desinstalar el mod.
Source: "..\dist\deps\game\BepInEx\config\BepInEx.cfg"; DestDir: "{app}\BepInEx\config"; Tasks: deps; Flags: onlyifdoesntexist uninsneveruninstall
Source: "..\dist\deps\game\*"; Excludes: "\BepInEx\config\BepInEx.cfg"; DestDir: "{app}"; Tasks: deps; Flags: recursesubdirs createallsubdirs ignoreversion uninsneveruninstall
Source: "..\dist\deps\modding\*"; DestDir: "{app}\Modding"; Tasks: deps; Flags: recursesubdirs createallsubdirs ignoreversion uninsneveruninstall
; El mod
Source: "..\dist\payload\*"; DestDir: "{app}\Modding"; Flags: recursesubdirs createallsubdirs ignoreversion

[Code]
function IsGame(Dir: string): Boolean;
begin
  Result := FileExists(AddBackslash(Dir) + 'Blasphemous.exe');
end;

function TryLibrary(Root: string; var Found: string): Boolean;
begin
  Found := AddBackslash(Root) + 'steamapps\common\Blasphemous';
  Result := IsGame(Found);
end;

function FindGameDir(Param: string): string;
var Steam, Found: string;
begin
  Result := ExpandConstant('{pf32}\Steam\steamapps\common\Blasphemous');
  if RegQueryStringValue(HKLM32, 'SOFTWARE\Valve\Steam', 'InstallPath', Steam) or
     RegQueryStringValue(HKCU, 'SOFTWARE\Valve\Steam', 'SteamPath', Steam) then
    if TryLibrary(Steam, Found) then begin Result := Found; Exit; end;
  if TryLibrary('D:\SteamLibrary', Found) then Result := Found
  else if TryLibrary('D:\Steam', Found) then Result := Found
  else if TryLibrary('E:\SteamLibrary', Found) then Result := Found;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if CurPageID = wpSelectDir then
  begin
    if not IsGame(WizardDirValue) then
    begin
      MsgBox('No se encuentra Blasphemous.exe en esa carpeta. Elige la carpeta del juego.', mbError, MB_OK);
      Result := False;
    end
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  // Aviso solo si el usuario desmarco la tarea de dependencias y no las tenia ya.
  if CurStep = ssPostInstall then
  begin
    if not FileExists(ExpandConstant('{app}\Modding\plugins\ModdingAPI.dll')) then
      MsgBox('El mod se instalo, pero no se encontro el Modding API de Blasphemous (Modding\plugins\ModdingAPI.dll). '
        + 'Vuelve a ejecutar el setup con la opcion "Instalar / actualizar BepInEx y el Modding API" marcada.', mbInformation, MB_OK);
  end;
end;
