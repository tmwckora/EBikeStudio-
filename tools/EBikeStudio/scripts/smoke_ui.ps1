# UI smoke test: launches EBikeStudio, picks Simulation in the port-select dialog,
# clicks Start Sim, reads the status bar, then stops.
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
    $dialogHandle = $p.MainWindowHandle
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($dialogHandle)
    "Window: $($root.Current.Name)"

    $findById = {
        param($id)
        $cond = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
        $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
    }

    # Port-select dialog: SimRadio is checked by default, just click Launch.
    $launch = & $findById 'LaunchBtn'
    if ($null -eq $launch) { throw 'Launch button not found in port-select dialog' }
    $launch.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()

    # Wait for the dialog to close and MainWindow to take over the process handle.
    for ($i = 0; $i -lt 40; $i++) {
        Start-Sleep -Milliseconds 250
        $p.Refresh()
        if ($p.HasExited) { throw 'App exited during port selection' }
        if ($p.MainWindowHandle -ne 0 -and $p.MainWindowHandle -ne $dialogHandle) { break }
    }
    if ($p.MainWindowHandle -eq $dialogHandle) { throw 'MainWindow did not open after Launch' }
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
    "Window: $($root.Current.Name)"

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
