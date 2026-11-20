param(
    [Parameter(Mandatory)][int]$FixtureProcessId,
    [Parameter(Mandatory)][ValidateSet('Cancel', 'Stop', 'Start')][string]$Action
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class ServiceFixtureWindow {
    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool PostMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindow(string className, string title);

    [DllImport("user32.dll")]
    public static extern IntPtr GetWindow(IntPtr window, uint command);
}
'@

function Wait-For([scriptblock]$Query) {
    $deadline = [datetime]::UtcNow.AddSeconds(8)
    do {
        $value = & $Query
        if ($value) { return $value }
        Start-Sleep -Milliseconds 100
    } while ([datetime]::UtcNow -lt $deadline)
    throw 'The synthetic service did not reach the expected state.'
}

function Find-Control([IntPtr]$Owner, [string]$Name) {
    $window = [Windows.Automation.AutomationElement]::FromHandle($Owner)
    $match = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $Name)
    $control = $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $match)
    if ($control -and $control.Current.IsEnabled) { $control }
}

function Click-Control([IntPtr]$Owner, [string]$Name) {
    $control = Wait-For { Find-Control $Owner $Name }
    $handle = [IntPtr] $control.Current.NativeWindowHandle
    if ($handle -eq [IntPtr]::Zero -or ![ServiceFixtureWindow]::PostMessageW($handle, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)) {
        throw 'The native service control was unavailable.'
    }
}

$fixture = Get-Process -Id $FixtureProcessId -ErrorAction Stop
$ownerWindow = Wait-For {
    $fixture.Refresh()
    if ($fixture.MainWindowTitle -ceq 'TeleVault') { $fixture.MainWindowHandle }
}
if ($Action -ceq 'Start') {
    Click-Control $ownerWindow 'Start'
    Click-Control $ownerWindow 'Open browser'
    exit 0
}

Click-Control $ownerWindow 'Stop'
$dialogWindow = Wait-For {
    $dialog = [ServiceFixtureWindow]::FindWindow('#32770', 'Stop the TeleVault service?')
    if ($dialog -ne [IntPtr]::Zero -and [ServiceFixtureWindow]::GetWindow($dialog, 4) -eq $ownerWindow) { $dialog }
}
if ($Action -ceq 'Cancel') {
    Click-Control $dialogWindow 'Cancel'
    [void](Wait-For { Find-Control $ownerWindow 'Stop' })
} else {
    Click-Control $dialogWindow 'OK'
    [void](Wait-For { Find-Control $ownerWindow 'Start' })
}
