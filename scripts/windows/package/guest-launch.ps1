$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

$reportPath = 'C:\TeleVaultTestOutput\result.json'
$report = [ordered]@{ passed = $false; edgeFirstRunPolicy = 'HideFirstRunExperience in disposable guest'; networking = 'Disabled' }
$phase = 'identifying the clean Windows guest'

function Wait-For($seconds, [scriptblock]$Query) {
    $deadline = [datetime]::UtcNow.AddSeconds($seconds)
    do {
        $value = & $Query
        if ($value) { return $value }
        Start-Sleep -Milliseconds 200
    } while ([datetime]::UtcNow -lt $deadline)
}

function Find-EdgeControl([string]$Name) {
    foreach ($browser in (Get-Process msedge -ErrorAction SilentlyContinue | Where-Object MainWindowHandle -ne 0)) {
        $window = [Windows.Automation.AutomationElement]::FromHandle($browser.MainWindowHandle)
        $byName = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $Name)
        $control = $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $byName)
        if ($control) { return $control }
    }
}

function Invoke-EdgeControl([string]$Name) {
    $control = Wait-For 10 { Find-EdgeControl $Name }
    if (!$control) { throw "Browser control was unavailable. $Name" }
    $action = $null
    if ($control.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern, [ref]$action)) {
        $action.Invoke()
        return
    }
    if ($control.TryGetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern, [ref]$action)) {
        $action.Expand()
        return
    }
    throw "Browser control has no activation pattern. $Name"
}

function Find-DesktopControl($Process, [string]$Name) {
    $Process.Refresh()
    if ($Process.HasExited -or $Process.MainWindowHandle -eq 0) { return }
    Find-WindowControl $Process.MainWindowHandle $Name
}

function Find-WindowControl([IntPtr]$Handle, [string]$Name) {
    $window = [Windows.Automation.AutomationElement]::FromHandle($Handle)
    $byName = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $Name)
    $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $byName)
}

function Invoke-NativeButton($Control) {
    if (!$Control -or !$Control.Current.IsEnabled) { throw 'The native button was unavailable.' }
    $buttonHandle = [IntPtr] $Control.Current.NativeWindowHandle
    if ($buttonHandle -eq [IntPtr]::Zero -or ![TeleVaultGuestWindow]::PostMessageW($buttonHandle, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)) {
        throw 'Could not send BM_CLICK to the native button.'
    }
}

function Invoke-OfflineCommand([string[]]$Arguments, [string]$DialogTitle, [int]$ExitCode) {
    $command = Start-Process -FilePath $exe -ArgumentList $Arguments -PassThru
    $button = Wait-For 15 {
        $command.Refresh()
        if ($command.MainWindowTitle -ceq $DialogTitle) { Find-DesktopControl $command 'OK' }
    }
    Invoke-NativeButton $button
    if (!$command.WaitForExit(5000) -or $command.ExitCode -ne $ExitCode) { throw 'The offline command returned an unexpected exit status.' }
}

