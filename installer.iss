#define AppName    "CableSchedule"
#define AppVersion "1.0"

[Setup]
AppId={{5d123132-a3d4-433f-928b-9b743e918a7c}
AppName={#AppName}
AppVersion={#AppVersion}
DefaultDirName={commonappdata}\{#AppName}
DisableDirPage=yes
DisableProgramGroupPage=yes
OutputDir=bin\x64\installer
OutputBaseFilename={#AppName}_Setup_{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Types]
Name: "custom"; Description: "Custom installation"; Flags: iscustom

[Components]
Name: "r2019"; Description: "Revit 2019"; Types: custom
Name: "r2020"; Description: "Revit 2020"; Types: custom
Name: "r2021"; Description: "Revit 2021"; Types: custom
Name: "r2022"; Description: "Revit 2022"; Types: custom
Name: "r2023"; Description: "Revit 2023"; Types: custom
Name: "r2024"; Description: "Revit 2024"; Types: custom
Name: "r2025"; Description: "Revit 2025"; Types: custom
Name: "r2026"; Description: "Revit 2026"; Types: custom
Name: "r2027"; Description: "Revit 2027"; Types: custom

[Files]
Source: "bin\x64\2019\{#AppName}.dll";   DestDir: "{commonappdata}\Autodesk\Revit\Addins\2019\"; Components: r2019; Flags: ignoreversion
Source: "bin\x64\2019\{#AppName}.addin"; DestDir: "{commonappdata}\Autodesk\Revit\Addins\2019\"; Components: r2019; Flags: ignoreversion

Source: "bin\x64\2020\{#AppName}.dll";   DestDir: "{commonappdata}\Autodesk\Revit\Addins\2020\"; Components: r2020; Flags: ignoreversion
Source: "bin\x64\2020\{#AppName}.addin"; DestDir: "{commonappdata}\Autodesk\Revit\Addins\2020\"; Components: r2020; Flags: ignoreversion

Source: "bin\x64\2021\{#AppName}.dll";   DestDir: "{commonappdata}\Autodesk\Revit\Addins\2021\"; Components: r2021; Flags: ignoreversion
Source: "bin\x64\2021\{#AppName}.addin"; DestDir: "{commonappdata}\Autodesk\Revit\Addins\2021\"; Components: r2021; Flags: ignoreversion

Source: "bin\x64\2022\{#AppName}.dll";   DestDir: "{commonappdata}\Autodesk\Revit\Addins\2022\"; Components: r2022; Flags: ignoreversion
Source: "bin\x64\2022\{#AppName}.addin"; DestDir: "{commonappdata}\Autodesk\Revit\Addins\2022\"; Components: r2022; Flags: ignoreversion

Source: "bin\x64\2023\{#AppName}.dll";   DestDir: "{commonappdata}\Autodesk\Revit\Addins\2023\"; Components: r2023; Flags: ignoreversion
Source: "bin\x64\2023\{#AppName}.addin"; DestDir: "{commonappdata}\Autodesk\Revit\Addins\2023\"; Components: r2023; Flags: ignoreversion

Source: "bin\x64\2024\{#AppName}.dll";   DestDir: "{commonappdata}\Autodesk\Revit\Addins\2024\"; Components: r2024; Flags: ignoreversion
Source: "bin\x64\2024\{#AppName}.addin"; DestDir: "{commonappdata}\Autodesk\Revit\Addins\2024\"; Components: r2024; Flags: ignoreversion

Source: "bin\x64\2025\{#AppName}.dll";   DestDir: "{commonappdata}\Autodesk\Revit\Addins\2025\"; Components: r2025; Flags: ignoreversion
Source: "bin\x64\2025\{#AppName}.addin"; DestDir: "{commonappdata}\Autodesk\Revit\Addins\2025\"; Components: r2025; Flags: ignoreversion

Source: "bin\x64\2026\{#AppName}.dll";   DestDir: "{commonappdata}\Autodesk\Revit\Addins\2026\"; Components: r2026; Flags: ignoreversion
Source: "bin\x64\2026\{#AppName}.addin"; DestDir: "{commonappdata}\Autodesk\Revit\Addins\2026\"; Components: r2026; Flags: ignoreversion

Source: "bin\x64\2027\{#AppName}.dll";   DestDir: "{commonappdata}\Autodesk\Revit\Addins\2027\"; Components: r2027; Flags: ignoreversion
Source: "bin\x64\2027\{#AppName}.addin"; DestDir: "{commonappdata}\Autodesk\Revit\Addins\2027\"; Components: r2027; Flags: ignoreversion

[Code]
function IsRevitInstalled(Year: String): Boolean;
begin
  Result := DirExists(ExpandConstant('{commonpf64}') + '\Autodesk\Revit ' + Year);
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpSelectComponents then
  begin
    if IsRevitInstalled('2019') then WizardForm.ComponentsList.Checked[0] := True;
    if IsRevitInstalled('2020') then WizardForm.ComponentsList.Checked[1] := True;
    if IsRevitInstalled('2021') then WizardForm.ComponentsList.Checked[2] := True;
    if IsRevitInstalled('2022') then WizardForm.ComponentsList.Checked[3] := True;
    if IsRevitInstalled('2023') then WizardForm.ComponentsList.Checked[4] := True;
    if IsRevitInstalled('2024') then WizardForm.ComponentsList.Checked[5] := True;
    if IsRevitInstalled('2025') then WizardForm.ComponentsList.Checked[6] := True;
    if IsRevitInstalled('2026') then WizardForm.ComponentsList.Checked[7] := True;
    if IsRevitInstalled('2027') then WizardForm.ComponentsList.Checked[8] := True;
  end;
end;
