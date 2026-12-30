# Tests the ClaudeUsageWidget.exe in this repository, or the one given with -Exe. Takes under a minute.
# -TestMachine adds the tests that change the startup setting, cover the screen and need a
# signed-out Claude Code. Only use it on a machine that is thrown away afterwards.
param([switch]$TestMachine, [string]$Exe = (Join-Path (Split-Path $PSScriptRoot) 'ClaudeUsageWidget.exe'))
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = New-Object Text.UTF8Encoding $false } catch { } # not every host has a console
$root = Split-Path $PSScriptRoot
$widget = (Resolve-Path -LiteralPath $Exe).ProviderPath
$work = Join-Path ([IO.Path]::GetTempPath()) "widget-tests-$PID"
New-Item -ItemType Directory -Force $work | Out-Null

# Check that the source builds, then build the test program.
& (Join-Path $root 'build.ps1') -Out (Join-Path $work 'built.exe')
$net = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
& "$net\csc.exe" /nologo "/out:$work\WidgetTests.exe" "/win32manifest:$root\src\app.manifest" "/lib:$net,$net\WPF" `
    /r:System.Drawing.dll /r:System.Xaml.dll /r:WindowsBase.dll /r:PresentationCore.dll /r:PresentationFramework.dll "$PSScriptRoot\WidgetTests.cs"
if ($LASTEXITCODE -ne 0) { throw 'The tests did not build' }

function Invoke-Tests([string[]]$Names) {
    $runs = foreach ($name in $Names) {
        $log = Join-Path $work "$name.log"
        $process = Start-Process "$work\WidgetTests.exe" -ArgumentList "`"$widget`"", "`"$work\$name`"", $name -PassThru -WindowStyle Hidden -RedirectStandardOutput $log
        $null = $process.Handle # keeps the exit code readable
        [pscustomobject]@{ Name = $name; Process = $process; Log = $log }
    }
    if ($Names -contains 'explorer') {
        for ($i = 0; $i -lt 60 -and -not (Test-Path "$work\explorer\ready.txt"); $i++) { Start-Sleep 1 }
        Stop-Process -Name explorer -Force
        Start-Sleep 6 # Windows normally starts it again by itself
        if (-not (Get-Process explorer -ErrorAction SilentlyContinue)) { Start-Process explorer.exe }
    }
    foreach ($run in $runs) {
        $finished = $run.Process.WaitForExit(150000)
        if (-not $finished) { $run.Process.Kill() }
        Get-Content $run.Log -Encoding utf8 | ForEach-Object { "[$($run.Name)] $_" }
        if (-not $finished) { "[$($run.Name)] FAIL took too long" }
        elseif ($run.Process.ExitCode -lt 0) { "[$($run.Name)] FAIL crashed with $($run.Process.ExitCode)" }
    }
}

$results = @(Invoke-Tests 'colors', 'corners', 'restart', 'reset', 'versions', 'settings', 'titlebar')
if ($TestMachine) { foreach ($name in 'menu', 'theme', 'screen', 'ontop', 'real', 'explorer') { $results += @(Invoke-Tests $name) } }

$system = Get-CimInstance Win32_OperatingSystem
$failed = @($results -match '\] FAIL')
$summary = "$($system.Caption), build $($system.BuildNumber): $(@($results -match '\] PASS').Count) passed, $($failed.Count) failed"
$results
$summary
if ($env:GITHUB_ACTIONS) {
    # Shows the results on the run's page without opening the log. GitHub cuts long text, so failures
    # come first and passed checks go without their details.
    $kind = if ($failed.Count) { 'error' } else { 'notice' }
    $passed = $results -match '\] PASS' -notmatch '^\[(colors|corners|versions)\]' -replace '  \(.*', ''
    $text = (@($summary) + $failed + $passed) -join "`n" -replace '%', '%25' -replace "`r", '' -replace "`n", '%0A'
    "::$kind title=Widget tests::$text"
}
Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
if ($failed.Count -or -not $results.Count) { exit 1 }
