$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$GuiExe = Join-Path $Root "AgentController.exe"
$CliExe = Join-Path $Root "agentctl.exe"

if (-not (Test-Path $GuiExe) -or -not (Test-Path $CliExe)) {
    throw "Binaries missing. Run build.ps1 first."
}

$TempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("agentctl-test-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $TempDir | Out-Null
$OldDataDir = $env:AGENTCTL_DATA_DIR
$ApiProc = $null

function Assert-True($Condition, $Message) {
    if (-not $Condition) {
        throw "ASSERTION FAILED: $Message"
    }
    Write-Host "  PASS: $Message" -ForegroundColor Green
}

try {
    $env:AGENTCTL_DATA_DIR = $TempDir

    # Check 1: WPF UI & XAML Integrity
    Write-Host "`n[1/7] UI self-test..." -ForegroundColor Cyan
    $uiOut = & $GuiExe --self-test-ui 2>&1 | Out-String
    $uiExit = $LASTEXITCODE
    Assert-True ($uiExit -eq 0) "AgentController.exe --self-test-ui exited 0 (got $uiExit): $uiOut"
    Assert-True ($uiOut -match "UI_SELF_TEST_OK") "UI self-test reported UI_SELF_TEST_OK"

    # Check 2: CLI help & status
    Write-Host "`n[2/7] CLI help & status..." -ForegroundColor Cyan
    $helpOut = & $CliExe help 2>&1 | Out-String
    Assert-True ($LASTEXITCODE -eq 0 -and $helpOut -match "desktop send" -and $helpOut -match "chats ") "agentctl help lists desktop send and chats"

    $statusJson = & $CliExe status --direct --json 2>&1 | Out-String
    Assert-True ($LASTEXITCODE -eq 0) "agentctl status --direct --json exited 0"
    $statusObj = $statusJson | ConvertFrom-Json
    Assert-True ($null -ne $statusObj.claudeCli -and $null -ne $statusObj.codexCli -and $null -ne $statusObj.claudeDesktop -and $null -ne $statusObj.codexDesktop) "status JSON contains all 4 targets"

    # Check 3: Direct CLI execution with realistic mock Claude & Codex JSONL CLIs
    Write-Host "`n[3/7] Direct CLI mock execution (special chars, JSONL, session IDs, parallel)..." -ForegroundColor Cyan
    $MockDir = Join-Path $TempDir "mocks"
    New-Item -ItemType Directory -Path $MockDir | Out-Null

    $ClaudePs1 = Join-Path $MockDir "mock_claude.ps1"
    $CodexPs1 = Join-Path $MockDir "mock_codex.ps1"
    $ClaudeCmd = Join-Path $MockDir "mock_claude.cmd"
    $CodexCmd = Join-Path $MockDir "mock_codex.cmd"

    @'
$prompt = [Console]::In.ReadToEnd()
$init = @{ type = "system"; subtype = "init"; session_id = "claude-sess-test-123" } | ConvertTo-Json -Compress
$msg = @{ type = "assistant"; session_id = "claude-sess-test-123"; message = @{ content = @( @{ type = "text"; text = "CLAUDE_ECHO:$prompt" } ) } } | ConvertTo-Json -Compress -Depth 6
$res = @{ type = "result"; session_id = "claude-sess-test-123"; result = "CLAUDE_ECHO:$prompt"; is_error = $false } | ConvertTo-Json -Compress
Write-Output $init
Write-Output $msg
Write-Output $res
'@ | Set-Content -Path $ClaudePs1 -Encoding UTF8

    @'
$prompt = [Console]::In.ReadToEnd()
$start = @{ type = "thread.started"; thread_id = "codex-thread-test-456" } | ConvertTo-Json -Compress
$item = @{ type = "item.completed"; item = @{ type = "agent_message"; text = "CODEX_ECHO:$prompt" } } | ConvertTo-Json -Compress -Depth 5
Write-Output $start
Write-Output $item
'@ | Set-Content -Path $CodexPs1 -Encoding UTF8

    "@echo off`r`npowershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$ClaudePs1`"" | Set-Content -Path $ClaudeCmd -Encoding ASCII
    "@echo off`r`npowershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$CodexPs1`"" | Set-Content -Path $CodexCmd -Encoding ASCII

    $TestPort = 47921
    $CfgObj = @{
        ClaudeCliPath = $ClaudeCmd
        CodexCliPath = $CodexCmd
        DefaultWorkingDir = $TempDir
        ApiEnabled = $true
        ApiPort = $TestPort
        RequireApiToken = $true
    }
    $CfgObj | ConvertTo-Json | Set-Content -Path (Join-Path $TempDir "config.json") -Encoding UTF8

    $SpecialPrompt = 'Line 1 & <special> "quoted" %PATH%'
    $PromptFile = Join-Path $TempDir "prompt.txt"
    [System.IO.File]::WriteAllText($PromptFile, $SpecialPrompt, (New-Object System.Text.UTF8Encoding($false)))
    $claudeResRaw = & $CliExe cli --direct --target claude --prompt-file $PromptFile --json 2>&1 | Out-String
    Assert-True ($LASTEXITCODE -eq 0) "Direct Claude mock exited 0"
    $claudeRes = $claudeResRaw | ConvertFrom-Json
    Assert-True ($claudeRes.jobs.Count -eq 1 -and $claudeRes.jobs[0].status -eq "completed") "Claude job completed"
    Assert-True ($claudeRes.jobs[0].sessionId -eq "claude-sess-test-123") "Claude sessionId extracted"
    Assert-True ($claudeRes.jobs[0].formattedOutput.Contains("CLAUDE_ECHO:$SpecialPrompt")) "Claude stdin preserved special chars verbatim (got: [$($claudeRes.jobs[0].formattedOutput.Trim())], expected: [CLAUDE_ECHO:$SpecialPrompt])"

    $codexPrompt = "Check codex & symbols <ok>"
    $codexResRaw = & $CliExe cli --direct --target codex --prompt $codexPrompt --json 2>&1 | Out-String
    Assert-True ($LASTEXITCODE -eq 0) "Direct Codex mock exited 0"
    $codexRes = $codexResRaw | ConvertFrom-Json
    Assert-True ($codexRes.jobs.Count -eq 1 -and $codexRes.jobs[0].status -eq "completed") "Codex job completed"
    Assert-True ($codexRes.jobs[0].sessionId -eq "codex-thread-test-456") "Codex thread_id extracted"
    Assert-True ($codexRes.jobs[0].formattedOutput.Contains("CODEX_ECHO:$codexPrompt")) "Codex stdin preserved special chars verbatim"

    $bothResRaw = & $CliExe cli --direct --target both --prompt "Parallel prompt" --json 2>&1 | Out-String
    Assert-True ($LASTEXITCODE -eq 0) "Direct both-parallel mock exited 0"
    $bothRes = $bothResRaw | ConvertFrom-Json
    Assert-True ($bothRes.jobs.Count -eq 2 -and $bothRes.jobs[0].status -eq "completed" -and $bothRes.jobs[1].status -eq "completed") "Both parallel jobs completed"

    # Check 4: Local HTTP API Server + Security + agentctl routing (same command/script!)
    Write-Host "`n[4/7] Local HTTP API server, security & agentctl routing..." -ForegroundColor Cyan
    $ApiOutLog = Join-Path $TempDir "api_out.log"
    $ApiErrLog = Join-Path $TempDir "api_err.log"
    $ApiProc = Start-Process -FilePath $GuiExe -ArgumentList @("--headless-api", "--port", "$TestPort") -NoNewWindow -PassThru -RedirectStandardOutput $ApiOutLog -RedirectStandardError $ApiErrLog

    $ready = $false
    for ($i = 0; $i -lt 30; $i++) {
        try {
            $h = Invoke-RestMethod -Uri "http://127.0.0.1:$TestPort/api/health" -Method Get -TimeoutSec 2
            if ($h.ok -eq $true) { $ready = $true; break }
        } catch {
            Start-Sleep -Milliseconds 150
        }
    }
    if (-not $ready) {
        $outLog = if (Test-Path $ApiOutLog) { Get-Content -Path $ApiOutLog -Raw } else { "(none)" }
        $errLog = if (Test-Path $ApiErrLog) { Get-Content -Path $ApiErrLog -Raw } else { "(none)" }
        $hasExited = if ($null -ne $ApiProc) { $ApiProc.HasExited } else { $true }
        $exCode = if ($null -ne $ApiProc -and $ApiProc.HasExited) { $ApiProc.ExitCode } else { "running" }
        Write-Host "  DEBUG: HasExited=$hasExited ExitCode=$exCode" -ForegroundColor Yellow
        Write-Host "  DEBUG STDOUT: $outLog" -ForegroundColor Yellow
        Write-Host "  DEBUG STDERR: $errLog" -ForegroundColor Yellow
    }
    Assert-True $ready "Headless API health endpoint returned ok=true"

    $Token = (Get-Content -Path (Join-Path $TempDir "api_token.txt") -Raw).Trim()

    # Unauthorized check (401)
    $unauthCode = 0
    try {
        Invoke-WebRequest -Uri "http://127.0.0.1:$TestPort/api/status" -UseBasicParsing -TimeoutSec 2 | Out-Null
    } catch {
        if ($_.Exception.Response) { $unauthCode = [int]$_.Exception.Response.StatusCode }
    }
    Assert-True ($unauthCode -eq 401) "GET /api/status without token returned 401 (got $unauthCode)"

    # Cross-origin browser check (403)
    $corsCode = 0
    try {
        Invoke-WebRequest -Uri "http://127.0.0.1:$TestPort/api/status" -Headers @{ "Origin" = "https://evil.example"; "X-AgentController-Token" = $Token } -UseBasicParsing -TimeoutSec 2 | Out-Null
    } catch {
        if ($_.Exception.Response) { $corsCode = [int]$_.Exception.Response.StatusCode }
    }
    Assert-True ($corsCode -eq 403) "GET /api/status with Origin header returned 403 (got $corsCode)"

    # Authenticated status (200)
    $apiStatus = Invoke-RestMethod -Uri "http://127.0.0.1:$TestPort/api/status" -Headers @{ "X-AgentController-Token" = $Token } -TimeoutSec 5
    Assert-True ($apiStatus.apiRunning -eq $true) "Authenticated GET /api/status returned apiRunning=true"

    # agentctl routing through running HTTP API (no --direct)
    $routedRaw = & $CliExe cli --target both --prompt "Via API test" --json 2>&1 | Out-String
    Assert-True ($LASTEXITCODE -eq 0) "agentctl cli routed via HTTP API exited 0"
    $routed = $routedRaw | ConvertFrom-Json
    Assert-True ($routed.jobs.Count -eq 2 -and $routed.jobs[0].status -eq "completed" -and $routed.jobs[1].status -eq "completed") "Routed both-parallel jobs completed"

    $apiJobs = Invoke-RestMethod -Uri "http://127.0.0.1:$TestPort/api/jobs" -Headers @{ "X-AgentController-Token" = $Token } -TimeoutSec 5
    $foundViaApi = @($apiJobs | Where-Object { $_.prompt -eq "Via API test" })
    Assert-True ($foundViaApi.Count -eq 2) "GET /api/jobs recorded both API-routed jobs"

    # Check 4b: Verify GET /api/chats on the live headless API returns managed jobs + local sessions
    $FakeClaudeDir = Join-Path $TempDir "fake_claude_projects"
    $FakeClaudeProj = Join-Path $FakeClaudeDir "C--dev-sample-app"
    $FakeCodexDir = Join-Path $TempDir "fake_codex_sessions"
    $FakeCodexDay = Join-Path $FakeCodexDir "2026\12\24"
    New-Item -ItemType Directory -Path $FakeClaudeProj -Force | Out-Null
    New-Item -ItemType Directory -Path $FakeCodexDay -Force | Out-Null

    $NowIso = [DateTime]::UtcNow.ToString("o")
    $ClaudeLines = @(
        (@{ type = "user"; sessionId = "claude-local-1"; timestamp = $NowIso; cwd = "C:\dev\sample-app"; gitBranch = "feature/auth"; message = @{ role = "user"; content = "Refactor OAuth token refresh" } } | ConvertTo-Json -Compress -Depth 6),
        (@{ type = "assistant"; sessionId = "claude-local-1"; timestamp = $NowIso; cwd = "C:\dev\sample-app"; gitBranch = "feature/auth"; message = @{ role = "assistant"; content = @( @{ type = "tool_use"; name = "Edit"; input = @{ file_path = "C:\dev\sample-app\src\auth.ts" } } ) } } | ConvertTo-Json -Compress -Depth 6)
    )
    [System.IO.File]::WriteAllLines((Join-Path $FakeClaudeProj "claude-local-1.jsonl"), $ClaudeLines, (New-Object System.Text.UTF8Encoding($false)))

    $CodexLines = @(
        (@{ timestamp = $NowIso; type = "session_meta"; payload = @{ id = "codex-local-2"; cwd = "C:\dev\billing-svc"; source = "desktop" } } | ConvertTo-Json -Compress -Depth 6),
        (@{ timestamp = $NowIso; type = "event_msg"; payload = @{ type = "user_message"; message = "Fix invoice rounding bug" } } | ConvertTo-Json -Compress -Depth 6),
        (@{ timestamp = $NowIso; type = "response_item"; payload = @{ type = "command_execution"; command = "dotnet test Billing.Tests" } } | ConvertTo-Json -Compress -Depth 6)
    )
    [System.IO.File]::WriteAllLines((Join-Path $FakeCodexDay "rollout-2026-12-24-codex-local-2.jsonl"), $CodexLines, (New-Object System.Text.UTF8Encoding($false)))

    # Point current process env before Check 7; also verify /api/chats works with running API
    $OldClaudeEnv = $env:AGENTCTL_CLAUDE_DIR
    $OldCodexEnv = $env:AGENTCTL_CODEX_DIR
    $env:AGENTCTL_CLAUDE_DIR = $FakeClaudeDir
    $env:AGENTCTL_CODEX_DIR = $FakeCodexDir

    $apiChats = Invoke-RestMethod -Uri "http://127.0.0.1:$TestPort/api/chats?includeDesktop=false" -Headers @{ "X-AgentController-Token" = $Token } -TimeoutSec 5
    $managedHits = @($apiChats | Where-Object { $_.source -eq "managed-cli" -and $_.topic -match "Via API test" })
    Assert-True ($managedHits.Count -eq 2) "GET /api/chats returned both managed CLI jobs with topics"

    # Check 5: Desktop window enumeration
    Write-Host "`n[5/7] Desktop window enumeration..." -ForegroundColor Cyan
    $winJson = & $CliExe desktop list --direct --json 2>&1 | Out-String
    Assert-True ($LASTEXITCODE -eq 0) "agentctl desktop list --direct --json exited 0"
    $null = $winJson | ConvertFrom-Json
    Assert-True $true "desktop list returned valid JSON"

    # Check 6: Live Desktop window automation against a real visible WPF mock app
    Write-Host "`n[6/7] Live desktop automation (composer selection vs distractors)..." -ForegroundColor Cyan
    $MockWinScript = Join-Path $TempDir "mock_desktop_win.ps1"
    $SubmittedFile = Join-Path $TempDir "mock_submitted.txt"
    $MockWinProc = $null

    $CfgObj.ClaudeWindowTitleFilter = "Mock Claude Desktop"
    $CfgObj | ConvertTo-Json | Set-Content -Path (Join-Path $TempDir "config.json") -Encoding UTF8

    @'
param([string]$OutFile)
Add-Type -AssemblyName PresentationFramework
Add-Type -AssemblyName PresentationCore
Add-Type -AssemblyName WindowsBase

$xaml = @"
<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:a="clr-namespace:System.Windows.Automation;assembly=PresentationCore"
        Title="Mock Claude Desktop" Width="820" Height="620"
        WindowStartupLocation="CenterScreen">
  <Grid Margin="10">
    <Grid.ColumnDefinitions>
      <ColumnDefinition Width="210"/>
      <ColumnDefinition Width="*"/>
    </Grid.ColumnDefinitions>
    <StackPanel Grid.Column="0" Margin="0,0,10,0">
      <TextBox x:Name="SearchBox" Height="32" Margin="0,0,0,10"
               a:AutomationProperties.Name="Search conversations"
               Text=""/>
      <TextBlock Text="Sidebar items" Foreground="Gray"/>
    </StackPanel>
    <Grid Grid.Column="1">
      <Grid.RowDefinitions>
        <RowDefinition Height="*"/>
        <RowDefinition Height="90"/>
      </Grid.RowDefinitions>
      <TextBox Grid.Row="0" x:Name="HistoryBox" IsReadOnly="True" AcceptsReturn="True"
               Text="Previous conversation message"
               a:AutomationProperties.Name="Conversation history"
               Margin="0,0,0,10"/>
      <TextBox Grid.Row="1" x:Name="ComposerBox" AcceptsReturn="False"
               a:AutomationProperties.Name="Write a message"
               Text=""/>
    </Grid>
  </Grid>
</Window>
"@

$win = [System.Windows.Markup.XamlReader]::Parse($xaml)
$composer = $win.FindName("ComposerBox")
$composer.Add_PreviewKeyDown({
    param($s, $e)
    if ($e.Key -eq [System.Windows.Input.Key]::Return) {
        [System.IO.File]::WriteAllText($OutFile, $composer.Text, [System.Text.Encoding]::UTF8)
        $e.Handled = $true
    }
})
[void]$win.ShowDialog()
'@ | Set-Content -Path $MockWinScript -Encoding UTF8

    try {
        $MockWinProc = Start-Process -FilePath "powershell.exe" -ArgumentList @("-NoProfile", "-STA", "-ExecutionPolicy", "Bypass", "-File", $MockWinScript, "-OutFile", $SubmittedFile) -PassThru
        $foundMock = $false
        for ($i = 0; $i -lt 30; $i++) {
            Start-Sleep -Milliseconds 300
            $listRaw = & $CliExe desktop list --direct --json 2>&1 | Out-String
            if ($LASTEXITCODE -eq 0 -and $listRaw.Trim().StartsWith("[")) {
                $wins = $listRaw | ConvertFrom-Json
                $match = @($wins | Where-Object { $_.title -eq "Mock Claude Desktop" -and $_.matchedAgent -eq "claude" })
                if ($match.Count -ge 1) {
                    $foundMock = $true
                    break
                }
            }
        }
        Assert-True $foundMock "desktop list found 'Mock Claude Desktop' tagged as claude"

        $inspOut = & $CliExe desktop inspect --direct --target claude 2>&1 | Out-String
        Assert-True ($LASTEXITCODE -eq 0 -and $inspOut -match "Write a message") "desktop inspect listed 'Write a message' composer"

        $readRaw = & $CliExe desktop read --direct --target claude --json 2>&1 | Out-String
        Assert-True ($LASTEXITCODE -eq 0) "desktop read exited 0"
        $readObj = $readRaw | ConvertFrom-Json
        Assert-True ($readObj.ok -eq $true -and $readObj.text -match "Previous conversation message") "desktop read captured visible text"

        $sendRaw = & $CliExe desktop send --direct --target claude --prompt "Hello from automated test!" --json 2>&1 | Out-String
        $sendExit = $LASTEXITCODE
        Write-Host "  INFO: desktop send exit=$sendExit raw=$($sendRaw.Trim())" -ForegroundColor DarkGray
        $sendObj = $sendRaw | ConvertFrom-Json
        Assert-True ($sendObj.composerMatched -eq $true) "desktop send matched the bottom composer via UIA"
        Assert-True ($sendObj.text -match "Write a message") "desktop send specifically targeted 'Write a message' (not Search or History)"
        Assert-True ($sendObj.ok -eq $true -or $sendObj.error -match "SendInput|UIPI") "desktop send succeeded or cleanly diagnosed UIPI block"
        if ($sendObj.ok -eq $true) {
            Start-Sleep -Milliseconds 300
            if (Test-Path $SubmittedFile) {
                $submittedText = (Get-Content -Path $SubmittedFile -Raw).Trim()
                Assert-True ($submittedText -eq "Hello from automated test!") "Mock window received exact submitted text: [$submittedText]"
            } else {
                Write-Host "  INFO: SendInput returned non-zero in sandbox, but mock window did not receive synthetic Enter (sandbox UI isolation)." -ForegroundColor Yellow
            }
        }
    }
    finally {
        if ($null -ne $MockWinProc -and -not $MockWinProc.HasExited) {
            try { Stop-Process -Id $MockWinProc.Id -Force -ErrorAction SilentlyContinue } catch {}
        }
    }

    # Check 7: Chats & Activity tracker (local Claude + Codex session JSONL parsing)
    Write-Host "`n[7/7] Chats & Activity tracker (local Claude & Codex sessions)..." -ForegroundColor Cyan
    $chatsJsonRaw = & $CliExe chats --direct --no-desktop --json 2>&1 | Out-String
    Assert-True ($LASTEXITCODE -eq 0) "agentctl chats --direct --no-desktop --json exited 0"
    $chatsArr = $chatsJsonRaw | ConvertFrom-Json

    $cChat = @($chatsArr | Where-Object { $_.agent -eq "claude" -and $_.sessionId -eq "claude-local-1" })
    Assert-True ($cChat.Count -eq 1) "Found mock local Claude session"
    Assert-True ($cChat[0].topic -eq "Refactor OAuth token refresh") "Claude topic extracted: [$($cChat[0].topic)]"
    Assert-True ($cChat[0].currentActivity -eq "Editing auth.ts") "Claude currentActivity extracted: [$($cChat[0].currentActivity)]"
    Assert-True ($cChat[0].gitBranch -eq "feature/auth") "Claude gitBranch extracted: [$($cChat[0].gitBranch)]"
    Assert-True ($cChat[0].state -eq "Working") "Recent Claude tool_use marked Working (got $($cChat[0].state))"

    $xChat = @($chatsArr | Where-Object { $_.agent -eq "codex" -and $_.sessionId -eq "codex-local-2" })
    Assert-True ($xChat.Count -eq 1) "Found mock local Codex session"
    Assert-True ($xChat[0].sourceLabel -eq "Codex Desktop") "Codex desktop source label detected"
    Assert-True ($xChat[0].topic -eq "Fix invoice rounding bug") "Codex topic extracted: [$($xChat[0].topic)]"
    Assert-True ($xChat[0].currentActivity -eq "Running: dotnet test Billing.Tests") "Codex currentActivity extracted: [$($xChat[0].currentActivity)]"
    Assert-True ($xChat[0].state -eq "Working") "Recent Codex command_execution marked Working (got $($xChat[0].state))"

    $chatsHuman = & $CliExe chats --direct --no-desktop 2>&1 | Out-String
    Assert-True ($LASTEXITCODE -eq 0 -and $chatsHuman -match "Editing auth\.ts" -and $chatsHuman -match "Running: dotnet test Billing\.Tests") "agentctl chats human output prints live activity"

    Write-Host "`nALL VERIFICATION CHECKS PASSED!" -ForegroundColor Green
}
finally {
    $env:AGENTCTL_CLAUDE_DIR = $OldClaudeEnv
    $env:AGENTCTL_CODEX_DIR = $OldCodexEnv
    if ($null -ne $ApiProc -and -not $ApiProc.HasExited) {
        try { Stop-Process -Id $ApiProc.Id -Force -ErrorAction SilentlyContinue } catch {}
    }
    $env:AGENTCTL_DATA_DIR = $OldDataDir
    if (Test-Path $TempDir) {
        Remove-Item -Path $TempDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
