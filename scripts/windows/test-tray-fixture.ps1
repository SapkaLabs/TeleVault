param(
    [Parameter(Mandatory)][int]$FixtureProcessId,
    [Parameter(Mandatory)][ValidateSet('Hide', 'Restored')][string]$Action,
    [long]$WindowHandle = 0
)

$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class FixtureWindow {
    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool PostMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
}
'@

$fixture = Get-Process -Id $FixtureProcessId -ErrorAction Stop
if ($Action -ceq 'Hide') {
    $fixture.Refresh()
    $handle = $fixture.MainWindowHandle
} else {
    $handle = [IntPtr] $WindowHandle
}
[uint32]$owner = 0
[void] [FixtureWindow]::GetWindowThreadProcessId($handle, [ref]$owner)
if ($owner -ne $FixtureProcessId) { throw 'The native window does not belong to this synthetic fixture.' }

if ($Action -ceq 'Hide' -and ![FixtureWindow]::PostMessageW($handle, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)) {
    throw 'Could not send Close to the synthetic fixture.'
}
$expected = $Action -ceq 'Restored'
$deadline = [datetime]::UtcNow.AddSeconds(8)
do {
    if ($fixture.HasExited) { throw 'The synthetic fixture exited during the tray check.' }
    if ([FixtureWindow]::IsWindowVisible($handle) -eq $expected) {
        $handle.ToInt64()
        exit 0
    }
    Start-Sleep -Milliseconds 100
} while ([datetime]::UtcNow -lt $deadline)
throw 'The synthetic fixture window did not reach the expected visibility.'
