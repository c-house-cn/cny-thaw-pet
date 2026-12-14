@echo off
chcp 65001 >nul
cd /d "%~dp0"
if not exist "%~dp0dist\AndyDefrostPet.exe" (
    echo 正在调用 Windows 内置编译器生成 2027 春节解冻桌宠...
    powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0src\build.ps1"
)
start "" /D "%~dp0dist" "%~dp0dist\AndyDefrostPet.exe"
exit
