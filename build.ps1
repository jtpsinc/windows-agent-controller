$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$Src = Join-Path $Root "src"
$Csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$Fx = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$Wpf = Join-Path $Fx "WPF"

if (-not (Test-Path $Csc)) {
    throw "C# compiler not found at $Csc"
}

$SharedSources = @(
    (Join-Path $Src "Models.cs"),
    (Join-Path $Src "EnvironmentDetector.cs"),
    (Join-Path $Src "CliRunner.cs"),
    (Join-Path $Src "DesktopController.cs"),
    (Join-Path $Src "JobManager.cs"),
    (Join-Path $Src "ChatActivityTracker.cs"),
    (Join-Path $Src "LocalApiServer.cs")
)

$Refs = @(
    "/reference:$Fx\System.dll",
    "/reference:$Fx\System.Core.dll",
    "/reference:$Fx\System.Web.Extensions.dll",
    "/reference:$Fx\System.Windows.Forms.dll",
    "/reference:$Fx\System.Xaml.dll",
    "/reference:$Wpf\WindowsBase.dll",
    "/reference:$Wpf\PresentationCore.dll",
    "/reference:$Wpf\PresentationFramework.dll",
    "/reference:$Wpf\UIAutomationClient.dll",
    "/reference:$Wpf\UIAutomationTypes.dll"
)

$GuiOut = Join-Path $Root "AgentController.exe"
$GuiSources = $SharedSources + @(
    (Join-Path $Src "MainWindowController.cs"),
    (Join-Path $Src "GuiProgram.cs")
)
$XamlPath = Join-Path $Src "MainWindow.xaml"

Write-Host "Building AgentController.exe..." -ForegroundColor Cyan
$GuiArgs = @(
    "/nologo",
    "/target:winexe",
    "/platform:anycpu",
    "/optimize+",
    "/out:$GuiOut",
    "/resource:$XamlPath,AgentController.MainWindow.xaml"
) + $Refs + $GuiSources

& $Csc @GuiArgs
if ($LASTEXITCODE -ne 0) {
    throw "Failed to compile AgentController.exe (exit $LASTEXITCODE)"
}

$CliOut = Join-Path $Root "agentctl.exe"
$CliSources = $SharedSources + @(
    (Join-Path $Src "CliProgram.cs")
)

Write-Host "Building agentctl.exe..." -ForegroundColor Cyan
$CliArgs = @(
    "/nologo",
    "/target:exe",
    "/platform:anycpu",
    "/optimize+",
    "/out:$CliOut"
) + $Refs + $CliSources

& $Csc @CliArgs
if ($LASTEXITCODE -ne 0) {
    throw "Failed to compile agentctl.exe (exit $LASTEXITCODE)"
}

Get-Item $GuiOut, $CliOut | Select-Object Name, Length, LastWriteTime | Format-Table -AutoSize
Write-Host "Build succeeded!" -ForegroundColor Green