try {
    if ($env:USERNAME -cne 'WDAGUtilityAccount') { throw 'Run this check only in the disposable Windows Sandbox guest.' }
    $system = Get-CimInstance -ClassName Win32_OperatingSystem
    $report.windows = $system.Caption
    $report.osBuild = $system.BuildNumber
    $report.architecture = $system.OSArchitecture
    $report.cpu = (Get-CimInstance -ClassName Win32_Processor | Select-Object -First 1).Name
    $report.filesystem = (Get-CimInstance -ClassName Win32_LogicalDisk -Filter "DeviceID='C:'").FileSystem
    $report.developerToolsAbsent = !(Get-Command node.exe,cargo.exe,rustc.exe,sqlite3.exe,cl.exe -ErrorAction SilentlyContinue)
    $choicePath = 'HKCU:\Software\Microsoft\Windows\Shell\Associations\UrlAssociations\http\UserChoice'
    $report.defaultEdge = (Get-ItemProperty -LiteralPath $choicePath -Name ProgId).ProgId -ceq 'MSEdgeHTM'
    if (!$report.defaultEdge -or !$report.developerToolsAbsent -or $report.filesystem -cne 'NTFS') {
        throw 'The clean guest does not match the qualification configuration.'
    }

    $phase = 'checking and extracting the packaged files'
    $zip = 'C:\TeleVaultTestInput\TeleVault.zip'
    $expected = [IO.File]::ReadAllText('C:\TeleVaultTestInput\digest.txt')
    $report.packageSha256 = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($report.packageSha256 -cne $expected) { throw 'The package digest changed in the guest.' }
    $install = Join-Path $env:LOCALAPPDATA 'TeleVault Candidate'
    Expand-Archive -LiteralPath $zip -DestinationPath $install
    $folder = Join-Path $install 'TeleVault'
    $manifest = Get-Content -Raw -LiteralPath (Join-Path $folder 'manifest.json') | ConvertFrom-Json
    $exe = Join-Path $folder 'TeleVault.exe'
    $report.sourceRevision = $manifest.revision
    $report.executableSha256 = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($report.executableSha256 -cne $manifest.executable.sha256) { throw 'The executable differs from the package manifest.' }

    $fixture = 'C:\TeleVaultTestInput\reader-fixture.exe'
    $hasWalkthrough = Test-Path -LiteralPath $fixture -PathType Leaf
    if ($hasWalkthrough) {
        $phase = 'seeding the synthetic archive in the disposable profile'
        $report.fixtureSha256 = (Get-FileHash -LiteralPath $fixture -Algorithm SHA256).Hash.ToLowerInvariant()
        $env:TV_WALKTHROUGH_PROFILE = Join-Path $env:LOCALAPPDATA 'TeleVault'
        try {
            $seed = Start-Process -FilePath $fixture -WindowStyle Hidden -Wait -PassThru -ArgumentList @(
                '--exact', 'windows::tests::seed_reader_walkthrough', '--ignored'
            )
            $report.fixtureExitCode = $seed.ExitCode
            if ($seed.ExitCode -ne 0) { throw 'The synthetic archive could not be seeded.' }
        } finally {
            Remove-Item Env:\TV_WALKTHROUGH_PROFILE
        }
    }

    $phase = 'opening the default browser from the executable'
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class TeleVaultGuestWindow {
    [StructLayout(LayoutKind.Sequential)]
    struct IconIdentifier {
        public uint size;
        public IntPtr window;
        public uint id;
        public Guid guid;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int left, top, right, bottom; }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool PostMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr window);

    [DllImport("shell32.dll")]
    static extern int Shell_NotifyIconGetRect(ref IconIdentifier icon, out Rect rect);

    public static bool HasTrayIcon(IntPtr window) {
        IconIdentifier icon = new IconIdentifier();
        icon.size = (uint)Marshal.SizeOf(typeof(IconIdentifier));
        icon.window = window;
        icon.id = 1;
        Rect rect;
        return Shell_NotifyIconGetRect(ref icon, out rect) == 0;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindow(string className, string title);

    [DllImport("user32.dll")]
    public static extern IntPtr GetWindow(IntPtr window, uint command);
}
'@
    $launches = @(
        Start-Process -FilePath $exe -PassThru
        Start-Process -FilePath $exe -PassThru
    )
    $report.concurrentLaunch = [bool](Wait-For 12 {
        foreach ($launch in $launches) { $launch.Refresh() }
        $exited = @($launches | Where-Object HasExited)
        $exited.Count -eq 1 -and $exited[0].ExitCode -eq 0
    })
    if (!$report.concurrentLaunch) { throw 'Concurrent launches did not converge on one owner.' }
    $first = $launches | Where-Object { !$_.HasExited }
    $report.controlWindow = [bool](Wait-For 15 { Find-DesktopControl $first 'Started' })
    if (!$report.controlWindow) { throw 'The native window did not show Started.' }
    $windowHandle = $first.MainWindowHandle
    $window = [Windows.Automation.AutomationElement]::FromHandle($windowHandle)
    $windowPattern = $window.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern)
    $report.maximizeDisabled = !$windowPattern.Current.CanMaximize
    if (!$report.maximizeDisabled) { throw 'The control window can be maximized.' }
    $report.firstLaunch = [bool](Wait-For 25 { Find-EdgeControl 'Lock tab' })
    if (!$report.firstLaunch) { throw 'The default browser did not open the authorized archive.' }
    $edge = Get-Process msedge | Where-Object MainWindowHandle -ne 0 | Select-Object -First 1
    $report.edgeVersion = (Get-Item -LiteralPath $edge.Path).VersionInfo.ProductVersion
    $report.edgeProfile = 'Default'
    $report.profileCreated = Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA 'Microsoft/Edge/User Data/Default/Preferences') -PathType Leaf
    $report.archiveCreated = Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA 'TeleVault/archive/archive.sqlite3') -PathType Leaf
    if (!$report.profileCreated -or !$report.archiveCreated) { throw 'Expected fresh browser profile and archive files were not created.' }

    if ($hasWalkthrough) {
        $phase = 'walking the packaged account-scoped reader'
        . 'C:\TeleVaultTestInput\guest-reader.ps1'
        $report.reader = [ordered]@{}
        Invoke-PackagedReaderWalkthrough $report.reader
    }

    $phase = 'reading SQLite settings from the installed executable'
    Invoke-EdgeControl 'Settings'
    Invoke-EdgeControl 'SQLite runtime'
    $engine = $manifest.sqlite.version
    $actual = [ordered]@{
        versionMatches = [bool](Wait-For 8 { Find-EdgeControl "SQLite $engine" })
        journalWal = [bool](Find-EdgeControl 'Journal mode WAL')
        synchronousFull = [bool](Find-EdgeControl 'Synchronous FULL')
        foreignKeys = [bool](Find-EdgeControl 'Foreign keys enabled')
        fts5 = [bool](Find-EdgeControl 'FTS5 available')
    }
    $report.sqlite = $actual
    if ($actual.Values -contains $false) { throw 'The installed SQLite readbacks did not match the package contract.' }
    $report.sqlite.version = $engine
    $options = Find-EdgeControl 'SQLite compile options'
    if (!$options) { throw 'The installed SQLite compile options were unavailable.' }
    $report.sqlite.compileOptions = @(
        $options.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition) |
            ForEach-Object { $_.Current.Name } |
            Where-Object { $_ -cmatch '^[A-Z][A-Z0-9_]*(?:=.*)?$' } | Sort-Object -Unique
    )
    if ('ENABLE_FTS5' -cnotin $report.sqlite.compileOptions) { throw 'The installed SQLite did not report its FTS5 build option.' }

    $phase = 'hiding with Close while the reader remains active'
    $report.trayIconRegistered = [bool](Wait-For 8 { [TeleVaultGuestWindow]::HasTrayIcon($windowHandle) })
    if (!$report.trayIconRegistered -or ![TeleVaultGuestWindow]::PostMessageW($windowHandle, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)) {
        throw 'The tray icon or Close command was unavailable.'
    }
    $report.closeHides = [bool](Wait-For 8 { ![TeleVaultGuestWindow]::IsWindowVisible($windowHandle) })
    $report.readerAliveWhileHidden = [bool](Find-EdgeControl 'Lock tab')
    if (!$report.closeHides -or !$report.readerAliveWhileHidden -or $first.HasExited) { throw 'Close did not hide the active owner.' }

    $phase = 'locking the reader and launching the hidden executable again'
    Invoke-EdgeControl 'Lock tab'
    $report.locked = [bool](Wait-For 8 { Find-EdgeControl 'Archive locked' })
    $second = Start-Process -FilePath $exe -PassThru
    $report.relaunch = [bool](Wait-For 15 { Find-EdgeControl 'Lock tab' })
    $report.sameBackend = [bool](Wait-For 8 { $second.Refresh(); $first.Refresh(); $second.HasExited -and $second.ExitCode -eq 0 -and !$first.HasExited -and $first.MainWindowHandle -eq $windowHandle })
    if (!$report.locked -or !$report.relaunch -or !$report.sameBackend) { throw 'The reader did not lock and relaunch through one backend.' }

    $phase = 'hiding with Minimize and restoring from the tray callback'
    foreach ($cycle in 1..2) {
        if (![TeleVaultGuestWindow]::PostMessageW($windowHandle, 0x0112, [IntPtr]0xF020, [IntPtr]::Zero) -or
            !(Wait-For 8 { ![TeleVaultGuestWindow]::IsWindowVisible($windowHandle) })) {
            throw 'Minimize did not hide the native window.'
        }
        if (![TeleVaultGuestWindow]::HasTrayIcon($windowHandle)) { throw 'The hidden owner lost its tray registration.' }
        # NOTIFYICON_VERSION_4 packs the icon ID and NIN_SELECT into lParam.
        if (![TeleVaultGuestWindow]::PostMessageW($windowHandle, 0x8004, [IntPtr]::Zero, [IntPtr]0x10400) -or
            !(Wait-For 8 { [TeleVaultGuestWindow]::IsWindowVisible($windowHandle) })) {
            throw 'Tray activation did not restore the same native window.'
        }
    }
    $report.minimizeHides = $true
    $report.trayCallbackRestores = $true
    if ($hasWalkthrough) {
        $phase = 'recovering the packaged reader after backend restart'
        Invoke-EdgeControl 'Lock tab'
        $report.reader.lockedBeforeRestart = [bool](Wait-For 8 { Find-EdgeControl 'Archive locked' })
        if (!$report.reader.lockedBeforeRestart -or (Find-EdgeControl 'Search this chat')) {
            throw 'The previous tab did not drop the retained conversation.'
        }
        Stop-Process -Id $first.Id -Force
        if (!$first.WaitForExit(5000)) { throw 'The first backend did not stop.' }
        $watch = [Diagnostics.Stopwatch]::StartNew()
        $recovered = Start-Process -FilePath $exe -PassThru
        $report.reader.restartRestoredRetainedChat = [bool](Wait-For 18 {
            !$recovered.HasExited -and (Find-EdgeControl 'Search this chat') -and (Find-EdgeControl 'Pebble from Cedar')
        })
        $report.reader.restartToRetainedChatMs = $watch.ElapsedMilliseconds
        if (!$report.reader.restartRestoredRetainedChat) { throw 'The restarted executable did not open the retained chat.' }
        $first = $recovered
    }

    $phase = 'reopening the browser from the native window'
    if (!(Wait-For 8 {
        $browserWindows = @(Get-Process msedge -ErrorAction SilentlyContinue | Where-Object MainWindowHandle -ne 0)
        if (!$browserWindows.Count) { return $true }
        foreach ($browser in $browserWindows) { [void] $browser.CloseMainWindow() }
    })) {
        throw 'The disposable browser window did not close.'
    }
    $openBrowser = Wait-For 8 { Find-DesktopControl $first 'Open browser' }
    Invoke-NativeButton $openBrowser
    $report.openBrowser = [bool](Wait-For 15 { Find-EdgeControl 'Lock tab' })
    if (!$report.openBrowser -or $first.HasExited) { throw 'The native action did not reopen the authorized reader.' }

    $phase = 'cancelling whole-service Stop'
    $first.Refresh()
    $serviceWindow = $first.MainWindowHandle
    $listeners = @(Get-NetTCPConnection -OwningProcess $first.Id -State Listen -ErrorAction SilentlyContinue | Where-Object LocalAddress -in '127.0.0.1', '::1')
    if ($listeners.Count -ne 2) { throw 'Expected both loopback listeners on the running service.' }
    function Open-StopConfirmation($ControlName) {
        Invoke-NativeButton (Wait-For 8 { Find-DesktopControl $first 'Stop' })
        $dialog = Wait-For 8 {
            $handle = [TeleVaultGuestWindow]::FindWindow('#32770', 'Stop the TeleVault service?')
            if ($handle -ne [IntPtr]::Zero -and [TeleVaultGuestWindow]::GetWindow($handle, 4) -eq $serviceWindow) { $handle }
        }
        if (!$dialog) { throw 'The owned Stop confirmation did not appear.' }
        Invoke-NativeButton (Find-WindowControl $dialog $ControlName)
    }
    Open-StopConfirmation 'Cancel'
    $report.cancelLeavesServiceOnline = [bool](Wait-For 8 {
        $stop = Find-DesktopControl $first 'Stop'
        $stop -and $stop.Current.IsEnabled -and (Find-EdgeControl 'Lock tab')
    })
    if (!$report.cancelLeavesServiceOnline) { throw 'Cancelling Stop changed the active service.' }

    $phase = 'confirming whole-service Stop'
    Open-StopConfirmation 'OK'
    $report.stopReleasesListeners = [bool](Wait-For 12 {
        $start = Find-DesktopControl $first 'Start'
        $browserButton = Find-DesktopControl $first 'Open browser'
        $start -and $start.Current.IsEnabled -and $browserButton -and !$browserButton.Current.IsEnabled -and
            !(Get-NetTCPConnection -OwningProcess $first.Id -State Listen -ErrorAction SilentlyContinue)
    })
    if (!$report.stopReleasesListeners) { throw 'The stopped state left browser access or loopback listeners available.' }
    $stoppedRelaunch = Start-Process -FilePath $exe -PassThru
    $report.stoppedRelaunchRetainsWindow = $stoppedRelaunch.WaitForExit(7000) -and $stoppedRelaunch.ExitCode -eq 0 -and
        !$first.HasExited -and $first.MainWindowHandle -eq $serviceWindow -and
        !(Get-NetTCPConnection -OwningProcess $first.Id -State Listen -ErrorAction SilentlyContinue)
    if (!$report.stoppedRelaunchRetainsWindow) { throw 'Relaunch did not retain the stopped owner.' }

    $phase = 'starting the stopped service explicitly'
    Invoke-NativeButton (Find-DesktopControl $first 'Start')
    $report.restartReady = [bool](Wait-For 12 { Find-DesktopControl $first 'Started' })
    if (!$report.restartReady) { throw 'The service did not start again in the resident window.' }
    if (!(Wait-For 8 {
        $browserWindows = @(Get-Process msedge -ErrorAction SilentlyContinue | Where-Object MainWindowHandle -ne 0)
        if (!$browserWindows.Count) { return $true }
        foreach ($browser in $browserWindows) { [void] $browser.CloseMainWindow() }
    })) { throw 'The old reader window did not close.' }
    Invoke-NativeButton (Find-DesktopControl $first 'Open browser')
    $report.readerAfterStart = [bool](Wait-For 15 { Find-EdgeControl 'Lock tab' })
    if (!$report.readerAfterStart) { throw 'The restarted service did not open a freshly authorized reader.' }

    $phase = 'reporting a failed startup in the native window'
    Stop-Process -Id $first.Id -Force
    if (!$first.WaitForExit(5000)) { throw 'The disposable owner did not exit.' }
    $failed = Start-Process -FilePath $exe -ArgumentList '--archive-folder', 'C:\AnotherArchive' -PassThru
    $report.startupError = [bool](Wait-For 10 {
        $start = Find-DesktopControl $failed 'Start'
        $status = Find-DesktopControl $failed "Choose a new local archive only before the first launch. Use the offline recovery procedure for an existing archive.`nSelect Start to try again."
        $button = Find-DesktopControl $failed 'Open browser'
        $start -and $start.Current.IsEnabled -and $status -and $button -and !$button.Current.IsEnabled
    })
    if (!$report.startupError) { throw 'The native window did not report the startup error.' }

    $phase = 'checking that archive recovery remains a separate command'
    $copy = Join-Path $env:LOCALAPPDATA 'TeleVaultOfflineCopy'
    $move = Join-Path $env:LOCALAPPDATA 'TeleVaultOfflineMove'
    $restore = Join-Path $env:LOCALAPPDATA 'TeleVaultOfflineRestore'
    $copyArguments = @('--copy-archive', ('"{0}"' -f $copy))
    Invoke-OfflineCommand $copyArguments 'TeleVault could not start' 1
    Stop-Process -Id $failed.Id -Force
    if (!$failed.WaitForExit(5000)) { throw 'The failed startup owner did not exit.' }
    Invoke-OfflineCommand $copyArguments 'TeleVault archive recovery' 0
    Invoke-OfflineCommand @('--move-archive', ('"{0}"' -f $move)) 'TeleVault archive recovery' 0
    Invoke-OfflineCommand @('--restore-archive', ('"{0}"' -f $copy), ('"{0}"' -f $restore)) 'TeleVault archive recovery' 0
    foreach ($archive in @($copy, $move, $restore)) {
        if (!(Test-Path -LiteralPath (Join-Path $archive 'archive.sqlite3') -PathType Leaf)) { throw 'An offline command did not produce its archive.' }
    }
    $report.offlineRecoveryCommands = $true
    $report.passed = $true
} catch {
    $report.failurePhase = $phase
    $report.failureType = $_.Exception.GetType().Name
    $report.failureLine = $_.InvocationInfo.ScriptLineNumber
} finally {
    $report | ConvertTo-Json -Depth 7 | Set-Content -LiteralPath $reportPath -Encoding UTF8
}
