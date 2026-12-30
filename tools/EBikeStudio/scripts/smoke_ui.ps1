# UI smoke test: launches EBikeStudio, clicks Start Sim, reads the status bar, then stops.
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File tools/EBikeStudio/scripts/smoke_ui.ps1
# Looks elements up by AutomationId (the x:Name in MainWindow.xaml) to stay ASCII-only.
# Prefers the published Release exe; falls back to the Debug build.
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$exe = "$PSScriptRoot/../publish/win-x64/EBikeStudio.exe"
if (-not (Test-Path $exe)) {
    $exe = "$PSScriptRoot/../src/EBike.App/bin/Debug/net8.0-windows/EBikeStudio.exe"
}
$exe = (Resolve-Path $exe).Path
"Exe : $exe"

$p = Start-Process -FilePath $exe -PassThru
try {
    for ($i = 0; $i -lt 40 -and $p.MainWindowHandle -eq 0; $i++) {
        Start-Sleep -Milliseconds 250
        $p.Refresh()
    }
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
    "Window: $($root.Current.Name)"

    $findById = {
        param($id)
        $cond = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
        $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
    }

    $start = & $findById 'StartSimBtn'
    if ($null -eq $start) { throw 'Start button not found' }
    $start.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Seconds 4

    $stats = & $findById 'StatsText'
    $status = & $findById 'StatusText'
    "Stats : $($stats.Current.Name)"
    "Status: $($status.Current.Name)"

    $stop = & $findById 'StopSimBtn'
    $stop.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 500
    "AfterStop: $($status.Current.Name)"
    "Alive: $(-not $p.HasExited)"
}
finally {
    if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force }
}
