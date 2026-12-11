$program = Join-Path (Split-Path -Parent $PSScriptRoot) 'Foxmail选区翻译.exe'
$wasOpen = $false

while (Test-Path -LiteralPath $program -PathType Leaf) {
    $window = Get-Process -Name Foxmail -ErrorAction SilentlyContinue |
        Where-Object { $_.MainWindowHandle -ne [IntPtr]::Zero } |
        Select-Object -First 1
    $isOpen = $null -ne $window
    if ($isOpen -and -not $wasOpen) {
        $running = Get-Process -Name 'Foxmail选区翻译' -ErrorAction SilentlyContinue |
            Where-Object { $_.SessionId -eq $window.SessionId }
        if (-not $running) {
            try {
                Start-Process -FilePath $program -WorkingDirectory (Split-Path -Parent $program) -ErrorAction Stop
            } catch {
                Start-Sleep -Seconds 3
                continue
            }
        }
    }
    $wasOpen = $isOpen
    Start-Sleep -Seconds 1
}
