@echo off
setlocal
set "APP_DIR=%~dp0"
echo Starting Agent Controller...
if not exist "%APP_DIR%AgentController.exe" (
    echo AgentController.exe not found. Building now...
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%APP_DIR%build.ps1"
    if errorlevel 1 (
        echo.
        echo Build failed. See the error output above.
        pause
        exit /b 1
    )
)
start "" "%APP_DIR%AgentController.exe"
if errorlevel 1 (
    echo.
    echo Windows failed to launch AgentController.exe.
    echo Check if SmartScreen or antivirus blocked it, or run it from PowerShell:
    echo   "%APP_DIR%AgentController.exe"
    pause
    exit /b 1
)
