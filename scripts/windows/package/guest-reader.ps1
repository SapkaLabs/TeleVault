function Invoke-PackagedReaderWalkthrough([System.Collections.IDictionary]$Result) {
    $shell = New-Object -ComObject WScript.Shell
    function Find-ReaderControl([string]$Label, [Windows.Automation.ControlType]$Type) {
        $name = [Windows.Automation.PropertyCondition]::new(
            [Windows.Automation.AutomationElement]::NameProperty, $Label
        )
        $role = [Windows.Automation.PropertyCondition]::new(
            [Windows.Automation.AutomationElement]::ControlTypeProperty, $Type
        )
        $selector = [Windows.Automation.AndCondition]::new($name, $role)
        foreach ($browser in (Get-Process msedge -ErrorAction SilentlyContinue | Where-Object MainWindowHandle -ne 0)) {
            $window = [Windows.Automation.AutomationElement]::FromHandle($browser.MainWindowHandle)
            $control = $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $selector)
            if ($control) { return $control }
        }
    }

    function Open-DemoGroup([string]$Account, [string]$SelectionKey) {
        $Result.stage = "selecting $Account"
        $picker = Wait-For 8 { Find-ReaderControl 'Archive account' ([Windows.Automation.ControlType]::ComboBox) }
        if (!$picker) { throw 'The account selector was unavailable.' }
        $picker.SetFocus()
        $shell.SendKeys($SelectionKey)
        $Result.stage = "finding $Account's chat"
        $chat = Wait-For 8 {
            $role = [Windows.Automation.PropertyCondition]::new(
                [Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Button
            )
            foreach ($browser in (Get-Process msedge -ErrorAction SilentlyContinue | Where-Object MainWindowHandle -ne 0)) {
                $window = [Windows.Automation.AutomationElement]::FromHandle($browser.MainWindowHandle)
                $window.FindAll([Windows.Automation.TreeScope]::Descendants, $role) |
                    Where-Object { $_.Current.Name -like "Demo Group*$Account*" } | Select-Object -First 1
            }
        }
        if (!$chat) { throw 'The account-scoped chat was unavailable.' }
        $Result.stage = "opening $Account's chat"
        $chat.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        return [bool](Wait-For 8 { Find-EdgeControl 'Search this chat' })
    }

    $Result.pineConversation = Open-DemoGroup 'Pine' '{END}'
    $Result.pineDeletionMarker = [bool](Wait-For 8 { Find-EdgeControl 'Deleted in Telegram' })
    $Result.collapsedRetainedText = !(Find-EdgeControl 'abc')
    $Result.pineIsolated = !(Find-EdgeControl 'Pebble from Cedar') -and !(Find-EdgeControl 'Pebble from Foreign')
    $history = Wait-For 8 { Find-EdgeControl 'View captured history' }
    if (!$history) { throw 'Captured history was unavailable.' }
    $Result.stage = 'opening captured history by keyboard'
    $history.SetFocus()
    $shell.SendKeys('{ENTER}')
    $Result.historyOpened = [bool](Wait-For 8 { Find-EdgeControl 'Captured history' })
    $Result.historyRetainedEdit = [bool](Wait-For 8 { Find-EdgeControl 'abc123' })
    $Result.unknownSourceTimeVisible = [bool](Find-EdgeControl 'Unknown time')
    Invoke-EdgeControl 'Back to conversation'
    $Result.historyFocusReturned = [bool](Wait-For 8 {
        [Windows.Automation.AutomationElement]::FocusedElement.Current.Name -ceq 'View captured history'
    })
    $Result.cedarConversation = Open-DemoGroup 'Cedar' '{HOME}'
    $Result.cedarOwnMessage = [bool](Wait-For 8 { Find-EdgeControl 'Pebble from Cedar' })
    $Result.cedarIsolated = !(Find-EdgeControl 'Pebble from Pine') -and !(Find-EdgeControl 'Pebble from Foreign') -and
        !(Find-EdgeControl 'Deleted in Telegram')
    $Result.stage = 'checking account-scoped search'
    Invoke-EdgeControl 'Search archive'
    $search = Wait-For 8 { Find-ReaderControl 'Search words' ([Windows.Automation.ControlType]::Edit) }
    if (!$search) { throw 'The archive search field was unavailable.' }
    $search.SetFocus()
    $shell.SendKeys('abc{ENTER}')
    $Result.cedarSearchExcludesPine = [bool](Wait-For 8 { Find-EdgeControl 'No matching messages.' })
    $search.SetFocus()
    $shell.SendKeys('^a{BACKSPACE}pebble')
    $valuePattern = [Windows.Automation.ValuePattern]::Pattern
    $Result.cedarEnteredOwnSearch = [bool](Wait-For 8 {
        $search.GetCurrentPattern($valuePattern).Current.Value -ceq 'pebble'
    })
    Invoke-EdgeControl 'Search'
    $hit = Wait-For 8 {
        $role = [Windows.Automation.PropertyCondition]::new(
            [Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Button
        )
        foreach ($browser in (Get-Process msedge -ErrorAction SilentlyContinue | Where-Object MainWindowHandle -ne 0)) {
            $window = [Windows.Automation.AutomationElement]::FromHandle($browser.MainWindowHandle)
            $window.FindAll([Windows.Automation.TreeScope]::Descendants, $role) |
                Where-Object { $_.Current.Name -match '^Demo Group(?!.*Selected).*Pebble.*Cedar' } | Select-Object -First 1
        }
    }
    $Result.cedarSearchFindsOwnContent = [bool]$hit
    if ($hit) {
        $hit.SetFocus()
        $shell.SendKeys('{ENTER}')
        $Result.cedarSearchOpensResult = [bool](Wait-For 8 { Find-EdgeControl 'Back to search results' })
        if ($Result.cedarSearchOpensResult) { Invoke-EdgeControl 'Back to search results' }
    }
    Invoke-EdgeControl 'Back to archive'

    $Result.stage = 'checking final assertions'
    if ($Result.Values -contains $false) { throw 'The packaged reader did not satisfy its walkthrough assertions.' }
    $Result.Remove('stage')
}
