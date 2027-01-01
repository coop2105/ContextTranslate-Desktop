[Setup]
AppName=ContextTranslate
AppVersion=1.0
DefaultDirName={autopf}\ContextTranslate
DefaultGroupName=ContextTranslate
OutputBaseFilename=ContextTranslate_Setup
Compression=lzma2
SolidCompression=yes
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\ContextTranslateDesktop.exe

[Tasks]
Name: "desktopicon"; Description: "Tạo lối tắt trên Desktop"; GroupDescription: "Tùy chọn khác:"

[Files]
Source: "E:\ContextTranslateDesktop\ContextTranslateDesktop\bin\Release\net10.0-windows10.0.19041.0\publish\win-x64\ContextTranslateDesktop.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "E:\ContextTranslateDesktop\ContextTranslateDesktop\bin\Release\net10.0-windows10.0.19041.0\publish\win-x64\*.dll"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\ContextTranslate"; Filename: "{app}\ContextTranslateDesktop.exe"
Name: "{autodesktop}\ContextTranslate"; Filename: "{app}\ContextTranslateDesktop.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\ContextTranslateDesktop.exe"; Description: "Mở ContextTranslate ngay"; Flags: nowait postinstall skipifsilent