@echo off
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /platform:x64 /target:winexe /out:AncestorsLegacyTrainer.exe Program.cs
if %errorlevel% equ 0 (
    echo Build succeeded: AncestorsLegacyTrainer.exe
) else (
    echo Build failed!
)
pause
