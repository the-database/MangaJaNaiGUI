; MangaJaNai GUI setup installer (Inno Setup 6).
;
; Wraps the slim install tree that BuildMangaJaNai produces into a per-user Windows installer.
; Built in CI by deploy.yml:
;   ISCC.exe installer\mangajanaiconvertergui.iss /DAppVersion=<ver> /DSourceDir=<tree>
;
; PER-USER, NO ADMIN, by necessity: MangaJaNaiUpdater updates the app in place, which a Program
; Files install would block for a standard user, so the default location is %LOCALAPPDATA%\Programs.
; Saved settings and user-added models live in %APPDATA%\MangaJaNaiConverterGui (the same folder 1.x
; used), so they carry over from a 1.x install.
;
; The TensorRT runtime, the builder resources for the user's GPU and the default ONNX models are not
; bundled: they download post-install as component packs via MangaJaNaiUpdater.exe, matched to the
; detected GPU, keeping the installer small. TensorRT is optional: CUDA runs on libaji's built-in
; kernels on RTX 30 series and newer GPUs, and TensorRT engines run the models those can't. It's
; selected by default on NVIDIA, unless the install being upgraded turned it down (and doesn't have
; it); unselecting it records the choice (--decline tensorrt), so the app and updates don't install
; it, and selecting it again installs it and takes the choice back. Silent installs keep the
; existing install's choice. A failed download is non-fatal: the app finishes the
; setup on its first launch.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #error Define SourceDir (the built install tree) with /DSourceDir=...
#endif

#define AppName "MangaJaNai GUI"
; The app was MangaJaNaiConverterGui until 2.0. The exe, the install folder and the %APPDATA% folder
; keep that name (existing installs, the updater and 1.x settings depend on it), as do 1.x's paths.
#define LegacyName "MangaJaNaiConverterGui"
#define Publisher "the-database"
#define AppExe "MangaJaNaiConverterGui.exe"
#define UpdaterExe "MangaJaNaiUpdater.exe"

