Survivalists Mod Manager v0.2.0 (source test build)
Windows .NET Framework 4.x / C# 5 / Windows Forms.

Compile locally with Windows PowerShell 5.1, from this extracted folder:
  $csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
  if (!(Test-Path $csc)) { $csc = "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe" }
  & $csc /nologo /target:winexe /platform:anycpu /optimize+ /out:SurvivalistsModManager.exe /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll SurvivalistsModManager.cs
  if ($LASTEXITCODE -ne 0) { throw "Compilation failed." }

Optional self-test: tests only temporary synthetic files, never the game.
  (Start-Process .\SurvivalistsModManager.exe -ArgumentList '--self-test' -Wait -PassThru).ExitCode
  Expected: 0

Launch by double-clicking SurvivalistsModManager.exe. Keep Mods/ next to it.
Restore your unmodified GameAssembly.dll from your manual backup first
(or use Epic Verify). Close the game before changing files.
Browse to GameAssembly.dll, check desired mods, apply. Restore original
removes all mods. A checked list is the set to apply; it does not report
currently installed mods on launch. Import JSON copies a manifest to Mods/.
Backup and state are stored in .SurvivalistsModManager inside the game folder.
The app refuses unknown changes and overlapping patches. Only use trusted
JSON mods and test in single player, preferably on a separate save.

No game DLL included. No network calls, downloads, external frameworks,
process injection, security changes or admin requirement in the app.
If your Windows setup blocks the executable, do not disable security.
The executable is unsigned; SmartScreen or antivirus may warn.
The manager is not yet compiled or run on Windows in development.
Fast Crafting preserves the exact previously tested patch, 0.5 seconds.
