# Fetch weekly Claude usage % and write it for the widget. Run by Windows Task Scheduler.
# Asks the Claude Code CLI ("/usage" is a local command: no tokens spent). The CLI owns its login and
# token refresh; this script never touches credentials. On any failure the last value is kept.
param(
    [string]$SampleFile,   # test only: parse this text instead of calling the CLI
    [string]$OutFile = (Join-Path $env:APPDATA 'claude-limit-timer.usage'),
    [string]$LogFile = (Join-Path $env:APPDATA 'claude-limit-timer.log')
)
$ErrorActionPreference = 'Stop'

# Log only when the message changes, so the file does not grow every run
function Log($m) {
    Write-Output $m
    $last = if (Test-Path $LogFile) { Get-Content $LogFile -Tail 1 } else { '' }
    if (-not ("$last".EndsWith(" $m"))) { Add-Content -Path $LogFile -Value ("{0:yyyy-MM-dd HH:mm:ss} {1}" -f (Get-Date), $m) }
}

try {
    if ($SampleFile) {
        $text = Get-Content $SampleFile -Raw
    } else {
        $psi = New-Object Diagnostics.ProcessStartInfo
        $exe = Join-Path $env:USERPROFILE '.local\bin\claude.exe'
        if (-not (Test-Path $exe)) { $exe = (Get-Command claude -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source }
        $psi.FileName = $exe
        $psi.Arguments = '-p "/usage" --output-format json --setting-sources "" --strict-mcp-config --no-session-persistence'
        $psi.WorkingDirectory = $env:TEMP
        $psi.UseShellExecute = $false
        $psi.CreateNoWindow = $true
        $psi.RedirectStandardInput = $true
        $psi.RedirectStandardOutput = $true
        $psi.StandardOutputEncoding = [Text.Encoding]::UTF8
        $p = [Diagnostics.Process]::Start($psi)
        $p.StandardInput.Close()
        $read = $p.StandardOutput.ReadToEndAsync()
        if (-not $p.WaitForExit(60000)) { $p.Kill(); throw 'claude timed out' }
        $text = ($read.Result | ConvertFrom-Json).result
    }
    $m = [regex]::Match("$text", '(?im)^\W*Current week \(all models\)\W*(\d+(?:\.\d+)?)\s*%\s*used')
    if (-not $m.Success) { Log 'no weekly % in /usage output (CLI not logged in? run: claude auth login)'; exit 1 }
    Set-Content -Path $OutFile -Value $m.Groups[1].Value
    Log "ok weekly=$($m.Groups[1].Value)"
} catch {
    Log ('error: ' + $_.Exception.Message)
    exit 1
}