[Setup]
; MangaJaNaiUpdater (StoreCopy.SetupInstallLocations) reads this AppId's uninstall entry
; (HKCU ...\Uninstall\<AppId>_is1) to tell this install from a copy of its folder; keep
; StoreCopy.InstallerAppIds in sync (MangaJaNaiConverterGui.Tests checks it).
AppId={{530AF8E6-8505-4160-8FBC-C07D0B9A0910}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#Publisher}
AppPublisherURL=https://github.com/the-database/MangaJaNaiGUI
WizardStyle=modern
; Per-user install: no elevation, lands in %LOCALAPPDATA%\Programs\MangaJaNaiConverterGui (not
; %LOCALAPPDATA%\MangaJaNaiConverterGui, where 1.x's Velopack install lives).
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\{#LegacyName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName} {#AppVersion}
OutputBaseFilename=MangaJaNaiGUI-Setup-{#AppVersion}
SetupIconFile=..\MangaJaNaiConverterGui\Assets\logo.ico
Compression=lzma2/max
SolidCompression=yes
; Compress up to 4 LZMA2 blocks at once (the CI runner has 4 vCPUs): about 40% less build time
; for about 0.4% more setup size. Decompressing in Setup is unchanged.
LZMANumBlockThreads=4
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; Flags: unchecked

[Files]
; The updater needs its own entry (not just the wildcard) so ExtractTemporaryFile can run it for
; GPU detection during the wizard; exclude it from the wildcard to avoid listing it twice.
Source: "{#SourceDir}\{#UpdaterExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "{#UpdaterExe}"; Flags: recursesubdirs createallsubdirs ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{group}\Uninstall {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon
; Replaces the desktop shortcut of a 1.x install this one replaces (removed in CurStepChanged).
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Check: HadLegacyDesktopIcon

[Run]
Filename: "{app}\{#AppExe}"; Description: "Launch {#AppName}"; Flags: nowait postinstall skipifsilent

; First drop this install's ref in its pack store: the per-user one (%LOCALAPPDATA%\the-database\aji,
; shared with other apps), or the folder aji-runtime.conf beside aji-runtime.exe names (inside this
; install or one the user chose in App Settings > Storage; aji-runtime reads it). The TensorRT runtime
; and models no other installed app uses are removed with it. An install from before the store has no
; aji-runtime.exe; without it, or with the store's drive unplugged, the folder's deletion below leaves
; a dead ref that the store frees later anyway. A store inside the install goes with the folder.
; --app-path: the plain ref is dropped only while it names this install's app (the path the updater
; writes it with); a ref another copy of the app wrote is left alone (aji-runtime 0.3.0+, which this
; package ships).
[UninstallRun]
Filename: "{app}\aji-runtime.exe"; Parameters: "unref --app-id mangajanai-gui --app-path ""{app}\{#AppExe}"""; Flags: runhidden skipifdoesntexist waituntilterminated; RunOnceId: "mangajanai-gui-unref"

; Remove the whole app folder, including files created at runtime (component packs, components.json,
; update staging, the updater's .old copy). In %APPDATA% remove the TensorRT engine cache and logs,
; but keep settings and models (which may include models the user added).
[UninstallDelete]
Type: filesandordirs; Name: "{app}"
Type: filesandordirs; Name: "{userappdata}\{#LegacyName}\engines"
; The engine cache of an install that uses the shared pack store (in the store's folder, wherever
; that has been moved to): only this app's subfolder.
Type: filesandordirs; Name: "{localappdata}\the-database\aji\engines\mangajanai-gui"
Type: filesandordirs; Name: "{userappdata}\{#LegacyName}\logs"
Type: filesandordirs; Name: "{userappdata}\{#LegacyName}\python"

[Code]
var
  CompPage: TInputOptionWizardPage;
  GpuName: String;
  HasNvidia: Boolean;
  Unsupported: String;   // NVIDIA GPUs too old for CUDA (NVIDIA_UNSUPPORTED; newer updaters)
  NativeGpu: Boolean;    // an NVIDIA GPU runs CUDA without TensorRT: RTX 30 series and newer (NVIDIA_NATIVE)
  TrtSize: String;       // the TensorRT packs' download size ("2.3 GB"; TRT_SIZE), or empty
  Declined: Boolean;     // the install in the chosen folder turned TensorRT down and lacks it (DECLINED)
  DeclinedDir: String;   // the folder Declined was read for
  Packs: String;   // comma-separated, from MangaJaNaiUpdater --recommend (best-effort)
  LegacyDesktopIcon: Boolean;   // 1.x had a desktop shortcut, so 2.0 gets one too

// Run MangaJaNaiUpdater.exe --recommend (from the given exe path), capturing its KEY=value lines into
// the globals. Returns False if it could not be run.
function RunRecommend(ExePath: String): Boolean;
var
  TmpFile, Cmd: String;
  Lines: TArrayOfString;
  i, eq: Integer;
  key, val: String;
  rc: Integer;
begin
  Result := False;
  TmpFile := ExpandConstant('{tmp}\mjn-recommend.txt');
  Cmd := '/C ""' + ExePath + '" --recommend > "' + TmpFile + '" 2>&1"';
  if not Exec(ExpandConstant('{cmd}'), Cmd, '', SW_HIDE, ewWaitUntilTerminated, rc) then
    Exit;
  if not LoadStringsFromFile(TmpFile, Lines) then
    Exit;
  for i := 0 to GetArrayLength(Lines) - 1 do
  begin
    eq := Pos('=', Lines[i]);
    if eq > 0 then
    begin
      key := Copy(Lines[i], 1, eq - 1);
      val := Copy(Lines[i], eq + 1, Length(Lines[i]) - eq);
      if key = 'NVIDIA' then HasNvidia := (val = '1')
      else if key = 'GPU' then GpuName := val
      else if key = 'NVIDIA_UNSUPPORTED' then Unsupported := val
      else if key = 'NVIDIA_NATIVE' then NativeGpu := (val = '1')
      else if key = 'TRT_SIZE' then TrtSize := val
      else if key = 'DECLINED' then Declined := (val = '1')
      else if key = 'PACKS' then Packs := val;
    end;
  end;
  Result := True;
end;

procedure InitializeWizard;
var
  trtLabel: String;
begin
  GpuName := '';
  HasNvidia := False;
  Unsupported := '';
  NativeGpu := False;
  TrtSize := '';
  Declined := False;
  DeclinedDir := '';
  Packs := '';

  ExtractTemporaryFile('{#UpdaterExe}');
  RunRecommend(ExpandConstant('{tmp}\{#UpdaterExe}'));

  CompPage := CreateInputOptionPage(wpSelectTasks,
    'Components', 'Choose which AI components to install for your hardware.',
    'Selected components download after the core files are copied. You can change this any time ' +
    'from {#AppName}''s App Settings.',
    False, False);

  CompPage.Add('Upscaling models (MangaJaNai and IllustrationJaNai)');
  if HasNvidia and NativeGpu then
    trtLabel := 'TensorRT engines (optional) - only needed for custom models the built-in CUDA kernels can''t run'
  else if HasNvidia then
    trtLabel := 'TensorRT engines - required for NVIDIA upscaling on ' + GpuName + ' (RTX 20 / GTX 16 series); without it, upscaling uses DirectML'
  else if Unsupported <> '' then
    trtLabel := 'TensorRT engines - need an NVIDIA RTX 20 / GTX 16 series or newer GPU (your ' + Unsupported + ' uses the built-in DirectML engine)'
  else
    trtLabel := 'TensorRT engines - need an NVIDIA GPU (your GPU uses the built-in DirectML engine)';
  if HasNvidia and (TrtSize <> '') then
    trtLabel := trtLabel + ' (~' + TrtSize + ')';
  CompPage.Add(trtLabel);

  CompPage.Values[0] := True;
  // TensorRT applies to NVIDIA GPUs from the RTX 20 / GTX 16 series on only; other GPUs use the
  // built-in DirectML engine. Selected by default where CUDA needs it (RTX 20 / GTX 16 series);
  // optional and unselected on RTX 30 series and newer (the built-in CUDA kernels run every default
  // model), unless the install being upgraded has it (TensorRtDefault, CurPageChanged).
  CompPage.Values[1] := HasNvidia and not NativeGpu;
  CompPage.CheckListBox.ItemEnabled[1] := HasNvidia;
end;

// Whether the install in Dir turned TensorRT down and doesn't have it: its own updater's --recommend
// DECLINED line (an updater from before TensorRT could be declined prints none: not declined).
function InstallDeclinedTensorRt(Dir: String): Boolean;
var
  TmpFile, Cmd: String;
  Lines: TArrayOfString;
  i, rc: Integer;
begin
  Result := False;
  if not FileExists(Dir + '\{#UpdaterExe}') then
    Exit;
  TmpFile := ExpandConstant('{tmp}\mjn-declined.txt');
  Cmd := '/C ""' + Dir + '\{#UpdaterExe}" --recommend > "' + TmpFile + '" 2>&1"';
  if not Exec(ExpandConstant('{cmd}'), Cmd, '', SW_HIDE, ewWaitUntilTerminated, rc) then
    Exit;
  if not LoadStringsFromFile(TmpFile, Lines) then
    Exit;
  for i := 0 to GetArrayLength(Lines) - 1 do
    if Lines[i] = 'DECLINED=1' then
      Result := True;
end;

// Whether the install in Dir has TensorRT: components.json records trt-runtime, or its
// inference\aji-runtime.json names the store's TensorRT pack ("trt"), or (an install from before the
// store) the inference folder has TensorRT's library.
function TensorRtInstalledIn(Dir: String): Boolean;
var
  Raw: AnsiString;
  S: String;
begin
  Result := FileExists(AddBackslash(Dir) + 'inference\nvinfer_11.dll');
  if (not Result) and LoadStringFromFile(AddBackslash(Dir) + 'components.json', Raw) then
  begin
    S := String(Raw);
    StringChangeEx(S, ' ', '', True);
    Result := Pos('"trt-runtime":', S) > 0;
  end;
  if (not Result) and LoadStringFromFile(AddBackslash(Dir) + 'inference\aji-runtime.json', Raw) then
  begin
    S := String(Raw);
    StringChangeEx(S, ' ', '', True);
    Result := Pos('"trt":"', S) > 0;
  end;
end;

// The TensorRT box's default for the install in Dir (Declined read for it): on with an NVIDIA GPU that
// needs it (RTX 20 / GTX 16 series alone), off on RTX 30 series and newer (the built-in CUDA kernels
// run every default model) unless that install already has TensorRT, and off where it was turned down.
function TensorRtDefault(Dir: String): Boolean;
begin
  Result := HasNvidia and not Declined and ((not NativeGpu) or TensorRtInstalledIn(Dir));
end;

// The components page: TensorRT's default for the install being upgraded (in the chosen folder):
// unticked where it turned TensorRT down, ticked where it has TensorRT. Read again if the folder
// changes.
procedure CurPageChanged(CurPageID: Integer);
begin
  if (CurPageID = CompPage.ID) and HasNvidia and (DeclinedDir <> WizardDirValue) then
  begin
    DeclinedDir := WizardDirValue;
    Declined := InstallDeclinedTensorRt(WizardDirValue);
    CompPage.Values[1] := TensorRtDefault(WizardDirValue);
  end;
end;

// Record that the user turned TensorRT down (MangaJaNaiUpdater --decline tensorrt), so the app's
// first-launch setup and updates leave its packs out. Best effort.
procedure DeclineTensorRt;
var
  rc: Integer;
begin
  Exec(ExpandConstant('{app}\{#UpdaterExe}'), '--decline tensorrt', ExpandConstant('{app}'),
       SW_HIDE, ewWaitUntilTerminated, rc);
end;

// Install one pack via the installed updater, showing it in the status label (downloads are large).
// Returns True on success.
function InstallPack(Pack: String): Boolean;
var
  rc: Integer;
begin
  WizardForm.StatusLabel.Caption := 'Downloading component: ' + Pack + ' (this may take a few minutes)...';
  WizardForm.Refresh;
  Result := Exec(ExpandConstant('{app}\{#UpdaterExe}'), '--install ' + Pack, ExpandConstant('{app}'),
                 SW_HIDE, ewWaitUntilTerminated, rc) and (rc = 0);
end;

// Install the recommended packs the user kept selected: models-* under the models option, the rest
// (trt-*, including trt-rtx, which is recommended on RTX 20 / GTX 16 series and newer) under the TensorRT
// option. Returns the count that failed.
function InstallSelectedPacks: Integer;
var
  csv, pack: String;
  comma: Integer;
  isModels: Boolean;
begin
  Result := 0;
  csv := Trim(Packs);
  while csv <> '' do
  begin
    comma := Pos(',', csv);
    if comma > 0 then
    begin
      pack := Trim(Copy(csv, 1, comma - 1));
      csv := Copy(csv, comma + 1, Length(csv) - comma);
    end
    else
    begin
      pack := Trim(csv);
      csv := '';
    end;
    if pack = '' then
      Continue;
    isModels := Pos('models-', pack) = 1;
    if (isModels and CompPage.Values[0]) or ((not isModels) and CompPage.Values[1]) then
      if not InstallPack(pack) then
        Result := Result + 1;
  end;
end;

// MangaJaNaiConverterGui 1.x was installed by Velopack to %LOCALAPPDATA%\MangaJaNaiConverterGui.
// Remove it here rather than through its own uninstaller: that runs a hook which deletes
// %APPDATA%\MangaJaNaiConverterGui\models, which may hold models the user added.

function VelopackDir: String;
begin
  Result := ExpandConstant('{localappdata}\{#LegacyName}');
end;

function VelopackRetiredDir: String;
begin
  Result := VelopackDir + '.removing';
end;

function HasVelopackInstall: Boolean;
begin
  Result := FileExists(VelopackDir + '\Update.exe');
end;

// 1.x's default models: PyTorch files that 2.0 can't run. 2.0 ships their ONNX exports and moves
// saved chains to them (UpscaleChain.MigrateModelName), so only files with those names go:
// <digit>x_MangaJaNai_* or <digit>x_IllustrationJaNai_*, ending in .pth or .safetensors. Models the
// user added under any other name stay.
function IsLegacyDefaultModel(Name: String): Boolean;
var
  Lower, Ext: String;
begin
  Lower := Lowercase(Name);
  Ext := ExtractFileExt(Lower);
  Result := (Length(Lower) > 3) and (Lower[1] >= '0') and (Lower[1] <= '9') and (Lower[2] = 'x') and
            ((Pos('_mangajanai_', Lower) = 3) or (Pos('_illustrationjanai_', Lower) = 3)) and
            ((Ext = '.pth') or (Ext = '.safetensors'));
end;

procedure DeleteLegacyDefaultModels;
var
  Dir: String;
  FindRec: TFindRec;
  Names: TStringList;
  i: Integer;
begin
  Dir := ExpandConstant('{userappdata}\{#LegacyName}\models');
  Names := TStringList.Create;
  try
    // Collect first, then delete: don't remove files from the folder being enumerated.
    if FindFirst(Dir + '\*', FindRec) then
    begin
      try
        repeat
          if ((FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) = 0) and IsLegacyDefaultModel(FindRec.Name) then
            Names.Add(FindRec.Name);
        until not FindNext(FindRec);
      finally
        FindClose(FindRec);
      end;
    end;
    for i := 0 to Names.Count - 1 do
      DeleteFile(Dir + '\' + Names[i]);
  finally
    Names.Free;
  end;
end;

function HadLegacyDesktopIcon: Boolean;
begin
  Result := LegacyDesktopIcon;
end;

// Moving the folder fails while 1.x is running, so it doubles as the "is it closed" check, and
// leaves the old install intact if it is still open.
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if HasVelopackInstall then
  begin
    LegacyDesktopIcon := FileExists(ExpandConstant('{userdesktop}\{#LegacyName}.lnk'));
    DelTree(VelopackRetiredDir, True, True, True);
    if not RenameFile(VelopackDir, VelopackRetiredDir) then
      Result := 'Close {#LegacyName} 1.x (and any upscale it is running), then run setup again.' + #13#10#13#10 +
                'Setup replaces the 1.x install. Your settings and the models you added are kept.';
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  failed: Integer;
  pythonDir: String;
begin
  if CurStep = ssInstall then
  begin
    pythonDir := ExpandConstant('{userappdata}\{#LegacyName}\python');
    // Upgrading from 1.x: its install (moved aside in PrepareToInstall), or its Python backend,
    // which 1.x left behind even when its program folder was removed some other way. Its default
    // models only go then, so a 2.0 reinstall never touches the models folder.
    if DirExists(VelopackRetiredDir) or DirExists(pythonDir) then
      DeleteLegacyDefaultModels;
    // 1.x's shortcuts and uninstall entry, under its old name.
    if DirExists(VelopackRetiredDir) then
    begin
      DelTree(VelopackRetiredDir, True, True, True);
      DeleteFile(ExpandConstant('{userprograms}\{#LegacyName}.lnk'));
      DeleteFile(ExpandConstant('{userdesktop}\{#LegacyName}.lnk'));
      RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#LegacyName}');
    end;
    // 1.x's Python backend (several GB): 2.0 runs on its own inference engine instead.
    DelTree(pythonDir, True, True, True);
  end
  else if CurStep = ssPostInstall then
  begin
    // Mark this copy as installed by setup before the updater first runs in it: the updater keeps the
    // plain pack-store ref id (mangajanai-gui, which [UninstallRun] drops) for a copy with this marker
    // or an unins???.exe whose folder this setup's uninstall entry (HKCU ...\Uninstall\<AppId>_is1,
    // InstallLocation) names or that has no entry yet, and a per-copy id for any other copy (a
    // portable zip, or a copy of this folder elsewhere). The marker covers any point where the
    // uninstaller isn't written yet. [UninstallDelete] removes it with the folder.
    SaveStringToFile(ExpandConstant('{app}\installed-by-setup.txt'),
      'Installed by the {#AppName} setup. MangaJaNaiUpdater reads this file; keep it.' + #13#10, False);
    // Re-detect from the now-installed updater: it knows the installed version (so the matching
    // packs), and the network may be available now even if it wasn't at wizard start.
    RunRecommend(ExpandConstant('{app}\{#UpdaterExe}'));
    // A silent install takes the default for this install (DECLINED, from the updater now in place,
    // which reads its components.json; a TensorRT it has; off by default on RTX 30 series and newer);
    // a ticked box installs TensorRT, which takes a decline back.
    if WizardSilent then
      CompPage.Values[1] := TensorRtDefault(ExpandConstant('{app}'));
    // TensorRT unselected where it's on by default (RTX 20 / GTX 16 series): a choice to keep, not a
    // failed download. On RTX 30 series and newer it's off by default: nothing to remember.
    if HasNvidia and not NativeGpu and not CompPage.Values[1] then
      DeclineTensorRt;
    failed := InstallSelectedPacks;
    WizardForm.StatusLabel.Caption := '';
    if failed > 0 then
      MsgBox('Some components could not be downloaded (you may be offline). {#AppName} will still ' +
             'open and finish setting them up, or use App Settings later.',
             mbInformation, MB_OK);
  end;
end;
