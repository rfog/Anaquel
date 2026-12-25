; Instalador de Anaquel (Inno Setup 6). Es la unica forma de distribucion (no hay version portable) y depende del runtime de
; .NET 10 (Desktop Runtime, de la misma arquitectura que el paquete): si falta, se descarga e instala. Se genera con
; tools\Publish-Anaquel.ps1, que pasa AppVersion, Arch y SourceDir.
;   ISCC.exe /DAppVersion=1.0.0 /DArch=x64 /DSourceDir=..\dist\staged\Anaquel /O..\dist Anaquel.iss  (Arch: x64 o arm64)

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\dist\stage\Anaquel"
#endif
#ifndef Arch
  #define Arch "x64"
#endif

#define AppName "Anaquel"
#define AppExe "Anaquel.exe"

[Setup]
; El AppId identifica la instalacion: una version nueva con el mismo AppId actualiza la anterior
AppId={{A7E3C1D2-5B84-4F0A-9C16-3D2E8B7F41A9}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Anaquel
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
OutputBaseFilename=Anaquel-{#AppVersion}-win-{#Arch}-setup
SetupIconFile=..\assets\Anaquel.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
VersionInfoVersion={#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
#if Arch == "arm64"
; Paquete nativo ARM64 (por ejemplo Surface Pro 11): solo se instala en Windows ARM64
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
; El paquete x64 tambien se instala en Windows ARM64 (emulado), pero alli lo normal es el paquete arm64
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
; Por defecto en el perfil del usuario, sin pedir administrador (el asistente deja elegir "para todos los usuarios")
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
; La aplicacion vive en la bandeja: se cierra a mano (--quit) antes de copiar, no con el Administrador de reinicio
CloseApplications=no

[Languages]
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"

[Tasks]
Name: "desktopicon"; Description: "Crear un acceso directo en el escritorio"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "Abrir {#AppName}"; Flags: nowait postinstall skipifsilent

[Code]
const
  // Windows Desktop Runtime de .NET 10 (WPF): el instalador de .NET deja una clave por arquitectura con un valor por version instalada
  DotNetMajor = '10.';
  DotNetUrl = 'https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-{#Arch}.exe';
  // Runtime de WebView2 (Evergreen): la clave que deja su instalador, por maquina o por usuario
  WebView2Key = 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';
  WebView2Url = 'https://go.microsoft.com/fwlink/p/?LinkId=2124703';

var
  DownloadPage: TDownloadWizardPage;

function WebView2Installed(): Boolean;
var
  Version: String;
begin
  Result :=
    (RegQueryStringValue(HKLM64, WebView2Key, 'pv', Version) and (Version <> '') and (Version <> '0.0.0.0')) or
    (RegQueryStringValue(HKLM32, WebView2Key, 'pv', Version) and (Version <> '') and (Version <> '0.0.0.0')) or
    (RegQueryStringValue(HKCU, WebView2Key, 'pv', Version) and (Version <> '') and (Version <> '0.0.0.0'));
end;

// Cierra la instancia en marcha (puede estar oculta en la bandeja) con el --quit que ya entiende la aplicacion
procedure CloseRunningApp();
var
  ExePath: String;
  ResultCode: Integer;
begin
  ExePath := ExpandConstant('{app}\{#AppExe}');
  if FileExists(ExePath) then
  begin
    Exec(ExePath, '--quit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Sleep(1500);
  end;
end;

// Hay un Windows Desktop Runtime 10.x de la arquitectura del paquete (Windows Update lo mantiene al dia). El instalador de .NET deja
// la clave en la vista de 32 bits del registro (WOW6432Node) tambien para x64 y arm64; se mira la de 64 por si algun dia cambia
function DotNetInstalledIn(RootKey: Integer): Boolean;
var
  Names: TArrayOfString;
  I: Integer;
begin
  Result := False;
  if RegGetValueNames(RootKey, 'SOFTWARE\dotnet\Setup\InstalledVersions\{#Arch}\sharedfx\Microsoft.WindowsDesktop.App', Names) then
    for I := 0 to GetArrayLength(Names) - 1 do
      if Pos(DotNetMajor, Names[I]) = 1 then Result := True;
end;

function DotNetInstalled(): Boolean;
begin
  Result := DotNetInstalledIn(HKLM32) or DotNetInstalledIn(HKLM64);
  Log('Windows Desktop Runtime 10 ({#Arch}) instalado: ' + IntToStr(Integer(Result)));
end;

procedure InitializeWizard();
begin
  DownloadPage := CreateDownloadPage(SetupMessage(msgWizardPreparing), SetupMessage(msgPreparingDesc), nil);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  CloseRunningApp();
  Result := '';
end;

// Descarga e instala el runtime de .NET; el instalador de Microsoft pide permisos de administrador (UAC) porque es para todo el equipo
procedure InstallDotNetRuntime();
var
  ResultCode: Integer;
  Installer: String;
begin
  DownloadPage.Clear;
  DownloadPage.Add(DotNetUrl, 'windowsdesktop-runtime-{#Arch}.exe', '');
  DownloadPage.Show;
  try
    try
      DownloadPage.Download;
      Installer := ExpandConstant('{tmp}\windowsdesktop-runtime-{#Arch}.exe');
      if not ShellExec('runas', Installer, '/install /quiet /norestart', '', SW_SHOW, ewWaitUntilTerminated, ResultCode) or (not DotNetInstalled()) then
        MsgBox('No se pudo instalar el runtime de .NET 10. Anaquel lo necesita para arrancar: instala el "Desktop Runtime" ({#Arch}) desde https://dotnet.microsoft.com/download/dotnet/10.0', mbInformation, MB_OK);
    except
      MsgBox('No se pudo descargar el runtime de .NET 10 (' + GetExceptionMessage + '). Anaquel lo necesita para arrancar: instala el "Desktop Runtime" ({#Arch}) desde https://dotnet.microsoft.com/download/dotnet/10.0', mbInformation, MB_OK);
    end;
  finally
    DownloadPage.Hide;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
  Installer: String;
begin
  if (CurStep = ssPostInstall) and not DotNetInstalled() then InstallDotNetRuntime();
  if (CurStep = ssPostInstall) and not WebView2Installed() then
  begin
    DownloadPage.Clear;
    DownloadPage.Add(WebView2Url, 'MicrosoftEdgeWebview2Setup.exe', '');
    DownloadPage.Show;
    try
      try
        DownloadPage.Download;
        Installer := ExpandConstant('{tmp}\MicrosoftEdgeWebview2Setup.exe');
        if not Exec(Installer, '/silent /install', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
          MsgBox('No se pudo instalar el runtime de WebView2. Anaquel lo necesita para las vistas previas y los PDF: instalalo desde https://developer.microsoft.com/microsoft-edge/webview2/', mbInformation, MB_OK);
      except
        MsgBox('No se pudo descargar el runtime de WebView2 (' + GetExceptionMessage + '). Anaquel lo necesita para las vistas previas y los PDF: instalalo desde https://developer.microsoft.com/microsoft-edge/webview2/', mbInformation, MB_OK);
      end;
    finally
      DownloadPage.Hide;
    end;
  end;
end;

function InitializeUninstall(): Boolean;
begin
  CloseRunningApp();
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    // La entrada de "Iniciar con Windows" que crea la aplicacion
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', '{#AppName}');

    // Los datos del usuario (configuracion, indices, registro, claves) se conservan salvo que se pida lo contrario
    DataDir := ExpandConstant('{localappdata}\{#AppName}');
    if DirExists(DataDir) and (not UninstallSilent) then
      if MsgBox('¿Borrar tambien los datos de Anaquel (configuracion, indices, registro y claves guardadas)?' + #13#10 + DataDir + #13#10#13#10 +
                'Tus documentos y el Inbox no se tocan.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(DataDir, True, True, True);
  end;
end;
