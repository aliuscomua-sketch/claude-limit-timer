# Fetch weekly Claude usage % and write it for the widget. Run by Windows Task Scheduler.
# Asks the Claude Code CLI ("/usage" is a local command: no tokens spent). The CLI owns its login and
# token refresh; this script never touches credentials. On any failure the last value is kept.
param(
    [string]$SampleFile,   # test only: parse this text instead of calling the CLI
    [string]$OutFile = (Join-Path $env:APPDATA 'claude-limit-timer.usage'),
    [string]$LogFile = (Join-Path $env:APPDATA 'claude-limit-timer.log'),
    [string]$RetryFile = (Join-Path $env:APPDATA 'claude-limit-timer.retry'),   # after HTTP 429: do not ask before this time
    [string]$SampleDebugFile   # test only: CLI debug log that goes with $SampleFile
)
$ErrorActionPreference = 'Stop'
$debugFile = $null

# Log only when the message changes, so the file does not grow every run
function Log($m) {
    Write-Output $m
    $last = if (Test-Path $LogFile) { Get-Content $LogFile -Tail 1 } else { '' }
    if (-not ("$last".EndsWith(" $m"))) { Add-Content -Path $LogFile -Value ("{0:yyyy-MM-dd HH:mm:ss} {1}" -f (Get-Date), $m) }
}

try {
    if (Test-Path $RetryFile) {
        $notBefore = [DateTime]::MinValue
        $raw = "$(Get-Content $RetryFile -Raw)".Trim()
        if ([DateTime]::TryParseExact($raw, 's', [Globalization.CultureInfo]::InvariantCulture, 'None', [ref]$notBefore) -and (Get-Date) -lt $notBefore) {
            Write-Output "rate limited, next try after $raw"
            exit 0
        }
    }
    $debug = ''
    if ($SampleFile) {
        $text = Get-Content $SampleFile -Raw
        if ($SampleDebugFile) { $debug = Get-Content $SampleDebugFile -Raw }
    } else {
        # The CLI prints nothing about a 429, only its debug log does. The log is deleted below.
        $debugFile = Join-Path $env:TEMP ('claude-limit-timer-' + [Guid]::NewGuid().ToString('N') + '.log')
        $psi = New-Object Diagnostics.ProcessStartInfo
        $exe = Join-Path $env:USERPROFILE '.local\bin\claude.exe'
        if (-not (Test-Path $exe)) { $exe = (Get-Command claude -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source }
        $psi.FileName = $exe
        $psi.Arguments = '-p "/usage" --output-format json --setting-sources "" --strict-mcp-config --no-session-persistence --debug-file "' + $debugFile + '"'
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
        if (Test-Path $debugFile) { $debug = Get-Content $debugFile -Raw }
    }
    $m = [regex]::Match("$text", '(?im)^\W*Current week \(all models\)\W*(\d+(?:\.\d+)?)\s*%\s*used')
    if (-not $m.Success) {
        if ($debug -match 'status code 429|\b429 remembered') {
            # Honour the server's pause, but wait at least an hour
            $wait = 3600
            if ($debug -match 'not asking again for (\d{1,6})s') { $wait = [Math]::Max($wait, [int]$Matches[1] + 60) }
            Set-Content -Path $RetryFile -Value (Get-Date).AddSeconds($wait).ToString('s')
            Log 'rate limited (HTTP 429), pausing requests'
        } else {
            Log 'no weekly % in /usage output (CLI not logged in? check: claude auth status)'
        }
        exit 1
    }
    Set-Content -Path $OutFile -Value $m.Groups[1].Value
    if (Test-Path $RetryFile) { Remove-Item $RetryFile }
    Log "ok weekly=$($m.Groups[1].Value)"
} catch {
    Log ('error: ' + $_.Exception.Message)
    exit 1
} finally {
    if ($debugFile) { Remove-Item $debugFile -ErrorAction SilentlyContinue }
}
