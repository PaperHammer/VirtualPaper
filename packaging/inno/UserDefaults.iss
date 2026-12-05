#ifndef UserDefaultsSource
  #define UserDefaultsSource "..\..\src\VirtualPaper\bin\Release\net10.0-windows10.0.19041.0\UserDefaults"
#endif

[Files]
; Copy missing user files. Core conservatively merges supported defaults on startup.
Source: "{#UserDefaultsSource}\*.json"; DestDir: "{code:GetUserDefaultsDir}"; Flags: onlyifdoesntexist uninsneveruninstall

[Code]
function GetUserDefaultsDir(Param: String): String;
begin
  Result := GetEnv('VIRTUALPAPER_TEST_DATA_ROOT');
  if Result = '' then
    Result := ExpandConstant('{localappdata}\{#MyAppDataFolderName}');
end;
