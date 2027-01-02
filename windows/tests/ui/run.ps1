param(
    [Parameter(Mandatory)] [string] $App,
    [Parameter(Mandatory)] [string] $Out,
    [string] $WinApp,
    # Keep the app's windows on a display other than the primary one, so a run doesn't cover the screen in use.
    # The run still takes the keyboard focus and the mouse pointer while it clicks, drags, and types.
    [switch] $OffPrimary,
    # Where the app's main window opens, as "x,y,width,height" in pixels of the whole desktop (APP_WINDOW):
    # it is there from the start and not activated, where -OffPrimary moves it after it has shown.
    [string] $Window,
    # One theme alone, to repeat part of a run.
    [ValidateSet('light', 'dark')] [string[]] $Themes = @('light', 'dark'),
    # The step to start at, to carry on a run that was stopped. The app opens on the project then;
    # what the steps before it would have made isn't there.
    [string] $From
)
$ErrorActionPreference = 'Stop'
# Kept under a name of its own: PowerShell names ignore case, and a function's $window is found in place of -Window.
$windowPlace = $Window
# winapp and tavlane print UTF-8; Windows PowerShell would read it as the system's code page.
[Console]::OutputEncoding = [Text.Encoding]::UTF8
New-Item -ItemType Directory -Force -Path $Out | Out-Null
$winappCli = if ($WinApp) {
    (Resolve-Path -LiteralPath $WinApp -ErrorAction Stop).Path
} else {
    (Get-Command winapp -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
}
$exe = Join-Path $App 'Tavlane.exe'
$command = Join-Path $App 'bin/tavlane.exe'
foreach ($file in $exe, $command) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing published file: $file" }
}
$script:failures = @()
$script:shot = 0

Add-Type -Namespace TavlaneTests -Name Window -MemberDefinition @'
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern bool ShowWindowAsync(System.IntPtr window, int command);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, System.UIntPtr dwExtraInfo);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern bool SetWindowPos(System.IntPtr window, System.IntPtr after, int x, int y, int width, int height, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    public static extern System.IntPtr FindWindow(string className, string title);
'@
$script:otherDisplay = if ($OffPrimary) {
    Add-Type -AssemblyName System.Windows.Forms
    [Windows.Forms.Screen]::AllScreens | Where-Object { -not $_.Primary } | Select-Object -First 1
}

function Move-OffPrimary([IntPtr] $window, [int] $width = 1100, [int] $height = 720) {
    if (-not $script:otherDisplay -or $window -eq [IntPtr]::Zero) { return }
    $area = $script:otherDisplay.WorkingArea
    # 0x14: keep the z-order and don't activate.
    [TavlaneTests.Window]::SetWindowPos($window, [IntPtr]::Zero, $area.X + 20, $area.Y + 20,
        [Math]::Min($width, $area.Width - 40), [Math]::Min($height, $area.Height - 40), 0x14) | Out-Null
}

function Invoke-WinApp {
    $ErrorActionPreference = 'Continue'
    $output = & $winappCli @args 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) { throw "winapp $($args -join ' ') failed:`n$output" }
    return $output
}

function Ui([string] $verb) {
    try {
        Invoke-WinApp ui $verb @args --app $script:appId
    } catch {
        # A submenu is a window of its own, and winapp looks in one window only: the others in turn.
        if ($verb -notin 'invoke', 'click' -or "$_" -notmatch 'from \d+ windows') { throw }
        $first = $_
        $windows = Invoke-WinApp ui list-windows --app $script:appId --json | ConvertFrom-Json
        foreach ($window in $windows) {
            try { return Invoke-WinApp ui $verb @args --window $window.hwnd } catch { }
        }
        throw $first
    }
}
function Wait([string] $selector, [int] $timeout = 10000) { Ui wait-for $selector --timeout $timeout | Out-Null }
function Gone([string] $selector, [int] $timeout = 10000) { Ui wait-for $selector --gone --timeout $timeout | Out-Null }
function Click([string] $selector) { Ui click $selector | Out-Null }
function Invoke-Ui([string] $selector) { Ui invoke $selector @args | Out-Null }
# OB-48: projects are rows of the switcher under the project's name, not icons at the bottom.
function Show-Project([string] $key) {
    Invoke-Ui 'sidebar-project-switch'
    Wait "spacebar-project-$key"
    Invoke-Ui "spacebar-project-$key"
    Gone 'project-list'
}
# OB-48: the menu bar is the app menu. Its submenus are File, Edit, View, Go, Project, Task (with a task open); the app's own
# commands (Settings, Keyboard shortcuts, Check for updates) stand under them, so $menu is '' there.
function Open-AppMenu([string] $menu = '') {
    Invoke-Ui 'app-menu'
    if ($menu) {
        Wait "menu-$menu"
        # The menu is still coming in: a click on a moving line opens nothing.
        Start-Sleep -Milliseconds 400
        Ui click "menu-$menu" | Out-Null
        Start-Sleep -Milliseconds 400
    }
}
# get-property prints the element's own line too, and a new one each time: this is the Name alone.
function NameOf([string] $selector) {
    $out = (Ui get-property $selector --property Name) -join "`n"
    if ($out -match 'Name:[ \t]*(.*)') { $Matches[1].Trim() } else { '' }
}
function Keys([string] $keys) {
    if ($keys.StartsWith('ctrl+') -and $keys -ne 'ctrl+enter') {
        # The sidebar is built again when another process writes (the step before often does), and a
        # target found a moment earlier is then gone: once more after it has settled.
        try {
            Ui send-keys $keys --target 'spacebar-settings' --via send-input | Out-Null
        } catch {
            Start-Sleep -Milliseconds 1500
            # Another program's window may have come to the front.
            Ui focus | Out-Null
            Ui send-keys $keys --target 'spacebar-settings' --via send-input | Out-Null
        }
    } else {
        try {
            Ui send-keys $keys --via send-input | Out-Null
        } catch {
            if ("$_" -notmatch 'not in the foreground') { throw }
            Ui focus | Out-Null
            Ui send-keys $keys --via send-input | Out-Null
        }
    }
    Start-Sleep -Milliseconds 400
}
function Set-UiValue([string] $selector, [string] $text) {
    Ui focus $selector | Out-Null
    Ui set-value $selector $text | Out-Null
}
function ShiftClick([string] $selector, [switch] $RightShift, [switch] $HoverFirst) {
    $vk = if ($RightShift) { [byte]0xA1 } else { [byte]0xA0 }
    $scan = if ($RightShift) { [byte]0x36 } else { [byte]0x2A }
    $flags = if ($RightShift) { [uint32]1 } else { [uint32]0 }
    Ui focus | Out-Null
    if ($HoverFirst) { Ui hover $selector | Out-Null; Start-Sleep -Milliseconds 120 }
    [TavlaneTests.Window]::keybd_event($vk, $scan, $flags, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 120
    try {
        Click $selector
    } finally {
        [TavlaneTests.Window]::keybd_event($vk, $scan, ($flags -bor 2), [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 120
    }
}

function Shot([string] $name, [switch] $Screen) {
    $script:shot++
    $file = Join-Path $Out ('{0}-{1:d2}-{2}.png' -f $script:theme, $script:shot, $name)
    Start-Sleep -Milliseconds 700
    if ($Screen -and $script:window) {
        Ui screenshot --window $script:window --capture-screen --output $file | Out-Null
    } else {
        Ui screenshot --output $file | Out-Null
    }
}

function Agent {
    $output = & $command --store $script:store @args 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) { throw "tavlane $($args -join ' ') failed:`n$output" }
    return ($output | ConvertFrom-Json) | ForEach-Object { $_ }
}

function Step([string] $name, [scriptblock] $body) {
    if ($script:skipping) { if ($name -ne $From) { return }; $script:skipping = $false }
    try {
        & $body
        Write-Host "PASS $script:theme $name"
    } catch {
        Write-Host "FAIL $script:theme $name`n$($_.Exception.Message)`n$($_.ScriptStackTrace)"
        $script:failures += "$script:theme $name"
        $log = Join-Path (Split-Path $script:store) 'app.log'
        if (Test-Path $log) { Write-Host "--- app.log ---"; Get-Content $log -Tail 30 | Write-Host }
        try { Ui screenshot --output (Join-Path $Out ("{0}-fail-{1}.png" -f $script:theme, ($name -replace '\W', '-'))) | Out-Null } catch { }
        try { Keys 'esc'; Keys 'esc' } catch { }
    }
}

foreach ($theme in $Themes) {
    # Not the command in bin\: an agent keeps it running as its MCP server.
    if (Get-Process Tavlane -ErrorAction SilentlyContinue | Where-Object { $_.Path -notlike '*\bin\tavlane.exe' }) {
        throw 'Close the running Tavlane app before starting UI tests.'
    }
    $script:theme = $theme
    $script:shot = 0
    $script:skipping = [bool]$From
    $folder = Join-Path $env:TEMP "tavlane-ui-$theme-$([Guid]::NewGuid().ToString('N'))"
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    $script:store = Join-Path $folder 'Tavlane.sqlite'
    $env:APP_STORE = $script:store
    $env:APP_SEED = '1'
    # The Modules and Labels sections are off by default since OB-48, the sidebar's card since TAV-109, and Done lanes start as a strip
    # since OB-49; the steps below were written for both shown.
    $env:APP_SET = "appearance=$theme,launchPage=home,sidebarShowsPlanning=true,doneDisplay=expanded,showCreatedBy=true,sidebarShowsUpNext=true"
    if ($From) { $env:APP_SET = $env:APP_SET -replace 'launchPage=home', 'launchPage=lastProject' }
    if ($windowPlace) { $env:APP_WINDOW = $windowPlace }
    $env:APP_PICK_FILE = Join-Path $folder 'export.json'
    # What the update check reads in a test run, in place of GitHub's newest release.
    $env:APP_UPDATE_FEED = Join-Path $folder 'release.json'
    $process = Start-Process -FilePath $exe -PassThru
    $script:appId = "$($process.Id)"
    $script:window = $null
    if ($script:otherDisplay) {
        for ($try = 0; $try -lt 150 -and $process.MainWindowHandle -eq [IntPtr]::Zero; $try++) {
            Start-Sleep -Milliseconds 200
            $process.Refresh()
        }
        Move-OffPrimary $process.MainWindowHandle
    }

    try {
        Wait 'home-greeting' 30000
        Wait 'home-today'
        Wait 'home-task-WEB-4'
        $process.Refresh()
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) {
            $script:window = $process.MainWindowHandle.ToInt64().ToString()
            [TavlaneTests.Window]::ShowWindowAsync($process.MainWindowHandle, 3) | Out-Null
        }
        Shot 'home'
        Write-Host "PASS $theme launch shows Home"
    } catch {
        $log = Join-Path $folder 'app.log'
        if (Test-Path $log) { Get-Content $log -Tail 30 | Write-Host } else { Write-Host "No app.log in $folder" }
        # Why it didn't come up: whether it is still running, and what Windows recorded about it.
        $process.Refresh()
        Write-Host "Tavlane $($process.Id): $(if ($process.HasExited) { "exited with $($process.ExitCode)" } else { 'still running' })"
        Get-Process Tavlane, msedgewebview2 -ErrorAction SilentlyContinue | ForEach-Object { Write-Host "  running: $($_.ProcessName) $($_.Id) since $($_.StartTime.ToString('HH:mm:ss'))" }
        Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = (Get-Date).AddMinutes(-2) } -ErrorAction SilentlyContinue |
            Where-Object { $_.Message -match 'Tavlane' } | Select-Object -First 3 |
            ForEach-Object { Write-Host "  event $($_.Id) $($_.ProviderName): $($_.Message.Substring(0, [Math]::Min(1500, $_.Message.Length)))" }
        Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
        throw
    }

    Step 'home shows where every project stands' {
        foreach ($id in 'home-sentence', 'home-new-project', 'home-working', 'home-today', 'home-up-next', 'home-recent',
                'home-projects', 'home-project-WEB', 'home-project-READ', 'home-doing-WEB-7', 'home-task-WEB-4', 'home-task-WEB-7',
                'home-task-WEB-10', 'home-next-WEB-5') {
            Wait $id
        }
        # OB-64: one sentence in place of the five numbers.
        $says = (Ui get-property 'home-sentence' --property Name | Out-String)
        if ($says -notmatch '1 task is due today and 1 is late') { throw "Home says '$says'" }
        # The ring finishes a task from here, and Undo brings it back.
        Invoke-Ui 'home-finish-WEB-5'
        Wait 'task-moved-undo'
        Gone 'home-next-WEB-5'
        Invoke-Ui 'task-moved-undo'
        Wait 'home-next-WEB-5'
        # What an agent adds is on top of Since yesterday within a second, and gone again once it is deleted.
        $made = Agent add READ 'Home sees this at once'
        try {
            Wait "home-recent-$($made.id)"
        } finally {
            Agent delete $made.id --yes | Out-Null
        }
        Gone "home-recent-$($made.id)"
        Shot 'home-dashboard'
        # A row is a button: invoking it opens its item as its full page, in its project.
        Invoke-Ui 'home-task-WEB-4'
        Wait 'task-page'
        Ui wait-for 'task-page-id' --value 'WEB-4' --timeout 10000 | Out-Null
        Invoke-Ui 'task-back'
        Gone 'task-page'
        Keys 'ctrl+0'
        Wait 'home-greeting'
        # A project's card opens its Overview.
        Invoke-Ui 'home-project-READ'
        Wait 'overview-stats'
        Keys 'ctrl+0'
        Wait 'home-greeting'
    }

    Step 'project overview' {
        Show-Project 'WEB'
        Keys 'ctrl+1'
        Wait 'overview-stats'
        Shot 'overview'
        Wait 'overview-description'
        # A long brief is cut with Show all, not scrolled in itself; a short one has no button.
        Gone 'overview-description-more' 3000
        $before = Agent projects | ForEach-Object { $_ } | Where-Object key -eq 'WEB'
        $short = if ($before.notes) { $before.notes } else { 'A short description.' }
        $long = (1..40 | ForEach-Object { "Paragraph $_ of a long description, long enough to take a line of its own." }) -join "`n`n"
        Agent project-edit WEB --notes $long | Out-Null
        Wait 'overview-description-more'
        $more = Ui get-property 'overview-description-more' --property Name
        if ($more -notmatch 'Show all') { throw "expected Show all, got: $more" }
        Shot 'overview-description-long'
        Invoke-Ui 'overview-description-more'
        Start-Sleep -Milliseconds 500
        $more = Ui get-property 'overview-description-more' --property Name
        if ($more -notmatch 'Show less') { throw "expected Show less, got: $more" }
        Shot 'overview-description-whole'
        Invoke-Ui 'overview-description-more'
        Start-Sleep -Milliseconds 500
        $more = Ui get-property 'overview-description-more' --property Name
        if ($more -notmatch 'Show all') { throw "expected Show all again, got: $more" }
        # By the keyboard: the button takes the focus, and Return presses it, both ways.
        Ui focus 'overview-description-more' | Out-Null
        Ui send-keys 'enter' --target 'overview-description-more' --via send-input | Out-Null
        Start-Sleep -Milliseconds 500
        if ((NameOf 'overview-description-more') -notmatch 'Show less') { throw 'Return on Show all did not show the whole description' }
        Ui send-keys 'enter' --target 'overview-description-more' --via send-input | Out-Null
        Start-Sleep -Milliseconds 500
        if ((NameOf 'overview-description-more') -notmatch 'Show all') { throw 'Return on Show less did not fold the description' }
        Agent project-edit WEB --notes $short | Out-Null
        Gone 'overview-description-more'
        Ui focus 'overview-description-input' | Out-Null
        Ui send-keys 'ctrl+end' --target 'overview-description-input' --via send-input | Out-Null
        Ui send-keys ' OB18 description' --target 'overview-description-input' --verbatim --via send-input | Out-Null
        Ui wait-for 'overview-description-input' --value 'OB18 description' --contains --timeout 10000 | Out-Null
        Start-Sleep -Seconds 4
        $described = Agent projects | ForEach-Object { $_ } | Where-Object key -eq 'WEB'
        if ($described.notes -notmatch 'OB18 description') { throw 'The project description was not saved after a pause in typing' }
        Shot 'overview-description'
        # Cancel puts back what was there as editing began, though it was saved after the pause.
        Invoke-Ui 'overview-description-cancel'
        Gone 'overview-description-save'
        $described = Agent projects | ForEach-Object { $_ } | Where-Object key -eq 'WEB'
        if ($described.notes -match 'OB18 description') { throw 'Cancel did not put the brief back' }
        # The task opens in the panel on this page.
        Invoke-Ui 'overview-task-WEB-4'
        Wait 'task-panel'
        Wait 'overview-stats'
        Shot 'overview-task-panel'
        Invoke-Ui 'panel-close'
        Gone 'task-panel'
        # A part of the progress shows its lane's tasks.
        Invoke-Ui 'overview-part-Done'
        Wait 'display-menu'
        Keys 'ctrl+1'
        Wait 'overview-stats'
    }

    Step 'sidebar modules show their progress' {
        # The ring is a drawing; its numbers are the row's help text.
        $progress = Ui get-property 'sidebar-module-Launch' --property HelpText
        if ($progress -notmatch '2 Done . 1 In Progress . 2 not started') { throw "Launch shows: $progress" }
    }

    Step 'sidebar: header, New work item, and pages with their counts' {
        foreach ($id in 'sidebar-project-switch', 'sidebar-project-name', 'sidebar-project-icon', 'sidebar-search', 'sidebar-hide', 'sidebar-archive',
                'sidebar-new-item', 'sidebar-home', 'sidebar-tab-overview', 'sidebar-tab-workItems', 'sidebar-design', 'sidebar-tab-modules',
                'sidebar-section-modules', 'sidebar-section-labels', 'spacebar-settings', 'app-menu') {
            Wait $id
        }
        # The counts are the command's: open items, modules.
        $web = Agent projects | ForEach-Object { $_ } | Where-Object key -eq 'WEB'
        $says = NameOf 'sidebar-tab-workItems'
        if ($says -notmatch "Tasks, $(@(Agent tasks WEB).Count) open") { throw "Tasks says: $says" }
        $says = NameOf 'sidebar-tab-modules'
        if ($says -notmatch "Modules, $(@($web.modules).Count)$") { throw "Modules says: $says" }
        # The project's name opens the list of all projects.
        Invoke-Ui 'sidebar-project-switch'
        Wait 'project-list'
        foreach ($id in 'spacebar-project-WEB', 'spacebar-new-project', 'project-list-theme', 'project-list-settings') { Wait $id }
        Keys 'esc'
        Gone 'project-list'
        Invoke-Ui 'sidebar-search'
        Wait 'search-palette'
        Keys 'esc'
        Gone 'search-palette'
        # New work item opens the sheet; Cancel writes nothing.
        $before = @(Agent tasks WEB --all).Count
        Invoke-Ui 'sidebar-new-item'
        Wait 'task-sheet'
        Keys 'esc'
        Gone 'task-sheet'
        if (@(Agent tasks WEB --all).Count -ne $before) { throw 'closing the sheet wrote a work item' }
        # A section folds, stays folded, and unfolds.
        Invoke-Ui 'sidebar-section-modules'
        Gone 'sidebar-module-Launch'
        $says = Ui get-property 'sidebar-section-modules' --property Name
        if ($says -notmatch 'collapsed') { throw "the folded section says: $says" }
        Invoke-Ui 'sidebar-section-modules'
        Wait 'sidebar-module-Launch'
        Shot 'sidebar'
    }

    Step 'sidebar: the card at the bottom' {
        # OB-48 took the progress bar and the lane rows out of the sidebar: the Tasks page shows them.
        # An item an agent is working on takes the card (the seed has one); else it is what the command gives.
        $held = @(Agent tasks WEB --session working)
        $says = NameOf 'sidebar-up-next'
        if ($held.Count -gt 0) {
            Wait 'sidebar-up-next-agent'
            $expected = "Working now: $($held[0].id) $($held[0].title)"
        } else {
            $next = Agent next WEB
            $expected = "Up next: $($next.id) $($next.title)"
        }
        if ($says -notmatch [regex]::Escape($expected)) { throw "the card says '$says', expected $expected" }
        Shot 'sidebar-up-next'
    }

    Step 'the switcher lists the projects and switches' {
        Invoke-Ui 'sidebar-project-switch'
        foreach ($key in 'WEB', 'READ', 'HOME') { Wait "spacebar-project-$key" }
        Shot 'project-switcher' -Screen
        Invoke-Ui 'spacebar-project-READ'
        Gone 'project-list'
        Start-Sleep -Milliseconds 600
        $says = NameOf 'sidebar-project-switch'
        if ($says -notmatch 'Reading') { throw "The switcher says: $says" }
        Shot 'project-tabs'
        Show-Project 'WEB'
    }

    Step 'the app menu holds every command' {
        # The app writes this line at start: the ids in the app menu against the ids in Commands.cs.
        $line = Get-Content (Join-Path $folder 'app.log') | Where-Object { $_ -match ' MENU ' } | Select-Object -Last 1
        if ($line -notmatch 'all in the app menu') { throw "The app menu: $line" }
        $line = Get-Content (Join-Path $folder 'app.log') | Where-Object { $_ -match ' SETTINGS ' } | Select-Object -Last 1
        if ($line -notmatch 'all on the page') { throw "The Settings page: $line" }
        Open-AppMenu
        foreach ($id in 'menu-file', 'menu-edit', 'menu-view', 'menu-go', 'menu-project', 'command-search', 'command-settings', 'command-shortcuts', 'command-check-updates', 'command-exit') { Wait $id }
        Shot 'app-menu' -Screen
        Keys 'esc'
        Gone 'menu-file'
    }

    Step 'kanban board' {
        Keys 'ctrl+2'
        Wait 'board'
        Wait 'card-WEB-4'
        # OB-49: the page bar is the views as tabs, then Filter, Display, and Insights; the name and count are in the path and the sidebar.
        foreach ($id in 'view-switcher', 'view-kanban', 'view-list', 'view-spreadsheet', 'view-calendar', 'view-gantt', 'filters-button', 'display-menu', 'analytics-button') { Wait $id }
        $says = NameOf 'view-kanban'
        if ($says -notmatch 'Board') { throw "the first view is named: $says" }
        Shot 'board'
        # Any lane folds to a strip and unfolds from it.
        Invoke-Ui 'lane-collapse-To Do'
        Wait 'lane-collapsed-To Do'
        Gone 'card-WEB-4'
        Shot 'board-lane-folded'
        Click 'lane-collapsed-To Do'
        Wait 'card-WEB-4'
        # OB-49: a card has no chips and a lane no New task row under its cards; the plus opens the field.
        Wait 'lane-add-To Do'
    }

    Step 'task panel details and history' {
        Invoke-Ui 'card-WEB-7'
        Wait 'task-panel'
        Ui wait-for 'panel-id' --value 'WEB-7' --timeout 10000 | Out-Null
        Wait 'panel-title'
        Shot 'task-panel'
        # OB-50: History is one line under the task until it is opened; there are no tabs.
        Invoke-Ui 'panel-history-toggle'
        Wait 'panel-created-by'
        Shot 'task-history'
        Invoke-Ui 'panel-history-toggle'
        Gone 'panel-created-by'
    }

    Step 'image attached by the command shows in the panel' {
        # A 1 by 1 PNG: the command copies it into the store's images folder, and the open panel
        # shows it on the next reload, without anything pasted in the app.
        $png = Join-Path $folder 'attached.png'
        [IO.File]::WriteAllBytes($png, [Convert]::FromBase64String('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg=='))
        $added = Agent attach WEB-7 $png
        $name = $added.attachments[0].name
        if ($name -notmatch '^[0-9a-f]{32}\.png$') { throw "attach answered the name '$name'" }
        Wait 'screenshot-preview'
        Shot 'task-panel-image'
        $listed = @(Agent attachments WEB-7)
        if ($listed.Count -ne 1 -or $listed[0].media_type -ne 'image/png') { throw "attachments listed $($listed | ConvertTo-Json -Compress)" }
        # OB-108: no text names it, so it is at the end of the description; a line with its name takes it into the text.
        Wait 'task-pictures'
        $notes = (Agent show WEB-7).notes
        Agent edit WEB-7 --notes "Above`n![]($name)`nBelow" | Out-Null
        Gone 'task-pictures'
        Wait 'screenshot-preview'
        Shot 'task-panel-picture-in-text'
        Agent detach WEB-7 $name | Out-Null
        Wait 'picture-gone'
        Agent edit WEB-7 --notes "$notes" | Out-Null
        Gone 'picture-gone'
    }

    Step 'a picked picture goes into the description' {
        # The file the app's picker answers with is a picture for this step only.
        [IO.File]::WriteAllBytes($env:APP_PICK_FILE, [IO.File]::ReadAllBytes((Join-Path $folder 'attached.png')))
        $notes = (Agent show WEB-7).notes
        Invoke-Ui 'panel-expand'
        Wait 'task-page'
        Invoke-Ui 'task-attach'
        Wait 'screenshot-preview'
        $task = Agent show WEB-7
        if ($task.notes -notmatch '!\[\]\([0-9a-f]{32}\.png\)') { throw "the notes don't name the picture: $($task.notes)" }
        Shot 'task-page-picture'
        Agent edit WEB-7 --notes "$notes" | Out-Null
        Wait 'task-pictures'
        Agent detach WEB-7 @(Agent attachments WEB-7)[0].name | Out-Null
        Gone 'screenshot-preview'
        Remove-Item $env:APP_PICK_FILE
        Invoke-Ui 'task-back'
        Gone 'task-page'
        Wait 'task-panel'
    }

    Step 'resize the task panel in both directions' {
        $before = (Ui search 'task-panel' --json | ConvertFrom-Json).matches[0]
        $grip = (Ui search 'panel-resize' --json | ConvertFrom-Json).matches[0]
        $y = [int]($grip.y + $grip.height / 2)
        # '--' (quoted, or PowerShell keeps it for itself) ends the options: on a display left of the primary one x is negative and would read as an option.
        Invoke-WinApp ui drag --app $script:appId '--' 'panel-resize' "$($grip.x - 64),$y" | Out-Null
        $wide = (Ui search 'task-panel' --json | ConvertFrom-Json).matches[0]
        if ($wide.width -le $before.width) { throw 'Dragging the panel edge left did not widen the panel' }
        $grip = (Ui search 'panel-resize' --json | ConvertFrom-Json).matches[0]
        Invoke-WinApp ui drag --app $script:appId '--' 'panel-resize' "$($grip.x + 64),$y" | Out-Null
        $narrow = (Ui search 'task-panel' --json | ConvertFrom-Json).matches[0]
        if ($narrow.width -ge $wide.width) { throw 'Dragging the panel edge right did not narrow the panel' }
        Ui wait-for 'panel-id' --value 'WEB-7' --timeout 10000 | Out-Null
    }

    Step 'edit the title in the panel' {
        Invoke-Ui 'card-WEB-7'
        Ui wait-for 'panel-id' --value 'WEB-7' --timeout 10000 | Out-Null
        Set-UiValue 'panel-title' 'Write the About page, take two'
        Start-Sleep -Seconds 3
        $task = Agent show WEB-7
        if ($task.title -ne 'Write the About page, take two') { throw "title is '$($task.title)'" }
        Invoke-Ui 'panel-close'
        Gone 'task-panel'
        Gone 'panel-resize'
    }

    Step 'task full page' {
        # OB-56: the task as a page of its own, with the facts on lines at the right, and back again.
        Invoke-Ui 'card-WEB-7'
        Wait 'panel-expand'
        Invoke-Ui 'panel-expand'
        Wait 'task-page'
        Gone 'task-panel'
        foreach ($id in 'task-back', 'task-saved', 'task-pin', 'task-more', 'sheet-title', 'panel-status', 'panel-priority', 'panel-due',
            'panel-start', 'panel-module', 'panel-labels', 'panel-type', 'panel-commit', 'task-activity') { Wait $id }
        Shot 'task-page' -Screen
        # A fact changes from its line, as in the panel.
        Invoke-Ui 'panel-priority'
        Wait 'pick-filter'
        Set-UiValue 'pick-filter' 'Low'
        Ui send-keys 'enter' --target 'pick-filter' --via send-input | Out-Null
        Gone 'pick-filter'
        if ((Agent show WEB-7).priority -ne 'low') { throw 'The page did not set the priority' }
        Agent edit WEB-7 --priority high | Out-Null
        # A link is picked from a list: the task this one waits for, from the list beside it.
        Invoke-Ui 'task-link'
        Wait 'pick-filter'
        Set-UiValue 'pick-filter' 'waits for'
        Ui send-keys 'enter' --target 'pick-filter' --via send-input | Out-Null
        Wait 'link-filter'
        Set-UiValue 'link-filter' 'WEB-5'
        Ui send-keys 'enter' --target 'link-filter' --via send-input | Out-Null
        Gone 'pick-filter'
        $links = @((Agent show WEB-7).links)
        if (-not ($links | Where-Object relation -eq 'blocked_by')) { throw "The page did not make WEB-7 blocked by WEB-5: $($links | ConvertTo-Json -Compress)" }
        foreach ($link in $links) { Agent unlink WEB-7 $link.id | Out-Null }
        # OB-57: Hand off copies the very text the command prints; a part turned off is remembered.
        Invoke-Ui 'handoff-button'
        Wait 'handoff-panel'
        Wait 'handoff-part-task'
        Shot 'handoff' -Screen
        Invoke-Ui 'handoff-copy-context'
        Wait 'handoff-copied'
        $copied = (Get-Clipboard -Raw) -replace "`r", ''
        $printed = ((& $command --store $script:store handoff WEB-7) -join "`n") + "`n"
        if ($copied -ne $printed) { throw "The app copied something else than the command prints:`n$copied" }
        if (-not $copied.StartsWith('# WEB-7 ')) { throw 'The hand-off does not start with the task' }
        # It stays open, and shows the text again 2.4 seconds after copying.
        Gone 'handoff-copied'
        Wait 'handoff-part-task'
        Ui invoke 'handoff-part-task' | Out-Null
        Invoke-Ui 'handoff-copy-command'
        if ((Get-Clipboard -Raw).Trim() -ne 'tavlane handoff WEB-7 --except task') { throw "Copy command gave: $(Get-Clipboard -Raw)" }
        Wait 'handoff-part-task'
        Ui invoke 'handoff-part-task' | Out-Null
        Invoke-Ui 'handoff-copy-context'
        Invoke-Ui 'handoff-close'
        Gone 'handoff-panel'
        # Ctrl+Down is the next task of the list the page came from; back returns to the board and the panel.
        $first = Ui get-property 'task-page-id' --property Name
        Ui send-keys 'ctrl+down' --target 'task-back' --via send-input | Out-Null
        Start-Sleep -Milliseconds 500
        $next = Ui get-property 'task-page-id' --property Name
        if ($next -eq $first) { throw 'Ctrl+Down stayed on the same task' }
        Invoke-Ui 'task-back'
        Gone 'task-page'
        Wait 'task-panel'
        Invoke-Ui 'panel-close'
        Gone 'task-panel'
    }

    Step 'expand and edit the task description' {
        Invoke-Ui 'card-WEB-7'
        Wait 'panel-expand'
        # OB-56: Open full page is the task's own page, in place of the edit sheet. It has no Save:
        # going back saves, and the panel is there again as before.
        Invoke-Ui 'panel-expand'
        Wait 'task-page'
        Gone 'task-panel'
        Wait 'sheet-description-frame'
        $frame = (Ui search 'sheet-description-frame' --json | ConvertFrom-Json).matches[0]
        Shot 'description-preview'
        # In the text: the field has no toolbar over it.
        Ui click --at "$($frame.x + 24),$($frame.y + $frame.height - 12)" | Out-Null
        Shot 'description-focused'
        Ui send-keys 'ctrl+end' --target 'sheet-description-input' --via send-input | Out-Null
        Ui send-keys ' OB3 test description' --target 'sheet-description-input' --verbatim --via send-input | Out-Null
        Ui wait-for 'sheet-description-input' --value 'OB3 test description' --contains --timeout 10000 | Out-Null
        Invoke-Ui 'task-back'
        Gone 'task-page'
        if ((Agent show WEB-7).notes -notmatch 'OB3 test description') { throw 'Edited description was not saved' }
        Wait 'task-panel'
        Invoke-Ui 'panel-expand'
        Wait 'sheet-description-input'
        Ui focus 'sheet-description-input' | Out-Null
        Ui send-keys 'ctrl+end' --target 'sheet-description-input' --via send-input | Out-Null
        Ui send-keys ' OB3 keyboard edit' --target 'sheet-description-input' --verbatim --via send-input | Out-Null
        Ui wait-for 'sheet-description-input' --value 'OB3 keyboard edit' --contains --timeout 10000 | Out-Null
        Shot 'description-keyboard-focused'
        Invoke-Ui 'task-back'
        Gone 'task-page'
        if ((Agent show WEB-7).notes -notmatch 'OB3 keyboard edit') { throw 'Keyboard-focused description edit was not saved' }
        Invoke-Ui 'panel-close'
        Gone 'task-panel'
    }

    Step 'create a work item with the sheet' {
        Keys 'ctrl+n'
        Wait 'task-sheet'
        Set-UiValue 'sheet-title' 'Made by the UI test'
        Shot 'new-task-sheet' -Screen
        Keys 'ctrl+enter'
        Gone 'task-sheet'
        $found = Agent search 'Made by the UI test'
        if (@($found).Count -lt 1) { throw 'the new work item is not in the store' }
        # Words in the title become facts, and leave it.
        Keys 'ctrl+n'
        Wait 'task-sheet'
        Set-UiValue 'sheet-title' 'Read from its title !high tomorrow'
        Wait 'sheet-keep-text'
        $priority = Ui get-property 'sheet-priority' --property Name
        if ($priority -notmatch 'High') { throw "expected High in sheet-priority, got: $priority" }
        Shot 'new-task-read' -Screen
        Keys 'ctrl+enter'
        Gone 'task-sheet'
        $read = @(Agent tasks WEB) | Where-Object title -eq 'Read from its title'
        if ($read.priority -ne 'high' -or -not $read.due) { throw "the title's facts are not on the task: $($read | ConvertTo-Json -Compress)" }
        # Escape keeps what was written for the next time; Clear drops it.
        Keys 'ctrl+n'
        Wait 'task-sheet'
        Set-UiValue 'sheet-title' 'Half a thought'
        Keys 'esc'
        Gone 'task-sheet'
        Keys 'ctrl+n'
        Wait 'sheet-draft-clear'
        Ui wait-for 'sheet-title' --value 'Half a thought' --timeout 10000 | Out-Null
        Invoke-Ui 'sheet-draft-clear'
        Gone 'sheet-draft-clear'
        Keys 'esc'
        Gone 'task-sheet'
    }

    Step 'How to test saves from the panel and expanded sheet' {
        Invoke-Ui 'card-WEB-7'
        # OB-50: How to test shows once it has text; until then Add offers it.
        Invoke-Ui 'panel-add'
        Wait 'panel-add-how-to-test'
        Invoke-Ui 'panel-add-how-to-test'
        Wait 'panel-how-to-test'
        # The field is the Markdown editor, so it is typed in: Enter starts the next numbered item.
        Ui focus 'panel-how-to-test' | Out-Null
        Ui send-keys 'ctrl+a' --target 'panel-how-to-test' --via send-input | Out-Null
        Ui send-keys '1. Open the task' --target 'panel-how-to-test' --verbatim --via send-input | Out-Null
        Ui send-keys 'enter' --target 'panel-how-to-test' --via send-input | Out-Null
        Ui send-keys 'Check the result' --target 'panel-how-to-test' --verbatim --via send-input | Out-Null
        Ui wait-for 'panel-how-to-test' --value 'Check the result' --contains --timeout 10000 | Out-Null
        Start-Sleep -Seconds 3
        $plan = (Agent show WEB-7).how_to_test
        if ($plan -cne "1. Open the task`n2. Check the result") { throw "Panel test plan was not saved as a numbered list: $plan" }
        Invoke-Ui 'panel-expand'
        Wait 'sheet-how-to-test'
        Ui focus 'sheet-how-to-test' | Out-Null
        Ui send-keys 'ctrl+a' --target 'sheet-how-to-test' --via send-input | Out-Null
        Ui send-keys 'Expanded test plan' --target 'sheet-how-to-test' --verbatim --via send-input | Out-Null
        Ui wait-for 'sheet-how-to-test' --value 'Expanded test plan' --contains --timeout 10000 | Out-Null
        Invoke-Ui 'task-back'
        Gone 'task-page'
        if ((Agent show WEB-7).how_to_test -cne 'Expanded test plan') { throw 'The page did not save the test plan' }
        # Escape goes back too, and what was typed is saved on the way.
        Invoke-Ui 'panel-expand'
        Wait 'sheet-how-to-test'
        Ui focus 'sheet-how-to-test' | Out-Null
        Ui send-keys 'ctrl+a' --target 'sheet-how-to-test' --via send-input | Out-Null
        Ui send-keys '- [ ] Open it' --target 'sheet-how-to-test' --verbatim --via send-input | Out-Null
        Ui wait-for 'sheet-how-to-test' --value 'Open it' --contains --timeout 10000 | Out-Null
        if ((Ui get-property 'task-how-count' --property Name) -notmatch '0 of 1 checked') { throw 'How to test did not count its checkboxes' }
        Ui send-keys 'esc' --target 'sheet-how-to-test' --via send-input | Out-Null
        # Windows' word suggestions, where they are on, take the first Escape.
        try { Gone 'task-page' 2000 } catch { Ui send-keys 'esc' --target 'sheet-how-to-test' --via send-input | Out-Null }
        Gone 'task-page'
        if ((Agent show WEB-7).how_to_test -cne '- [ ] Open it') { throw 'Escape did not save the test plan' }
        Invoke-Ui 'panel-close'
        Gone 'task-panel'
    }

    Step 'shift-click lane add opens full work item sheet' {
        # Plain click still opens inline entry with repeat entry and Escape close.
        # Use In Progress (1 card, visible even on 1024x768 CI displays) and lane headers at the top.
        Click 'lane-add-In Progress'
        Wait 'new-task-field-In Progress'
        Set-UiValue 'new-task-field-In Progress' 'Inline repeat task'
        Keys 'enter'
        Start-Sleep -Milliseconds 500
        Wait 'new-task-field-In Progress'
        Keys 'esc'
        Gone 'new-task-field-In Progress'
        $inlineCreated = @(@(Agent tasks WEB --status 'In Progress') | Where-Object { $_.title -eq 'Inline repeat task' })
        if ($inlineCreated.Count -ne 1) { throw 'inline repeat task was not created in In Progress' }

        # Accessible name on header add button retains the lane name.
        $headerName = Ui get-property 'lane-add-In Progress' --property Name
        if ($headerName -notmatch 'New task in In Progress') { throw "unexpected header name: $headerName" }

        # Left Shift-click on footer opens TaskSheet in target lane; Cancel writes nothing.
        $beforeCancel = @(Agent tasks WEB --all).Count
        ShiftClick 'lane-add-In Progress' -HoverFirst
        Wait 'task-sheet'
        $statusVal = Ui get-property 'sheet-status' --property Name
        if ($statusVal -notmatch 'In Progress') { throw "expected In Progress in sheet-status, got: $statusVal" }
        $focused = Ui get-focused
        if ($focused -notmatch 'sheet-title|sheettitle') { throw "expected sheet-title focused, got: $focused" }
        Keys 'esc'
        Gone 'task-sheet'
        if (@(Agent tasks WEB --all).Count -ne $beforeCancel) { throw 'canceling TaskSheet wrote a task' }

        # Right Shift-click on header opens TaskSheet with module filter context and creates one task.
        Invoke-Ui 'filters-button'
        Click 'filter-module'
        Wait 'filter-module-Launch'
        Invoke-Ui 'filter-module-Launch'
        Wait 'filter-chip-module'
        ShiftClick 'lane-add-To Do' -RightShift -HoverFirst
        Wait 'task-sheet'
        $statusVal = Ui get-property 'sheet-status' --property Name
        if ($statusVal -notmatch 'To Do') { throw "expected To Do in sheet-status, got: $statusVal" }
        $moduleVal = Ui get-property 'sheet-module' --property Name
        if ($moduleVal -notmatch 'Launch') { throw "expected Launch in sheet-module, got: $moduleVal" }
        Set-UiValue 'sheet-title' 'Shift-clicked detail task'
        Shot 'shift-click-task-sheet' -Screen
        Keys 'ctrl+enter'
        Gone 'task-sheet'
        $detailCreated = @(@(Agent tasks WEB --status 'To Do') | Where-Object { $_.title -eq 'Shift-clicked detail task' })
        if ($detailCreated.Count -ne 1) { throw "expected 1 created task in To Do, found $($detailCreated.Count)" }
        if ($detailCreated[0].module -ne 'Launch') { throw "expected Launch module, got '$($detailCreated[0].module)'" }
        Invoke-Ui 'filter-chip-remove-module'
        Gone 'filter-chip-module'

        # Non-empty inline draft is preserved when Shift-clicking another lane's add button.
        Click 'lane-add-In Progress'
        Wait 'new-task-field-In Progress'
        Set-UiValue 'new-task-field-In Progress' 'Preserved inline draft'
        ShiftClick 'lane-add-To Do' -HoverFirst
        Wait 'task-sheet'
        Keys 'esc'
        Gone 'task-sheet'
        $preserved = @(@(Agent tasks WEB --status 'In Progress') | Where-Object { $_.title -eq 'Preserved inline draft' })
        if ($preserved.Count -ne 1) { throw 'non-empty inline draft was not preserved' }

        # Explicit lane menu action works for Backlog and accessibility.
        Invoke-Ui 'lane-menu-Backlog'
        Invoke-Ui 'lane-new-task-details'
        Wait 'task-sheet'
        $statusVal = Ui get-property 'sheet-status' --property Name
        if ($statusVal -notmatch 'Backlog') { throw "expected Backlog in sheet-status, got: $statusVal" }
        Keys 'esc'
        Gone 'task-sheet'

        # Swimlane header Shift-click opens TaskSheet for that lane.
        Invoke-Ui 'display-menu'
        Invoke-Ui 'Swimlanes' --type MenuItem
        Invoke-Ui 'Label' --type MenuItem
        Start-Sleep -Milliseconds 400
        ShiftClick 'lane-add-In Progress' -HoverFirst
        Wait 'task-sheet'
        $statusVal = Ui get-property 'sheet-status' --property Name
        if ($statusVal -notmatch 'In Progress') { throw "expected In Progress in swimlane sheet-status, got: $statusVal" }
        Keys 'esc'
        Gone 'task-sheet'
        Invoke-Ui 'display-menu'
        Invoke-Ui 'Swimlanes' --type MenuItem
        Invoke-Ui 'None' --type MenuItem
        Start-Sleep -Milliseconds 400
    }

    Step 'drag a card to another lane' {
        Ui drag 'card-WEB-5' 'lane-In Progress' --dwell-ms 400 | Out-Null
        Start-Sleep -Seconds 1
        $task = Agent show WEB-5
        if ($task.status -ne 'doing') { throw "WEB-5 is '$($task.status)' after the drag" }
        Shot 'board-after-drag'
    }

    Step 'a card dropped back in its own place shows again' {
        # The first card of the lane, let go over the lane's header: its own place.
        $first = @(Agent tasks WEB --status todo)[0].id
        Ui drag "card-$first" 'lane-add-To Do' --dwell-ms 400 | Out-Null
        Start-Sleep -Seconds 1
        Wait "card-$first"
        Gone 'drop-placeholder'
        if (@(Agent tasks WEB --status todo)[0].id -ne $first) { throw "$first moved although it was dropped in its own place" }
    }

    Step 'agent changes show in the app' {
        $added = Agent add WEB 'Added by an agent' --status todo --top
        Wait "card-$($added.id)" 5000
    }

    Step 'the formatting toolbar changes the Markdown and leaves the caret in the text' {
        $item = Agent add WEB 'Toolbar check' --status todo --top --notes 'Toolbar line'
        Wait "card-$($item.id)" 5000
        Invoke-Ui "card-$($item.id)"
        # Giving a field the focus and taking it away writes nothing. OB-50: in the panel a field's
        # formatting bar shows only while that field is edited.
        Ui focus 'notes-input' | Out-Null
        Wait 'notes-toolbar'
        Start-Sleep -Milliseconds 500
        Shot 'notes-editing'
        Ui focus 'panel-title' | Out-Null
        Start-Sleep -Seconds 3
        if ((Agent show $item.id).notes -cne 'Toolbar line') { throw 'Focusing the notes changed them' }

        # The full page's field has no toolbar: selected text brings up a small bar beside it.
        Invoke-Ui 'panel-expand'
        Wait 'sheet-description-input'
        Gone 'sheet-description-toolbar'
        Ui focus 'sheet-description-input' | Out-Null
        Ui send-keys 'ctrl+end' --target 'sheet-description-input' --via send-input | Out-Null
        Ui send-keys 'ctrl+shift+left' --target 'sheet-description-input' --via send-input | Out-Null
        Wait 'sheet-description-select-bold'
        # A real click: the button formats the selection, and the focus stays in the text.
        Click 'sheet-description-select-bold'
        Start-Sleep -Milliseconds 300
        $focused = Ui get-focused
        if ($focused -notmatch 'sheet-description-input|Description') { throw "expected the description to keep the focus after a toolbar click, got: $focused" }
        Ui send-keys 'end' --target 'sheet-description-input' --via send-input | Out-Null
        Ui send-keys ' done' --verbatim --via send-input | Out-Null
        Ui wait-for 'sheet-description-input' --value 'done' --contains --timeout 10000 | Out-Null
        Shot 'editor-toolbar' -Screen
        Invoke-Ui 'task-back'
        Gone 'task-page'
        # The typed word is in the bold run, or after it if the box puts it past the hidden marker.
        $notes = (Agent show $item.id).notes
        if ($notes -cnotmatch '^Toolbar \*\*line( done\*\*|\*\* done)$') { throw "The selection's bar did not format the text as expected: $notes" }
        Invoke-Ui 'panel-close'
        Gone 'task-panel'
        Agent delete $item.id --yes | Out-Null
        Gone "card-$($item.id)" 5000
    }

    Step 'list layout' {
        Invoke-Ui 'view-list'
        Wait 'list-layout'
        Wait 'row-WEB-4'
        Shot 'list'
        # OB-52: a row has no chips. P on the row opens the priority list; typing and Return pick from it.
        Ui focus 'row-open-WEB-5' | Out-Null
        Keys 'p'
        Wait 'pick-filter'
        Set-UiValue 'pick-filter' 'High'
        Keys 'enter'
        Start-Sleep -Milliseconds 500
        if ((Agent show WEB-5).priority -ne 'high') { throw "the priority list left WEB-5 at $((Agent show WEB-5).priority)" }
        Ui focus 'row-open-WEB-5' | Out-Null
        Keys 'p'
        Wait 'pick-filter'
        Set-UiValue 'pick-filter' 'Medium'
        Keys 'enter'
        # The ring opens the status list.
        Invoke-Ui 'row-status-WEB-6'
        Wait 'pick-filter'
        Set-UiValue 'pick-filter' 'In Progress'
        Keys 'enter'
        Start-Sleep -Milliseconds 500
        if ((Agent show WEB-6).lane -ne 'In Progress') { throw "the status list left WEB-6 in $((Agent show WEB-6).lane)" }
        Invoke-Ui 'row-status-WEB-6'
        Wait 'pick-filter'
        Set-UiValue 'pick-filter' 'To Do'
        Keys 'enter'
        Start-Sleep -Milliseconds 500
        # Ticking two rows shows the bar; a change there is saved on both, and Undo takes both back.
        Invoke-Ui 'row-check-WEB-5'
        Invoke-Ui 'row-check-WEB-6'
        Wait 'list-bulk-status'
        Invoke-Ui 'list-bulk-priority'
        Wait 'pick-filter'
        Set-UiValue 'pick-filter' 'Urgent'
        Keys 'enter'
        Start-Sleep -Milliseconds 500
        if ((Agent show WEB-5).priority -ne 'urgent' -or (Agent show WEB-6).priority -ne 'urgent') { throw 'the bar did not set the priority of both selected tasks' }
        Invoke-Ui 'list-bulk-undo'
        Start-Sleep -Milliseconds 500
        if ((Agent show WEB-5).priority -ne 'medium') { throw "Undo left WEB-5 at $((Agent show WEB-5).priority)" }
        Shot 'list-selected'
        Invoke-Ui 'list-bulk-clear'
        Gone 'list-bulk-status'
        # Every group folds from its band.
        Invoke-Ui 'list-collapse-To Do'
        Wait 'list-lane-collapsed-To Do'
        Gone 'row-WEB-4'
        Invoke-Ui 'list-lane-collapsed-To Do'
        Wait 'row-WEB-4'
        # New work item under a group: Return adds it to that lane.
        Invoke-Ui 'list-add-To Do'
        Wait 'list-new-field-To Do'
        Set-UiValue 'list-new-field-To Do' 'Added from the list'
        Keys 'enter'
        $added = @(@(Agent tasks WEB --status 'To Do') | Where-Object { $_.title -eq 'Added from the list' })
        if ($added.Count -ne 1) { throw "expected 1 work item added from the list, found $($added.Count)" }
        Keys 'esc'
        Gone 'list-new-field-To Do'
        Shot 'list-after-edits'
        Invoke-Ui 'view-kanban'
        Wait 'board'
        # Each view has a shortcut too, in the switcher's order.
        Keys 'ctrl+shift+2'
        Wait 'list-layout'
        Keys 'ctrl+shift+1'
        Wait 'board'
    }

    Step 'gantt layout' {
        Invoke-Ui 'view-gantt'
        Wait 'gantt-timeline'
        # Seeded work in progress has a bar; an item gets one when an agent gives it dates.
        Wait 'gantt-row-WEB-7'
        $start = (Get-Date).AddDays(2).ToString('yyyy-MM-dd')
        $due = (Get-Date).AddDays(9).ToString('yyyy-MM-dd')
        $dated = Agent add WEB 'Dated by an agent' --start $start --due $due
        if ($dated.start -ne $start) { throw "start is $($dated.start)" }
        Wait "gantt-row-$($dated.id)" 5000
        Wait 'gantt-unscheduled'
        Wait 'gantt-count'
        $duration = Ui get-property "gantt-duration-$($dated.id)" --property Name
        if ($duration -notmatch '8 days') { throw "expected a duration of 8 days, got: $duration" }
        # An open item past its due date has a red bar that says so; the one due in 9 days does not.
        $lateStart = (Get-Date).AddDays(-6).ToString('yyyy-MM-dd')
        $lateDue = (Get-Date).AddDays(-1).ToString('yyyy-MM-dd')
        $late = Agent add WEB 'Late on the timeline' --start $lateStart --due $lateDue
        Wait "gantt-bar-$($late.id)" 5000
        $lateName = Ui get-property "gantt-bar-$($late.id)" --property Name
        if ($lateName -notmatch 'overdue') { throw "expected the late bar to say overdue, got: $lateName" }
        $datedName = Ui get-property "gantt-bar-$($dated.id)" --property Name
        if ($datedName -match 'overdue') { throw "a bar due in 9 days says overdue: $datedName" }
        Shot 'gantt'
        Agent archive $late.id | Out-Null
        Gone "gantt-bar-$($late.id)"
        # The tasks without dates open as lines under the last module (OB-55); one that gets a date becomes a bar.
        $loose = Agent add WEB 'No dates on the timeline'
        Invoke-Ui 'gantt-unscheduled'
        Wait "gantt-loose-$($loose.id)" 5000
        Agent edit $loose.id --due $due | Out-Null
        Wait "gantt-bar-$($loose.id)" 5000
        Gone "gantt-loose-$($loose.id)"
        Invoke-Ui 'gantt-unscheduled'
        # The three scales draw the same rows; the choice is kept per project. The scale is a menu now (OB-55).
        Invoke-Ui 'gantt-scale'
        Invoke-Ui 'gantt-scale-month'
        Wait "gantt-bar-$($dated.id)"
        Shot 'gantt-month'
        Invoke-Ui 'gantt-scale'
        Invoke-Ui 'gantt-scale-quarter'
        Wait "gantt-bar-$($dated.id)"
        Shot 'gantt-quarter'
        Invoke-Ui 'gantt-scale'
        Invoke-Ui 'gantt-scale-week'
        Invoke-Ui 'gantt-today'
        Wait "gantt-row-$($dated.id)"
        Invoke-Ui 'view-kanban'
        Wait 'board'
    }

    Step 'calendar layout' {
        Invoke-Ui 'view-calendar'
        Wait 'calendar-grid'
        Wait 'calendar-today-mark'
        $month = (Get-Date).ToString('MMMM yyyy')
        $title = Ui get-property 'calendar-title' --property Name
        if ($title -notmatch [regex]::Escape($month)) { throw "expected the calendar to open on $month, got: $title" }
        # A task is on its due date; one with a start date is a bar from there (some days of this month).
        $first = Get-Date -Day 1
        # The sample's tasks are from 5 days before today to 12 after: days that are free of them, or a full row folds one away.
        $alone, $from, $due = $(if ((Get-Date).Day -le 10) { 22, 23, 27 } else { 0, 1, 4 }) | ForEach-Object { $first.AddDays($_).ToString('yyyy-MM-dd') }
        # A day shows what it has room for; a task it leaves out is in the list its "more" opens (OB-54).
        function OnDay([string] $id, [string] $day) {
            try { Wait "calendar-item-$id" 5000 }
            catch {
                Invoke-Ui "calendar-more-$day"
                Wait "calendar-day-item-$id"
                Keys 'esc'
            }
        }
        $single = Agent add WEB 'Due on its own day' --due $alone
        $bar = Agent add WEB 'A bar on the calendar' --start $from --due $due
        Wait "calendar-item-$($single.id)" 5000
        Wait "calendar-item-$($bar.id)" 5000
        Wait "calendar-day-$due"
        # Tasks without a due date are in the column at the right, which folds to a strip.
        Wait 'calendar-no-date'
        Wait 'calendar-no-date-count'
        Invoke-Ui 'calendar-no-date-fold'
        Wait 'calendar-no-date-unfold'
        Invoke-Ui 'calendar-no-date-unfold'
        Wait 'calendar-no-date-fold'
        # Every row has its week number (ISO: the week its Thursday is in), and the weekend is always there.
        $firstWeekday = [int][cultureinfo]::CurrentCulture.DateTimeFormat.FirstDayOfWeek
        $rowStart = (Get-Date).Date.AddDays(-((([int](Get-Date).DayOfWeek) - $firstWeekday + 7) % 7))
        $thursday = $rowStart.AddDays((4 - [int]$rowStart.DayOfWeek + 7) % 7)
        $weekNumber = [cultureinfo]::InvariantCulture.Calendar.GetWeekOfYear($thursday, 'FirstFourDayWeek', 'Monday')
        $weekName = Ui get-property "calendar-week-$($rowStart.ToString('yyyy-MM-dd'))" --property Name
        if ($weekName -notmatch "Week $weekNumber\b") { throw "expected this week's row to read Week $weekNumber, got: $weekName" }
        foreach ($offset in 0..6) {
            $day = $rowStart.AddDays($offset)
            if ($day.DayOfWeek -in 'Saturday', 'Sunday') { Wait "calendar-day-$($day.ToString('yyyy-MM-dd'))" }
        }
        Shot 'calendar'
        # A click opens the item in the task panel.
        Click "calendar-item-$($single.id)"
        Wait 'task-panel'
        Ui wait-for 'panel-id' --value $single.id --timeout 10000 | Out-Null
        Invoke-Ui 'panel-close'
        # + on a day opens a field in that day; Return adds a task due that day.
        Invoke-Ui "calendar-add-$due"
        Wait 'calendar-add-field'
        Set-UiValue 'calendar-add-field' 'Added from the calendar'
        Keys 'enter'
        $added = @(@(Agent tasks WEB) | Where-Object { $_.title -eq 'Added from the calendar' })
        if ($added.Count -ne 1) { throw "expected 1 work item added from the calendar, found $($added.Count)" }
        if ($added[0].due -ne $due) { throw "expected it due $due, got $($added[0].due)" }
        OnDay $added[0].id $due
        # The arrows change the month; Today comes back.
        Invoke-Ui 'calendar-next'
        $next = Ui get-property 'calendar-title' --property Name
        if ($next -notmatch [regex]::Escape((Get-Date -Day 1).AddMonths(1).ToString('MMMM yyyy'))) { throw "expected next month, got: $next" }
        # Late in a month the next one's first row still has today; the one after never has.
        Invoke-Ui 'calendar-next'
        Gone 'calendar-today-mark'
        Invoke-Ui 'calendar-previous'
        Invoke-Ui 'calendar-today'
        Wait 'calendar-today-mark'
        # Month or Week is in the Display menu (OB-54): the week layout shows one week, kept for the project.
        Invoke-Ui 'display-menu'
        Invoke-Ui 'calendar-layout-week'
        Wait 'calendar-today-mark'
        Gone "calendar-day-$((Get-Date).AddDays(14).ToString('yyyy-MM-dd'))"
        Shot 'calendar-week'
        Invoke-Ui 'display-menu'
        Invoke-Ui 'calendar-layout-month'
        Wait "calendar-day-$due"
        # A filter hides items here too.
        Agent edit $single.id --priority urgent | Out-Null
        Agent edit $bar.id --priority low | Out-Null
        Invoke-Ui 'filters-button'
        Click 'filter-priority'
        Wait 'filter-priority-urgent'
        Invoke-Ui 'filter-priority-urgent'
        Wait "calendar-item-$($single.id)"
        Gone "calendar-item-$($bar.id)"
        Invoke-Ui 'filters-clear-all'
        Wait "calendar-item-$($bar.id)"
        # Its shortcut, in the switcher's order: List, Kanban, Calendar, Gantt.
        Invoke-Ui 'view-kanban'
        Wait 'board'
        Keys 'ctrl+shift+4'
        Wait 'calendar-grid'
        Invoke-Ui 'view-kanban'
        Wait 'board'
    }

    Step 'spreadsheet layout' {
        Invoke-Ui 'view-spreadsheet'
        Wait 'sheet'
        Wait 'sheet-open-WEB-4'
        Wait 'sheet-header-status'
        Wait 'sheet-header-type'
        Wait 'sheet-count'
        # OB-53: Start, Created, Completed, and Commit wait behind the plus until they are chosen.
        Gone 'sheet-header-commit'
        Shot 'spreadsheet'
        # A click makes a cell the active one; Return opens its list, typing filters it, Return picks.
        Invoke-Ui 'chip-priority-WEB-5'
        Keys 'enter'
        Wait 'pick-filter'
        Set-UiValue 'pick-filter' 'Urgent'
        Keys 'enter'
        Start-Sleep -Milliseconds 500
        if ((Agent show WEB-5).priority -ne 'urgent') { throw "the priority cell left WEB-5 at $((Agent show WEB-5).priority)" }
        # A second click on the active cell edits it too.
        Invoke-Ui 'chip-priority-WEB-5'
        Invoke-Ui 'chip-priority-WEB-5'
        Wait 'pick-filter'
        Set-UiValue 'pick-filter' 'Medium'
        Keys 'enter'
        Start-Sleep -Milliseconds 500
        if ((Agent show WEB-5).priority -ne 'medium') { throw "the second click left WEB-5 at $((Agent show WEB-5).priority)" }
        # A date takes words, and Delete empties the cell.
        $due = (Agent show WEB-6).due
        Invoke-Ui 'sheet-due-WEB-6'
        Keys 'enter'
        Wait 'pick-filter'
        Set-UiValue 'pick-filter' 'tomorrow'
        Keys 'enter'
        Start-Sleep -Milliseconds 500
        $tomorrow = (Get-Date).AddDays(1).ToString('yyyy-MM-dd')
        if ((Agent show WEB-6).due -ne $tomorrow) { throw "expected WEB-6 due $tomorrow from the typed word, got $((Agent show WEB-6).due)" }
        Invoke-Ui 'sheet-due-WEB-6'
        Keys 'delete'
        Start-Sleep -Milliseconds 500
        if ((Agent show WEB-6).due) { throw "Delete left WEB-6 due $((Agent show WEB-6).due)" }
        if ($due) { Agent edit WEB-6 --due $due | Out-Null }
        # A click on a header sorts up, then down, then goes back to board order.
        foreach ($state in 'sorted ascending', 'sorted descending', 'not sorted') {
            Invoke-Ui 'sheet-header-priority'
            Start-Sleep -Milliseconds 500
            $header = Ui get-property 'sheet-header-priority' --property Name
            if ($header -notmatch $state) { throw "expected the Priority header $state, got: $header" }
        }
        # The arrow in a header opens its menu: sort either way, and Hide column (which also ends a sort by it).
        Invoke-Ui 'sheet-menu-due'
        Invoke-Ui 'sheet-sort-down-due'
        Start-Sleep -Milliseconds 500
        $header = Ui get-property 'sheet-header-due' --property Name
        if ($header -notmatch 'sorted descending') { throw "expected the Due date header sorted descending from its menu, got: $header" }
        Invoke-Ui 'sheet-menu-due'
        Invoke-Ui 'sheet-sort-up-due'
        Start-Sleep -Milliseconds 500
        $header = Ui get-property 'sheet-header-due' --property Name
        if ($header -notmatch 'sorted ascending') { throw "expected the Due date header sorted ascending from its menu, got: $header" }
        Invoke-Ui 'sheet-menu-due'
        Invoke-Ui 'sheet-hide-due'
        Gone 'sheet-header-due'
        Invoke-Ui 'sheet-columns'
        Invoke-Ui 'sheet-column-due'
        Wait 'sheet-header-due'
        $header = Ui get-property 'sheet-header-due' --property Name
        if ($header -notmatch 'not sorted') { throw "expected board order after hiding the sorted column, got: $header" }
        # The plus at the end of the header shows a column and hides it again.
        Invoke-Ui 'sheet-columns'
        Invoke-Ui 'sheet-column-commit'
        Wait 'sheet-header-commit'
        Invoke-Ui 'sheet-columns'
        Invoke-Ui 'sheet-column-commit'
        Gone 'sheet-header-commit'
        # The header's menu fits a column to what it shows.
        Invoke-Ui 'sheet-menu-status'
        Invoke-Ui 'sheet-fit-status'
        Wait 'sheet-header-status'
        # F2 edits the title in place; Return saves it. Left from Status is the first column.
        $title = (Agent show WEB-5).title
        Invoke-Ui 'chip-status-WEB-5'
        Keys 'left'
        Keys 'f2'
        Wait 'sheet-rename'
        Set-UiValue 'sheet-rename' 'Renamed in the sheet'
        Keys 'enter'
        Gone 'sheet-rename'
        if ((Agent show WEB-5).title -ne 'Renamed in the sheet') { throw "the title cell left WEB-5 as $((Agent show WEB-5).title)" }
        Agent edit WEB-5 --title $title | Out-Null
        # New task, the last row, is the quick add.
        Invoke-Ui 'sheet-new'
        Wait 'list-new-field-To Do'
        Set-UiValue 'list-new-field-To Do' 'Added from the sheet'
        Keys 'enter'
        $added = @(@(Agent tasks WEB --status 'To Do') | Where-Object { $_.title -eq 'Added from the sheet' })
        if ($added.Count -ne 1) { throw "expected 1 work item added from the sheet, found $($added.Count)" }
        Keys 'esc'
        Gone 'list-new-field-To Do'
        Wait "sheet-open-$($added[0].id)" 5000
        Shot 'spreadsheet-after-edits'
        # Its shortcut, in the switcher's order: List, Kanban, Calendar, Spreadsheet, Gantt.
        Invoke-Ui 'view-kanban'
        Wait 'board'
        Keys 'ctrl+shift+3'
        Wait 'sheet'
        Keys 'ctrl+shift+5'
        Wait 'gantt-timeline'
        Invoke-Ui 'view-kanban'
        Wait 'board'
    }

    Step 'analytics' {
        # What a number of Insights reads, from its name: "Open: 18. Show in Tasks".
        function Read-Number([string] $id) {
            $name = Ui get-property "analytics-number-$id" --property Name
            if ("$name" -notmatch ':\s*(\d+)\.') { throw "can't read the number $id from: $name" }
            [int] $Matches[1]
        }
        # The weeks are drawn from three finished tasks on; the seed has two.
        $third = Agent add WEB 'Finished for Insights' --status done
        # The bar's button opens the page; Esc goes back to Tasks.
        Invoke-Ui 'analytics-button'
        Wait 'analytics-number-open'
        Wait 'analytics-chart'
        Start-Sleep -Milliseconds 500
        Shot 'analytics'
        # The numbers are the store's.
        $all = @(Agent tasks WEB --all)
        $today = (Get-Date).ToString('yyyy-MM-dd')
        $expected = [ordered]@{
            open = @($all | Where-Object { $_.status -ne 'done' }).Count
            # Without the ones that wait in Review.
            doing = @($all | Where-Object { $_.lane -eq 'In Progress' }).Count
            overdue = @($all | Where-Object { $_.status -ne 'done' -and $_.due -and $_.due -lt $today }).Count
        }
        foreach ($id in $expected.Keys) {
            $shown = Read-Number $id
            if ($shown -ne $expected[$id]) { throw "Insights shows $shown for $id, the store has $($expected[$id])" }
        }
        # A bar a week with its numbers, by month from the menu.
        $week = Ui get-property 'analytics-span' --property Name
        if ("$week" -notmatch 'weeks, with archived tasks') { throw "expected the weeks first, got: $week" }
        Invoke-Ui 'analytics-span'
        Invoke-Ui 'analytics-span-month'
        Start-Sleep -Milliseconds 400
        $thisMonth = (Get-Date).ToString('yyyy-MM-01')
        Wait "analytics-point-$thisMonth"
        $point = Ui get-property "analytics-point-$thisMonth" --property Name
        if ("$point" -notmatch '(\d+) created, (\d+) finished') { throw "this month's bar says: $point" }
        # More: the open tasks by each property, and the numbers to copy.
        Invoke-Ui 'analytics-more'
        foreach ($id in 'analytics-priority-Urgent', 'analytics-label-Bug', 'analytics-module-Launch', 'analytics-type-Task', 'analytics-table-copy') { Wait $id }
        Shot 'analytics-more'
        Invoke-Ui 'analytics-more'
        Gone 'analytics-table-copy'
        Invoke-Ui 'analytics-span'
        Invoke-Ui 'analytics-span-week'
        Invoke-Ui 'analytics-back'
        Gone 'analytics-number-open'
        # The menu item and the Ctrl K command open the same page.
        Open-AppMenu 'project'
        Invoke-Ui 'command-analytics'
        Wait 'analytics-number-open'
        Keys 'esc'
        Gone 'analytics-number-open'
        Keys 'ctrl+k'
        Wait 'search-palette'
        Ui focus 'search-field' | Out-Null
        Ui send-keys 'insights' --target 'search-field' --via send-input | Out-Null
        Start-Sleep -Milliseconds 600
        Invoke-Ui 'search-a-analytics'
        Gone 'search-palette'
        Wait 'analytics-number-open'
        # A number shows its tasks on the Tasks page, as a filter the bar shows.
        Invoke-Ui 'analytics-number-doing'
        Gone 'analytics-number-open'
        Wait 'filter-chip-lane-In Progress'
        $doing = @(Agent tasks WEB --status 'In Progress')
        Wait "card-$($doing[0].id)"
        Shot 'analytics-in-progress-items'
        Invoke-Ui 'filter-chip-remove-lane-In Progress'
        Gone 'filter-row'
        Invoke-Ui 'analytics-button'
        Wait 'analytics-number-open'
        Invoke-Ui 'analytics-number-overdue'
        Gone 'analytics-number-open'
        Wait 'filter-chip-overdue'
        Invoke-Ui 'filters-clear-all'
        Gone 'filter-row'
        Agent delete $third.id --yes | Out-Null
    }

    Step 'modules and labels' {
        Invoke-Ui 'sidebar-tab-modules'
        Wait 'modules-page'
        Shot 'modules'
        # A module is written in its own card; one without a name isn't made.
        Invoke-Ui 'modules-new'
        Wait 'module-form'
        Set-UiValue 'module-name' 'Written here'
        Keys 'enter'
        Set-UiValue 'module-description' 'What must be true.'
        Keys 'ctrl+enter'
        Gone 'module-form'
        Wait 'module-card-Written here'
        Invoke-Ui 'modules-view-menu'
        Invoke-Ui 'List' --type MenuItem
        Wait 'modules-list'
        Wait 'module-row-Launch'
        Shot 'modules-list'
        Invoke-Ui 'modules-view-menu'
        Invoke-Ui 'Cards' --type MenuItem
        Wait 'module-card-Launch'
        # Labels are in the project's settings; their shortcut opens them there.
        Keys 'ctrl+4'
        Wait 'project-settings-add-label'
        Shot 'labels'
        Invoke-Ui 'project-settings-add-label'
        Wait 'project-settings-new-label'
        Set-UiValue 'project-settings-new-label' 'BUG'
        Invoke-Ui 'label-save'
        Wait 'project-settings-new-label-error'
        Set-UiValue 'project-settings-new-label' 'Perf'
        Invoke-Ui 'swatch-orange'
        Shot 'label-editor'
        Invoke-Ui 'label-save'
        Wait 'label-edit-Perf'
        $web = Agent projects | ForEach-Object { $_ } | Where-Object key -eq 'WEB'
        if (@($web.labels) -notcontains 'Perf') { throw 'The label Perf was not saved' }
        Invoke-Ui 'label-delete-Perf'
        Gone 'label-edit-Perf'
        Keys 'esc'
        Gone 'project-settings-add-label'
    }

    Step 'design: a page an agent draws, its zoom, the agent''s change, comments, and search' {
        # Nothing drawn yet: the page says so, and the sidebar counts no pages.
        Keys 'ctrl+5'
        Wait 'canvas-empty'
        $says = NameOf 'sidebar-design'
        if ($says -notmatch 'Design, 0 pages$') { throw "Design says: $says" }
        Shot 'design-empty'
        # An agent makes a page and gives no positions; Design shows it within a moment.
        $folder = Split-Path $script:store
        $nodes = Join-Path $folder 'canvas-nodes.json'
        $edges = Join-Path $folder 'canvas-edges.json'
        '[{"id":"cart","type":"shape","text":"Cart"},{"id":"pay","type":"shape","shape":"diamond","text":"Payment"},{"id":"done","type":"shape","shape":"ellipse","text":"Done"},{"id":"users","type":"table","label":"users","rows":[{"cells":["id","uuid"],"key":true},["email","text"]]}]' | Set-Content $nodes -Encoding ascii
        '[{"from":"cart","to":"pay"},{"from":"pay","to":"done","label":"paid"}]' | Set-Content $edges -Encoding ascii
        $made = Agent canvas-add WEB 'Checkout flow' --nodes "@$nodes" --edges "@$edges"
        foreach ($id in 'canvas-node-cart', 'canvas-node-pay', 'canvas-node-done', 'canvas-node-users', 'canvas-tools', 'canvas-zoom') { Wait $id }
        Gone 'canvas-empty'
        $says = NameOf 'sidebar-design'
        if ($says -notmatch 'Design, 1 page$') { throw "Design says: $says" }
        if ((NameOf 'canvas-node-pay') -ne 'Payment, diamond, connected to Cart and Done') { throw "The diamond says: $(NameOf 'canvas-node-pay')" }
        if ((NameOf 'canvas-title') -ne 'Checkout flow, page menu, 1 page') { throw "The page button says: $(NameOf 'canvas-title')" }
        Shot 'canvas'
        # Zoom: 100 % from its menu, in, out twice, and back to all of it.
        Invoke-Ui 'canvas-zoom-level'
        Invoke-Ui 'canvas-zoom-100'
        Start-Sleep -Milliseconds 600
        if ((NameOf 'canvas-zoom-text') -ne '100%') { throw "At 100 % it says: $(NameOf 'canvas-zoom-text')" }
        Invoke-Ui 'canvas-zoom-in'
        if ((NameOf 'canvas-zoom-text') -ne '120%') { throw "Zoomed in it says: $(NameOf 'canvas-zoom-text')" }
        Invoke-Ui 'canvas-zoom-out'
        Invoke-Ui 'canvas-zoom-out'
        if ((NameOf 'canvas-zoom-text') -ne '83%') { throw "Zoomed out it says: $(NameOf 'canvas-zoom-text')" }
        Invoke-Ui 'canvas-zoom-level'
        Invoke-Ui 'canvas-fit'
        Start-Sleep -Milliseconds 600

        # An agent's change shows on the open page without opening it again, and a message says what came.
        '[{"id":"pay","text":"Pay by card"}]' | Set-Content $nodes -Encoding ascii
        '[{"id":"mail","type":"shape","text":"Send receipt"}]' | Set-Content $edges -Encoding ascii
        Agent canvas-edit $made.id --update-nodes "@$nodes" --add-nodes "@$edges" | Out-Null
        Wait 'canvas-node-mail' 5000
        Wait 'canvas-added'
        if ((NameOf 'canvas-node-pay') -notmatch '^Pay by card, diamond') { throw "After the agent's change the diamond says: $(NameOf 'canvas-node-pay')" }
        Shot 'canvas-changed'

        # Comments: one written here on the whole page, one from an agent on a node; both are
        # counted on the sidebar's row, and the agent's answer shows without opening anything again.
        Invoke-Ui 'canvas-comments-toggle'
        Wait 'canvas-comments-empty'
        Set-UiValue 'canvas-comment-input' 'Ask for the address before the payment'
        Invoke-Ui 'canvas-comment-add'
        Wait 'canvas-comment-1' 5000
        $noted = Agent canvas-comment $made.id 'Is this step needed?' --on pay
        Wait "canvas-comment-$($noted.id)" 5000
        Wait "canvas-comment-marker-$($noted.id)"
        if ((NameOf 'canvas-comments-toggle') -ne 'Comments, 2 open') { throw "The comments button says: $(NameOf 'canvas-comments-toggle')" }
        if ((NameOf 'sidebar-design') -ne 'Design, 1 page, 2 open comments') { throw "Design says: $(NameOf 'sidebar-design')" }
        $open = (Agent canvas-comments $made.id).comments
        if ($open.Count -ne 2 -or $open[0].text -ne 'Ask for the address before the payment' -or $open[1].node.text -ne 'Pay by card') { throw "The agent reads: $($open | ConvertTo-Json -Depth 5)" }
        Shot 'canvas-comments'
        Agent canvas-resolve $made.id 1 --reply 'Added an address step' | Out-Null
        Gone 'canvas-comment-1' 5000
        Invoke-Ui "canvas-comment-resolve-$($noted.id)"
        Wait 'canvas-comments-empty' 5000
        Gone "canvas-comment-marker-$($noted.id)"
        Invoke-Ui 'canvas-comments-resolved'
        Wait 'canvas-comment-reopen-1'
        if ((NameOf 'canvas-comment-1') -notmatch '^Resolved comment by You') { throw "The resolved comment says: $(NameOf 'canvas-comment-1')" }
        Invoke-Ui 'canvas-comment-reopen-1'
        Wait 'canvas-comment-resolve-1' 5000
        Shot 'canvas-comments-resolved'
        Invoke-Ui 'canvas-comments-toggle'
        # The panel's text box, not 'canvas-comments': that also matches the toggle's id, which stays.
        Gone 'canvas-comment-input'

        # Ctrl K finds it by the text of a node, from another tab.
        Keys 'ctrl+2'
        Keys 'ctrl+k'
        Wait 'search-palette'
        Ui focus 'search-field' | Out-Null
        Ui send-keys 'send receipt' --target 'search-field' --via send-input | Out-Null
        Wait "search-c-$($made.id)" 5000
        Invoke-Ui "search-c-$($made.id)"
        Gone 'search-palette'
        Wait 'canvas-node-mail'

        # The page menu counts what is on it; a page the agent deletes leaves Design empty again.
        Invoke-Ui 'canvas-title'
        Wait 'design-page-menu'
        if ((NameOf "canvas-card-$($made.id)") -ne 'Checkout flow, 5 items, 1 open comment') { throw "The page's row says: $(NameOf "canvas-card-$($made.id)")" }
        Shot 'design-pages' -Screen
        Keys 'esc'
        Gone 'design-page-menu'
        Agent canvas-delete $made.id --yes | Out-Null
        Wait 'canvas-empty' 5000
        Keys 'ctrl+2'
    }

    Step 'design: drawn in the app with Undo, moved to another page, then archived and deleted' {
        Keys 'ctrl+5'
        Wait 'canvas-empty'
        # The first thing drawn makes the first page; a new diagram is chosen, with its name ready to type.
        Invoke-Ui 'canvas-empty-flow'
        Gone 'canvas-empty'
        Wait 'canvas-text-input'
        Ui send-keys 'enter' --target 'canvas-text-input' --via send-input | Out-Null
        Gone 'canvas-text-input'
        $id = @(Agent canvases WEB)[0].id
        $diagram = @((Agent canvas $id).nodes)[0].id
        Wait "design-frame-$diagram"
        # The Shape tool and Enter: a box in the middle, with its text open.
        function Draw([string] $text) {
            Invoke-Ui 'canvas-tool-shape'
            Ui send-keys 'enter' --target 'canvas-focus' --via send-input | Out-Null
            Wait 'canvas-text-input'
            Set-UiValue 'canvas-text-input' $text
            Ui send-keys 'enter' --target 'canvas-text-input' --via send-input | Out-Null
            Gone 'canvas-text-input'
        }
        function Node([string] $text) { @((Agent canvas $id).nodes) | Where-Object { $_.text -eq $text } }
        Draw 'Start'
        if ((Node 'Start').group -ne $diagram) { throw "Start is not in the diagram: $(Node 'Start' | ConvertTo-Json -Depth 4)" }
        Draw 'Paid?'
        # The new box is the chosen one: its bar sets the kind and the color, Undo and Redo take them back and forth.
        Wait 'canvas-bar'
        Invoke-Ui 'canvas-shape'
        Invoke-Ui 'canvas-shape-diamond'
        Invoke-Ui 'canvas-color-teal'
        $paid = Node 'Paid?'
        if ($paid.color -ne 'teal' -or $paid.shape -ne 'diamond') { throw "The diamond is: $($paid | ConvertTo-Json -Depth 4)" }
        Invoke-Ui 'canvas-undo'
        if ((Node 'Paid?').color) { throw "Undo left the color: $((Node 'Paid?').color)" }
        Invoke-Ui 'canvas-redo'
        if ((Node 'Paid?').color -ne 'teal') { throw 'Redo did not set the color again' }
        Shot 'canvas-edited'
        # An agent draws an arrow between them; Delete takes the chosen node and its arrow, Undo brings both back.
        $folder = Split-Path $script:store
        $edges = Join-Path $folder 'canvas-edges.json'
        "[{`"from`":`"$((Node 'Start').id)`",`"to`":`"$($paid.id)`",`"label`":`"then`"}]" | Set-Content $edges -Encoding ascii
        Agent canvas-edit $id --add-edges "@$edges" | Out-Null
        Wait 'canvas-edge-label-e1' 5000
        Invoke-Ui 'canvas-delete'
        $now = Agent canvas $id
        if (@($now.nodes).Count -ne 2 -or @($now.edges).Count -ne 0) { throw "After Delete: $(@($now.nodes).Count) nodes, $(@($now.edges).Count) arrows" }
        Invoke-Ui 'canvas-undo'
        $now = Agent canvas $id
        if (@($now.nodes).Count -ne 3 -or @($now.edges).Count -ne 1 -or $now.edges[0].label -ne 'then') { throw "After Undo: $($now | ConvertTo-Json -Depth 5)" }

        # A second page; the diagram goes there from its menu, and the message takes it back.
        Invoke-Ui 'canvas-title'
        Invoke-Ui 'canvas-new'
        Wait 'canvas-empty'
        $second = @(Agent canvases WEB) | Where-Object id -ne $id
        if ($second.name -ne 'Page 2') { throw "The new page is called $($second.name)" }
        Keys 'ctrl+pageup'
        Wait "design-frame-$diagram"
        Ui click "design-frame-$diagram" --right | Out-Null
        Wait 'design-menu-duplicate'
        Shot 'design-menu' -Screen
        Invoke-Ui 'design-move-to'
        Invoke-Ui "design-move-to-$($second.id)"
        Wait 'canvas-moved'
        if (@((Agent canvas $second.id).nodes).Count -ne 3 -or @((Agent canvas $id).nodes).Count -ne 0) { throw 'The diagram did not go to the other page whole' }
        Invoke-Ui 'canvas-moved-undo'
        Wait "design-frame-$diagram" 5000
        if (@((Agent canvas $id).nodes).Count -ne 3) { throw 'Undo did not bring the diagram back' }

        # Archive both from the page menu, find them in the Archive, and delete them for good.
        Invoke-Ui 'canvas-title'
        foreach ($page in $id, $second.id) {
            Ui click "canvas-card-$page" --right | Out-Null
            Invoke-Ui "canvas-archive-$page"
            Gone "canvas-card-$page"
        }
        Invoke-Ui 'canvas-archived'
        Wait "canvas-restore-$id"
        Shot 'canvas-archived' -Screen
        foreach ($page in $id, $second.id) {
            Invoke-Ui "archived-delete-$page"
            Invoke-Ui 'confirmation-confirm'
            Gone "archived-row-$page"
        }
        Wait 'Nothing here' 5000
        if (@(Agent canvases WEB --archived).Count -ne 0) { throw 'A deleted page is still in the store' }
        Keys 'esc'
        Wait 'canvas-empty'
        Keys 'ctrl+2'
    }

    # Design with the prototype chosen, then Open in the bar under it. Tab chooses the page's first frame.
    function Open-Prototype {
        Keys 'ctrl+5'
        Wait 'canvas-focus'
        Ui send-keys 'esc tab' --target 'canvas-focus' --via send-input | Out-Null
        Invoke-Ui 'design-frame-open'
        Wait 'prototype-viewer'
    }

    Step 'prototypes: on a design page, one running, its widths, and its files' {
        # An agent saves one with the command; the tab's count and the list show it.
        $site = Join-Path $folder 'prototype'
        New-Item -ItemType Directory -Force -Path (Join-Path $site 'css') | Out-Null
        $utf8 = New-Object System.Text.UTF8Encoding $false
        [IO.File]::WriteAllText((Join-Path $site 'index.html'), '<!doctype html><html><head><meta charset="utf-8"><title>Checkout</title><link rel="stylesheet" href="css/site.css"></head><body><h1 id="title">Cart</h1><button id="next">Next</button><img src="https://example.com/outside.png" alt=""><script src="app.js"></script></body></html>', $utf8)
        [IO.File]::WriteAllText((Join-Path $site 'css/site.css'), 'body { font: 16px system-ui; margin: 24px; } button { padding: 8px 16px; }', $utf8)
        [IO.File]::WriteAllText((Join-Path $site 'app.js'), 'const steps = ["Cart", "Address", "Pay"]; let at = 0; document.getElementById("next").onclick = () => { at = (at + 1) % steps.length; document.getElementById("title").textContent = steps[at]; };', $utf8)
        $page = Agent canvas-add WEB 'Screens'
        $made = Agent prototype-add WEB 'Checkout flow' --folder $site --description 'Three steps to pay' --canvas $page.id
        if ($made.id -ne 'WEB-P1') { throw "prototype-add answered $($made | ConvertTo-Json -Compress)" }
        Invoke-Ui 'sidebar-design'
        $frame = "design-frame-$(@((Agent canvas $page.id).nodes)[0].id)"
        Wait $frame
        $says = NameOf $frame
        if ($says -ne 'Checkout flow, prototype, version 1, draft') { throw "The frame says: $says" }
        # The same one is in the Add prototype window (Ctrl+6), which says where it is.
        Keys 'ctrl+6'
        Wait 'prototype-card-1'
        $says = NameOf 'prototype-card-1'
        if ($says -ne 'WEB-P1 Checkout flow, Draft, On a page') { throw "The row says: $says" }
        Shot 'design-add-prototype' -Screen
        Keys 'esc'
        Gone 'prototype-card-1'
        # The page alone starts no web view: that waits for a prototype to be opened.
        $log = Join-Path $folder 'app.log'
        if ((Test-Path $log) -and (Select-String -Path $log -Pattern 'PROTOTYPE web view made' -Quiet)) { throw 'The page made a web view' }
        Shot 'design-prototype'

        Open-Prototype
        Wait 'prototype-web' 30000
        for ($try = 0; $try -lt 150 -and -not (Select-String -Path $log -Pattern 'PROTOTYPE opened' -Quiet); $try++) { Start-Sleep -Milliseconds 200 }
        if (-not (Select-String -Path $log -Pattern 'PROTOTYPE opened' -Quiet)) { throw 'The page did not load' }
        # The page asks for a picture on the network: refused, and the line under the bar says so.
        Wait 'prototype-notice-text'
        # All of winapp's lines: it breaks its output at 80 columns, and NameOf reads the first line of a name.
        $says = ((Ui get-property 'prototype-notice' --property Name) -join ' ') -replace '\s+', ' '
        if ($says -notmatch 'refused' -or $says -notmatch 'example\.com') { throw "The notice says: $says" }
        Shot 'prototype-page' -Screen
        foreach ($width in 'mobile', 'tablet', 'desktop') {
            Invoke-Ui "prototype-width-$width"
            Wait "prototype-width-$width"
            if ($width -eq 'mobile') { Shot 'prototype-mobile' -Screen }
        }
        # Code: the files of the version shown, as text.
        Invoke-Ui 'prototype-mode-code'
        Wait 'prototype-code'
        Wait 'prototype-file-css/site.css'
        Invoke-Ui 'prototype-file-app.js'
        Wait 'prototype-code-text'
        $says = NameOf 'prototype-code-text'
        if ($says -ne 'app.js') { throw "The code shown is: $says" }
        Shot 'prototype-code'
        Invoke-Ui 'prototype-mode-page'
        Gone 'prototype-code'

        # An agent saves a new version while the page is open: the old one stays until asked.
        [IO.File]::WriteAllText((Join-Path $site 'app.js'), 'document.getElementById("title").textContent = "Version two";', $utf8)
        $saved = Agent prototype-save WEB-P1 --folder $site --note 'One screen'
        if ($saved.version -ne 2) { throw "prototype-save answered $($saved | ConvertTo-Json -Compress)" }
        Wait 'prototype-notice-newer'
        # Compare goes back and forth between the two, and Done stays on the newest.
        Invoke-Ui 'prototype-notice-compare'
        Wait 'prototype-compare-1'
        Invoke-Ui 'prototype-compare-1'
        Shot 'prototype-compare' -Screen
        Invoke-Ui 'prototype-compare-done'
        Gone 'prototype-compare-1'
        $says = NameOf 'prototype-version'
        if ($says -notmatch 'Version 2') { throw "The page shows: $says" }
        Invoke-Ui 'prototype-reload'
        Invoke-Ui 'prototype-back'
        Wait 'canvas-focus'
        # A second open uses the web view that is there.
        Open-Prototype
        Start-Sleep -Milliseconds 1500
        if (@(Select-String -Path $log -Pattern 'PROTOTYPE web view made').Count -ne 1) { throw 'The web view was made more than once' }
        Invoke-Ui 'prototype-back'
        Wait 'canvas-focus'
        # How long the opens took, for the ticket's numbers.
        Select-String -Path $log -Pattern 'PROTOTYPE' | ForEach-Object { Write-Host "INFO $script:theme $($_.Line)" }

        # Ctrl K finds it by name from another page.
        Invoke-Ui 'sidebar-tab-overview'
        Keys 'ctrl+k'
        Wait 'search-palette'
        Ui focus 'search-field' | Out-Null
        Ui send-keys 'checkout' --target 'search-field' --via send-input | Out-Null
        Wait 'search-r-WEB-P1'
        Invoke-Ui 'search-r-WEB-P1'
        Wait 'prototype-viewer'
        Invoke-Ui 'prototype-back'
        Wait 'canvas-focus'
    }

    Step 'prototypes: comments, state, versions, errors, and a work item' {
        Open-Prototype
        # The picture the page asked the network for did not load: that is an error of the run, and the agent reads it.
        Wait 'prototype-errors'
        $read = Agent prototype WEB-P1
        if ("$($read.errors.messages)" -notmatch 'Could not load') { throw "The agent reads these errors: $($read.errors | ConvertTo-Json -Compress)" }
        Invoke-Ui 'prototype-errors'
        Wait 'prototype-errors-list'
        Shot 'prototype-errors' -Screen
        Keys 'esc'

        # A comment about the whole prototype, written in the side column. OB-63: it shows from the start in a wide window.
        Wait 'prototype-comments-pane'
        Wait 'prototype-comments-empty'
        Set-UiValue 'prototype-comment-text' 'The title should say Checkout'
        Invoke-Ui 'prototype-comment-add'
        Wait 'prototype-comment-1'
        $read = Agent prototype WEB-P1
        if (@($read.comments).Count -ne 1 -or $read.comments[0].text -ne 'The title should say Checkout') { throw "The agent reads: $($read.comments | ConvertTo-Json -Compress)" }
        # Comment: a click in the page presses nothing and places a pin on the element. With the keyboard: Tab, then Return.
        Invoke-Ui 'prototype-comment-mode'
        Start-Sleep -Milliseconds 400
        Shot 'prototype-comments' -Screen
        Keys 'tab'
        Keys 'enter'
        Wait 'prototype-comment-target'
        Ui send-keys 'Shorter' --target 'prototype-comment-text' --via send-input | Out-Null
        Ui send-keys 'enter' --target 'prototype-comment-text' --via send-input | Out-Null
        Wait 'prototype-comment-2'
        Wait 'prototype-comment-point-2'
        Shot 'prototype-pin' -Screen
        if (-not (Agent prototype WEB-P1).comments[1].selector) { throw 'The second comment is not on an element' }
        # Ask for these changes: the hand-off on the clipboard, and a draft again.
        Invoke-Ui 'prototype-ask'
        Start-Sleep -Milliseconds 600
        if ((Agent prototype WEB-P1).state -ne 'draft') { throw 'Asking for changes did not set the state to Draft' }
        if ((Get-Clipboard -Raw) -notmatch 'Shorter') { throw 'The copied text does not have the comment' }
        Agent prototype-resolve WEB-P1 2 --reply 'Shorter now' | Out-Null
        # The agent answers the comment; the app shows it resolved, with the reply.
        Agent prototype-resolve WEB-P1 1 --reply 'Renamed in version 3' | Out-Null
        Wait 'prototype-comments-resolved'
        Gone 'prototype-comment-resolve-1'
        Invoke-Ui 'prototype-comments-resolved'
        Wait 'prototype-comment-reopen-1'
        $says = NameOf 'prototype-comment-1'
        if ($says -notmatch 'resolved') { throw "The comment says: $says" }
        Keys 'ctrl+shift+c'
        Gone 'prototype-comments-pane'
        Invoke-Ui 'prototype-side-open'
        Wait 'prototype-comments-pane'

        # Versions: the one before, and back to the newest.
        Invoke-Ui 'prototype-version'
        Invoke-Ui 'prototype-version-1'
        Wait 'prototype-notice-newer'
        $says = NameOf 'prototype-version'
        if ($says -ne 'Version 1') { throw "The page shows: $says" }
        # Use this one makes the old version the newest, and Undo takes that back.
        Shot 'prototype-old-version' -Screen
        Invoke-Ui 'prototype-notice-use'
        Wait 'prototype-used-undo'
        if ((Agent prototype WEB-P1).version -ne 3) { throw 'Use this one made no version' }
        Invoke-Ui 'prototype-used-undo'
        Gone 'prototype-notice-use'
        if ((Agent prototype WEB-P1).version -ne 2) { throw 'Undo did not take the version back' }
        Invoke-Ui 'prototype-version'
        Invoke-Ui 'prototype-version-1'
        Invoke-Ui 'prototype-notice-newer'
        Gone 'prototype-notice-newer'

        # State: an agent may ask for a review; only the app approves.
        try { Agent prototype-edit WEB-P1 --state approved | Out-Null; $refused = $false } catch { $refused = $true }
        if (-not $refused) { throw 'The command approved a prototype' }
        Invoke-Ui 'prototype-state'
        Invoke-Ui 'prototype-state-approved'
        Start-Sleep -Milliseconds 600
        $says = NameOf 'prototype-state'
        if ($says -ne 'State: Approved') { throw "The state says: $says" }
        if ((Agent prototype WEB-P1).state -ne 'approved') { throw 'The store does not say approved' }
        Shot 'prototype-approved'

        # Its work item, from More.
        Invoke-Ui 'prototype-more'
        Invoke-Ui 'prototype-menu-link'
        Wait 'pick-filter'
        Shot 'prototype-link' -Screen
        Ui send-keys 'enter' --target 'pick-filter' --via send-input | Out-Null
        Wait 'prototype-task'
        if (-not (Agent prototype WEB-P1).task) { throw 'The prototype has no work item in the store' }
        # The work item shows its prototype under Links, and that opens it again.
        Invoke-Ui 'prototype-task'
        Wait 'panel-prototype-1'
        Shot 'panel-prototype'
        Invoke-Ui 'panel-prototype-1'
        Wait 'prototype-viewer'
        Gone 'task-panel'
        Invoke-Ui 'prototype-back'
        Wait 'canvas-focus'
    }

    Step 'prototypes: tweaks and variants' {
        # A step's variables end with it: the prototype's folder again.
        $site = Join-Path $folder 'prototype'
        $utf8 = New-Object System.Text.UTF8Encoding $false
        # Version 3 offers two knobs, and comes in two takes.
        [IO.File]::WriteAllText((Join-Path $site 'tweaks.json'), '[{"name":"Spacing","kind":"number","var":"--space","min":8,"max":48,"step":4,"unit":"px","value":24},{"name":"Dense","kind":"switch","var":"--dense"}]', $utf8)
        [IO.File]::WriteAllText((Join-Path $site 'css/site.css'), 'body { font: 16px system-ui; margin: var(--space, 24px); }', $utf8)
        $saved = Agent prototype-save WEB-P1 --folder $site --note 'With knobs'
        if ($saved.version -ne 3) { throw "prototype-save answered $($saved | ConvertTo-Json -Compress)" }
        [IO.File]::WriteAllText((Join-Path $site 'css/site.css'), 'body { font: 16px Georgia; margin: var(--space, 24px); }', $utf8)
        Agent prototype-save WEB-P1 --folder $site --variant B --note 'In a serif' | Out-Null
        # A new version of an approved prototype is in review again.
        if ((Agent prototype WEB-P1).state -ne 'review') { throw 'A new version left the prototype approved' }
        Open-Prototype
        Wait 'prototype-variant-B'
        Wait 'prototype-tweaks'
        Invoke-Ui 'prototype-tweaks'
        Wait 'prototype-tweaks-list'
        Wait 'prototype-tweak-Spacing'
        Shot 'prototype-tweaks' -Screen
        Invoke-Ui 'prototype-tweak-Dense'
        # The values are written once they rest.
        Start-Sleep -Milliseconds 1200
        # Where the knob was left is what the agent reads.
        $read = Agent prototype WEB-P1
        if ($read.tweaks.Dense -ne $true) { throw "The agent reads these tweaks: $($read.tweaks | ConvertTo-Json -Compress)" }
        # The other take, and going on with it.
        Invoke-Ui 'prototype-variant-B'
        Start-Sleep -Milliseconds 800
        $says = NameOf 'prototype-version'
        if ($says -ne 'Version 3, option B') { throw "The page shows: $says" }
        Invoke-Ui 'prototype-variant-pick'
        Start-Sleep -Milliseconds 600
        # OB-63: Approve B marks the option and approves it; the button is Reopen then.
        $read = Agent prototype WEB-P1
        if ($read.picked_variant -ne 'B' -or $read.state -ne 'approved') { throw 'Approve B did not mark the option and the state' }
        $says = NameOf 'prototype-variant-pick'
        if ($says -ne 'Reopen') { throw "The button after Approve says: $says" }
        Shot 'prototype-variant' -Screen
        Invoke-Ui 'prototype-variant-pick'
        Start-Sleep -Milliseconds 600
        if ((Agent prototype WEB-P1).state -ne 'review') { throw 'Reopen did not put it back in review' }
        Invoke-Ui 'prototype-comments'
        Invoke-Ui 'prototype-back'
        Wait 'canvas-focus'
    }

    Step 'prototypes: the frame''s picture, hand off, a work item from it, and a zip' {
        Open-Prototype
        # Opening it takes its picture for the frame: a small JPEG and a larger one in a cache folder.
        $pictures = Join-Path $folder 'PrototypePictures'
        for ($try = 0; $try -lt 50 -and -not (Get-ChildItem $pictures -Filter *.jpg -ErrorAction SilentlyContinue); $try++) { Start-Sleep -Milliseconds 200 }
        $picture = Get-ChildItem $pictures -Filter *.jpg -ErrorAction SilentlyContinue | Where-Object Name -notlike '*-large.jpg' | Select-Object -First 1
        if (-not $picture) { throw 'Opening the prototype took no picture for its frame' }
        if ($picture.Length -gt 30720) { throw "The small picture is $($picture.Length) bytes" }

        # Hand off: refused until the user approves, then the brief for building it.
        try { Agent prototype-handoff WEB-P1 | Out-Null; $refused = $false } catch { $refused = $true }
        if (-not $refused) { throw 'A prototype in review was handed off' }
        Invoke-Ui 'prototype-state'
        Invoke-Ui 'prototype-state-approved'
        Start-Sleep -Milliseconds 600
        $brief = Agent prototype-handoff WEB-P1
        if ($brief.version -ne 3 -or $brief.variant -ne 'B' -or $brief.tweaks.Dense -ne $true -or @($brief.files).Count -lt 3) {
            throw "The hand-off answered $($brief | ConvertTo-Json -Compress -Depth 4)"
        }
        Invoke-Ui 'prototype-more'
        Shot 'prototype-more' -Screen
        Keys 'esc'
        # OB-63: Hand off is the bar's button, as on a task.
        Invoke-Ui 'handoff-button'
        Wait 'handoff-panel'
        Keys 'esc'
        Gone 'handoff-panel'

        # Save as zip (the test's file picker answers), with the version's files in it.
        Invoke-Ui 'prototype-more'
        Invoke-Ui 'prototype-menu-zip'
        $zip = [IO.Path]::ChangeExtension($env:APP_PICK_FILE, '.zip')
        for ($try = 0; $try -lt 50 -and -not (Test-Path $zip); $try++) { Start-Sleep -Milliseconds 200 }
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $archive = [IO.Compression.ZipFile]::OpenRead($zip)
        try { $names = @($archive.Entries | ForEach-Object FullName) } finally { $archive.Dispose() }
        if ($names -notcontains 'index.html' -or $names -notcontains 'tweaks.json') { throw "The zip holds: $($names -join ', ')" }

        # New work item from this: the sheet opens about the prototype.
        Invoke-Ui 'prototype-more'
        Invoke-Ui 'prototype-menu-task'
        Wait 'task-sheet'
        Shot 'prototype-work-item' -Screen
        Keys 'ctrl+enter'
        Gone 'task-sheet'
        if (-not (@(Agent tasks WEB) | Where-Object title -eq 'Checkout flow')) { throw 'No work item was made from the prototype' }
        Invoke-Ui 'prototype-back'
        Wait 'canvas-focus'
        Shot 'design-with-picture'
    }

    Step 'search palette' {
        Keys 'ctrl+k'
        Wait 'search-palette'
        Ui focus 'search-field' | Out-Null
        Ui send-keys 'launch' --target 'search-field' --via send-input | Out-Null
        Start-Sleep -Milliseconds 600
        Shot 'search'
        # Only the commands after '>', which Ctrl+Shift+P types.
        Keys 'ctrl+shift+p'
        Wait 'search-a-new-task'
        Ui send-keys 'about tavlane' --target 'search-field' --via send-input | Out-Null
        Wait 'search-a-about'
        Shot 'search-commands'
        Ui focus 'search-field' | Out-Null
        Ui send-keys 'esc' --target 'search-field' --via send-input | Out-Null
        Gone 'search-palette'
        # OB-48: the title strip has no search box; the sidebar's Search button opens the same bar.
        Invoke-Ui 'sidebar-search'
        Wait 'search-field'
        Ui send-keys 'esc' --target 'search-field' --via send-input | Out-Null
        Gone 'search-palette'
    }

    Step 'theme editor' {
        Keys 'ctrl+shift+t'
        Wait 'theme-intensity'
        Wait 'theme-grain'
        Invoke-Ui 'theme-add'
        Wait 'theme-remove'
        # OB-51: the palettes are three tabs, No colour is always there, and the panel has
        # where the theme shows, Reset, and Done.
        Invoke-Ui 'theme-palette-soft'
        Wait 'theme-swatch-F4C2C2'
        Invoke-Ui 'theme-palette-bright'
        Wait 'theme-swatch-E5484D'
        Wait 'theme-palette-gray'
        Wait 'theme-no-color'
        Wait 'theme-mode-auto'
        Wait 'theme-scope-sidebar'
        Shot 'theme-editor'
        Invoke-Ui 'theme-reset'
        Wait 'theme-done'
        Keys 'esc'
        Gone 'theme-intensity'
        Keys 'ctrl+shift+t'
        Wait 'theme-done'
        Invoke-Ui 'theme-done'
        Gone 'theme-intensity'
    }

    Step 'icon picker' {
        Keys 'ctrl+alt+i'
        Invoke-Ui 'icon-tab-emoji'
        Wait 'icon-search'
        Shot 'icon-picker' -Screen
        Invoke-Ui 'icon-tab-image'
        Add-Type -AssemblyName System.Drawing
        $bitmap = New-Object Drawing.Bitmap(32, 16)
        try { $bitmap.Save($env:APP_PICK_FILE, [Drawing.Imaging.ImageFormat]::Png) }
        finally { $bitmap.Dispose() }
        Invoke-Ui 'icon-choose-image'
        Start-Sleep -Seconds 1
        $project = Agent projects | ForEach-Object { $_ } | Where-Object key -eq 'WEB'
        if (!$project.icon.StartsWith('data:image/png;base64,')) { throw 'PNG project icon was not saved' }
        Keys 'esc'
        Gone 'icon-search'
    }

    Step 'project settings' {
        Open-AppMenu 'project'
        Invoke-Ui 'command-project-settings'
        Wait 'project-settings-name'
        Shot 'project-settings'
        foreach ($section in 'columns', 'repository', 'agents', 'danger') {
            Invoke-Ui "project-settings-$section"
            Wait $(@{ columns = 'project-settings-add-column'; repository = 'project-repository-choose'; agents = 'project-copy-instructions'; danger = 'project-delete' }[$section])
            Shot "project-settings-$section"
        }
        Invoke-Ui 'project-delete'
        Wait 'project-delete-key'
        Shot 'project-delete'
        Keys 'esc'
        Gone 'project-delete-key'
        Invoke-Ui 'project-settings-columns'
        Invoke-Ui 'project-settings-add-column'
        Wait 'column-name'
        Set-UiValue 'column-name' 'Waiting'
        Invoke-Ui 'column-save'
        Wait 'column-edit-Waiting'
        # An empty column goes without a question.
        Invoke-Ui 'column-delete-Waiting'
        Gone 'column-edit-Waiting'
        Keys 'esc'
        Gone 'project-settings-add-column'
    }

    Step 'project list' {
        Keys 'ctrl+p'
        Wait 'project-list'
        Shot 'project-list' -Screen
        # The list has the keyboard on the open project: Alt with an arrow moves it a place and back.
        $before = @((Agent projects) | ForEach-Object key)
        Keys 'alt+down'
        Start-Sleep -Milliseconds 600
        if ("$(@((Agent projects) | ForEach-Object key))" -eq "$before") { throw 'Alt+Down did not move the project' }
        Keys 'alt+up'
        Start-Sleep -Milliseconds 600
        if ("$(@((Agent projects) | ForEach-Object key))" -ne "$before") { throw 'Alt+Up did not move the project back' }
        Keys 'esc'
        Gone 'project-list'
    }

    Step 'mark done, archive, and restore from the menus' {
        Keys 'ctrl+2'
        Wait 'board'
        Invoke-Ui 'card-WEB-6'
        Wait 'task-panel'
        Open-AppMenu 'task'
        Invoke-Ui 'command-mark-done'
        Start-Sleep -Seconds 1
        if ((Agent show WEB-6).status -ne 'done') { throw 'WEB-6 is not done' }
        Invoke-Ui 'card-WEB-6'
        Wait 'task-panel'
        Open-AppMenu 'task'
        Invoke-Ui 'command-archive-task'
        Gone 'card-WEB-6'
        $archived = Agent tasks WEB --archived
        if (-not (@($archived) | Where-Object { $_.id -eq 'WEB-6' })) { throw 'WEB-6 is not archived' }
        Open-AppMenu 'go'
        Invoke-Ui 'command-archived-items'
        Wait 'archived-items'
        Shot 'archived-items' -Screen
        # A click opens it for reading; Escape goes back to the list, and from there out of the page.
        Invoke-Ui 'archived-row-WEB-6'
        Wait 'archive-reader-restore'
        Shot 'archive-reader' -Screen
        Keys 'esc'
        Invoke-Ui 'archived-restore-WEB-6'
        Wait 'archive-restored'
        Gone 'archived-row-WEB-6'
        if ((Agent show WEB-6).archived) { throw 'WEB-6 is still archived' }
        Keys 'esc'
        Gone 'archived-items'
        Wait 'card-WEB-6'
    }

    Step 'rename a lane' {
        Invoke-Ui 'lane-menu-Review'
        Invoke-Ui 'lane-rename'
        Wait 'rename-lane-name'
        Set-UiValue 'rename-lane-name' 'QA'
        Shot 'rename-lane' -Screen
        Keys 'enter'
        Wait 'lane-QA'
        $lanes = (& $command --store $script:store tasks WEB --status QA 2>&1)
        if ($LASTEXITCODE -ne 0) { throw "QA lane not in the store: $lanes" }
    }

    Step 'filter by priority' {
        # OB-49: the bar has no count chip; the Filter button says how many filters are on.
        Keys 'ctrl+2'
        Invoke-Ui 'filters-button'
        Start-Sleep -Milliseconds 400
        Shot 'filter-menu' -Screen
        Click 'filter-priority'
        Wait 'filter-priority-urgent'
        Invoke-Ui 'filter-priority-urgent'
        Gone 'card-WEB-5'
        Wait 'card-WEB-4'
        # A second one from the bar under the views.
        Invoke-Ui 'filters-add'
        Click 'filter-priority'
        Wait 'filter-priority-low'
        Invoke-Ui 'filter-priority-low'
        Wait 'card-WEB-4'
        Wait 'card-WEB-6'
        # One chip per filter in use, and the count follows the filters.
        Wait 'filter-chip-priority-urgent'
        Wait 'filter-chip-priority-low'
        Shot 'board-filtered'
        Invoke-Ui 'filter-chip-remove-priority-low'
        Gone 'filter-chip-priority-low'
        Gone 'card-WEB-6'
        Wait 'filter-chip-priority-urgent'
        Invoke-Ui 'filters-clear-all'
        Gone 'filter-row'
        Wait 'card-WEB-5'
    }

    Step 'new module' {
        Open-AppMenu 'project'
        Invoke-Ui 'command-new-module'
        Wait 'module-editor'
        Set-UiValue 'module-name' 'Accessibility'
        Shot 'module-editor' -Screen
        Keys 'enter'
        Gone 'module-editor'
        Invoke-Ui 'sidebar-tab-modules'
        Wait 'module-card-Accessibility'
    }

    Step 'notes render Markdown with a working checklist' {
        Keys 'ctrl+2'
        Invoke-Ui 'card-WEB-7'
        Wait 'panel-notes'
        Shot 'notes-markdown'
        Invoke-Ui 'panel-close'
    }

    Step 'export and import a file' {
        $file = $env:APP_PICK_FILE
        Open-AppMenu 'file'
        Invoke-Ui 'command-export'
        Wait 'export-save'
        Shot 'export' -Screen
        Invoke-Ui 'export-save'
        Wait 'exported'
        if (-not (Test-Path $file)) { throw 'export wrote no file' }
        $json = Get-Content $file -Raw | ConvertFrom-Json
        if (-not $json.version) { throw 'export has no version' }
        Open-AppMenu 'file'
        Invoke-Ui 'command-import'
        Wait 'import-question'
        Shot 'import-question' -Screen
        Invoke-Ui 'Merge' --type Button
        Wait 'import-complete'
        Shot 'import-complete' -Screen
    }

    Step 'who made and finished a work item' {
        # The command's actor is the agent's name; the app shows its mark on the card, and its
        # name in the panel ("Claude" for a provider it knows, the name itself for one it doesn't).
        Keys 'ctrl+2'
        try {
            $env:TAVLANE_ACTOR = 'claude'
            $made = Agent add WEB 'Made by an agent' --top
            Wait "agents-$($made.id)"
            Invoke-Ui "card-$($made.id)"
            # OB-50: who made and finished it is in the opened History.
            Invoke-Ui 'panel-history-toggle'
            Ui wait-for 'panel-created-by' --value 'claude made' --contains --timeout 10000 | Out-Null
            $env:TAVLANE_ACTOR = 'my-bot'
            Agent done $made.id | Out-Null
            $shown = Agent show $made.id
            if ($shown.created_by -ne 'claude' -or $shown.completed_by -ne 'my-bot') { throw "show says created_by '$($shown.created_by)', completed_by '$($shown.completed_by)'" }
            $listed = @(Agent tasks WEB --completed-by my-bot)
            if ($listed.Count -ne 1 -or $listed[0].id -ne $made.id) { throw "tasks --completed-by listed $($listed.Count) items" }
            Ui wait-for 'panel-finished-by' --value 'my-bot' --contains --timeout 10000 | Out-Null
            Shot 'task-panel-agents'
            Wait 'history-actor'
            Shot 'task-history-agents'
            Invoke-Ui 'panel-close'
        } finally {
            Remove-Item Env:TAVLANE_ACTOR -ErrorAction SilentlyContinue
            # Leave the board as the next steps expect it.
            if ($made) { Agent delete $made.id --yes | Out-Null }
        }
    }

    Step 'new project' {
        Keys 'ctrl+shift+n'
        Wait 'new-project-name'
        Set-UiValue 'new-project-name' 'Garden'
        # OB-69: a page of its own. Nothing is saved without a name, and the reason stands under the field.
        Ui focus 'new-project-name' | Out-Null
        Ui send-keys 'ctrl+a' --target 'new-project-name' --via send-input | Out-Null
        Ui send-keys 'delete' --target 'new-project-name' --via send-input | Out-Null
        Invoke-Ui 'new-project-create'
        Wait 'new-project-problem'
        Set-UiValue 'new-project-name' 'Garden'
        Shot 'new-project'
        # A file is a choice: without one Create says so, and the empty board is chosen again.
        Invoke-Ui 'new-project-import'
        Wait 'new-project-choose'
        Invoke-Ui 'new-project-create'
        Wait 'new-project-problem'
        Shot 'new-project-import'
        Invoke-Ui 'new-project-empty'
        Gone 'new-project-choose'
        # Left and opened again: what was written is still there.
        Invoke-Ui 'new-project-cancel'
        Gone 'new-project-name'
        Keys 'ctrl+shift+n'
        Wait 'new-project-name'
        $kept = Ui get-property 'new-project-name' --property Value
        if ("$kept" -notmatch 'Garden') { throw "New project forgot what was written: $kept" }
        Invoke-Ui 'new-project-create'
        # The new project is the one the switcher names (its row is in the switcher's list since OB-48).
        Start-Sleep -Milliseconds 800
        $says = NameOf 'sidebar-project-switch'
        if ($says -notmatch 'Garden') { throw "The switcher says: $says" }
        $projects = Agent projects
        if (-not (@($projects) | Where-Object { $_.key -eq 'GARDE' })) { throw 'GARDE is not in the store' }
        Wait 'overview-access'
        Shot 'new-project-created'
        # The first agent that changes something in it is connected, and the card closes by itself.
        $env:TAVLANE_ACTOR = 'claude-code'
        try { Agent add GARDE 'Plant the beds' | Out-Null } finally { Remove-Item Env:TAVLANE_ACTOR -ErrorAction SilentlyContinue }
        Wait 'overview-access-connected'
        Gone 'overview-access' 8000
    }

    Step 'keyboard shortcuts cheat sheet' {
        Open-AppMenu
        Invoke-Ui 'command-shortcuts'
        Wait 'shortcuts-dialog'
        Shot 'shortcuts-dialog' -Screen
        Keys 'esc'
        Gone 'shortcuts-dialog'
    }

    Step 'text size' {
        # TAV-140: everything is drawn larger or smaller, and a right click's menu with it.
        Show-Project WEB
        Keys 'ctrl+2'
        foreach ($command in 'text-larger', 'text-larger', 'text-smaller', 'text-larger') {
            Open-AppMenu 'view'
            Invoke-Ui "command-$command"
            Start-Sleep -Milliseconds 400
        }
        Shot 'text-size-125'
        Ui click 'card-WEB-7' --right | Out-Null
        Wait 'task-menu-copy-id'
        Shot 'text-size-menu' -Screen
        Keys 'esc'
        Keys 'ctrl+,'
        Invoke-Ui 'settings-tab-appearance'
        Wait 'setting-text-size'
        if ((NameOf 'setting-text-size') -notmatch '125%') { throw "The setting says $(NameOf 'setting-text-size'), not 125%" }
        Invoke-Ui 'setting-text-size'
        Invoke-Ui 'setting-text-size-100'
        Start-Sleep -Milliseconds 500
        if ((NameOf 'setting-text-size') -notmatch '100%') { throw 'The text size did not go back to 100%' }
        Keys 'esc'
        Gone 'settings-search'
    }

    Step 'check for updates' {
        function Publish([string] $tag) {
            $files = "https://github.com/satyasootar/tavlane/releases/download/$tag"
            @{ tag_name = $tag; html_url = 'https://github.com/satyasootar/tavlane/releases'; assets = @(
                @{ name = 'Tavlane-windows-x64.zip'; browser_download_url = "$files/Tavlane-windows-x64.zip" },
                @{ name = 'Tavlane-windows-arm64.zip'; browser_download_url = "$files/Tavlane-windows-arm64.zip" }) } |
                ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $env:APP_UPDATE_FEED -Encoding utf8
        }
        # The answer is a card over the sidebar's bottom icons, never a dialog: nothing is dimmed, and the
        # page behind it still takes clicks.
        function Check { Open-AppMenu; Invoke-Ui 'command-check-updates' }
        function Answer([string] $id) { Invoke-Ui 'update-more'; Invoke-Ui $id; Gone 'update-available' }
        Publish 'v99.0.0'
        Check
        Wait 'update-available'
        Ui wait-for 'Version 99.0.0 is available' --type Text --timeout 10000 | Out-Null
        Ui wait-for 'Download' --type Button --timeout 10000 | Out-Null
        Wait 'update-install'
        Shot 'update-card' -Screen
        Answer 'update-later'
        # Asked for again from the menu, it shows again. The second answer hides what the app finds by
        # itself until the next launch; the menu still answers.
        Check
        Wait 'update-available'
        Answer 'update-hide'
        Check
        Wait 'update-available'
        Answer 'update-later'
        # Not newer than any build: CI builds are 0.0.0. A message says so and goes by itself (5 s).
        Publish 'v0.0.0'
        Check
        Wait 'update-current'
        Ui wait-for 'Tavlane is up to date' --type Text --timeout 10000 | Out-Null
        Shot 'update-current' -Screen
        Gone 'update-current' 15000
        # No answer to read: a message that stays, with the reason behind Details.
        Remove-Item -LiteralPath $env:APP_UPDATE_FEED
        Check
        Wait 'update-check-failed'
        Invoke-Ui 'toast-details'
        Wait 'toast-details-text'
        Shot 'message-details' -Screen
        Invoke-Ui 'toast-close'
        Gone 'update-check-failed'
        Publish 'v0.0.0'
    }

    Step 'settings' {
        # OB-67: a page of the main window; it was a window of its own.
        Open-AppMenu
        Invoke-Ui 'command-settings'
        Wait 'settings-search' 15000
        foreach ($tab in 'general', 'appearance', 'tasks', 'agents', 'data', 'about') {
            Invoke-Ui "settings-tab-$tab"
            Start-Sleep -Milliseconds 500
            Shot "settings-$tab"
        }
        Invoke-Ui 'settings-tab-agents'
        Invoke-Ui 'setting-test-claude'
        Wait 'setting-test-result' 15000
        Set-UiValue 'settings-search' 'backup'
        Wait 'settings-result-automaticBackups'
        Shot 'settings-search'
        Invoke-Ui 'settings-result-automaticBackups'
        Wait 'setting-backups'
        Set-UiValue 'settings-search' 'update'
        Wait 'settings-result-checkForUpdates'
        Invoke-Ui 'settings-result-checkForUpdates'
        Wait 'setting-check-updates'
        Invoke-Ui 'settings-tab-general'
        Keys 'esc'
        Gone 'settings-search'
    }

    Stop-Process -Id $script:appId -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 1
    if ($script:skipping) { throw "No step is named '$From'" }
}

if ($script:failures.Count -gt 0) {
    Write-Host "`n$($script:failures.Count) step(s) failed:`n  $($script:failures -join "`n  ")"
    exit 1
}
Write-Host "`nAll UI steps passed."
