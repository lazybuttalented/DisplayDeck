# Run in a fresh Windows PowerShell 5.1 STA process; no elevation or registry writes.
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
$app = New-Object System.Windows.Application
$check = Start-Process -FilePath (Resolve-Path artifacts/DisplayDeck-Setup.exe).Path -ArgumentList '--verify' -WindowStyle Hidden -PassThru -Wait
if ($check.ExitCode -ne 0) { throw 'Wizard startup failed' }
$asm = [Reflection.Assembly]::LoadFile((Resolve-Path artifacts/DisplayDeck-Setup.exe).Path)
$root = (New-Item -ItemType Directory "artifacts/test-$([guid]::NewGuid().ToString('N'))").FullName
$deploy = $asm.GetType('Deployment')
$flags = [Reflection.BindingFlags]'Static,NonPublic'
$culture = [Threading.Thread]::CurrentThread.CurrentUICulture
try {
    foreach ($lang in 'zh-CN','zh-TW','en-US','de-DE') {
        [Threading.Thread]::CurrentThread.CurrentUICulture = [Globalization.CultureInfo]::GetCultureInfo($lang)
        $localized = [Activator]::CreateInstance($asm.GetType('Wizard'),$true)
        $window = $localized.GetType().GetField('window','Instance,NonPublic').GetValue($localized)
        $caption = $window.FindName('PortableDesktop').Content
        $expected = if ($lang -like 'zh-*') { [string]::Concat([char[]](0x521b,0x5efa,0x684c,0x9762,0x5feb,0x6377,0x65b9,0x5f0f)) } else { 'Create a desktop shortcut' }
        if ($caption -ne $expected) { throw "Unexpected language for $lang $caption" }
        $localized.GetType().GetMethod('ShowCompletion',[Reflection.BindingFlags]'Instance,NonPublic').Invoke($localized,@($root))
        $expectedLaunch = if ($lang -like 'zh-*') { ([string][char]0x6253)+[char]0x5f00+' DisplayDeck' } else { 'Open DisplayDeck' }
        if ($window.FindName('Launch').Content -ne $expectedLaunch) {throw "Wrong launch label: $lang"}
        Write-Output "PASS: $lang"
    }
} finally { [Threading.Thread]::CurrentThread.CurrentUICulture = $culture }
$wizard = [Activator]::CreateInstance($asm.GetType('Wizard'),$true)
$w = $wizard.GetType().GetField('window','Instance,NonPublic').GetValue($wizard)
$w.ShowInTaskbar = $false
$w.ShowActivated = $false
$w.Left = -16000
$w.WindowStartupLocation = 'Manual'
$w.Show()
function Invoke-WizardButton($name) {
    $w.FindName($name).RaiseEvent((New-Object Windows.RoutedEventArgs ([Windows.Controls.Button]::ClickEvent)))
    $w.UpdateLayout()
}
function Save-WizardPage($mode) {
    $w.UpdateLayout()
    if ($w.FindName('Stage').IsVisible) {throw 'Page counter should be hidden'}
    $panel = $w.Content
    $bmp = New-Object Windows.Media.Imaging.RenderTargetBitmap ([int]$panel.ActualWidth),([int]$panel.ActualHeight),96,96,([Windows.Media.PixelFormats]::Pbgra32)
    $bmp.Render($panel)
    $png = New-Object Windows.Media.Imaging.PngBitmapEncoder
    $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp))
    $file = [IO.File]::Create("$root\$mode.png")
    try { $png.Save($file) } finally { $file.Dispose() }
    Write-Output "$root\$mode.png"
}
if (!$w.FindName('Welcome').IsVisible -or $w.FindName('Back').IsVisible) {throw 'Missing welcome'}
Save-WizardPage 'Welcome'
Invoke-WizardButton 'Go'
if (!$w.FindName('Modes').IsVisible -or $w.FindName('Options').IsVisible -or !$w.FindName('Regular').IsChecked) {throw 'Invalid layout page'}
$saveMode = $wizard.GetType().GetMethod('SaveInitialMode',[Reflection.BindingFlags]'Instance,NonPublic')
foreach($mode in 'Regular','Minimal'){
    $w.FindName($mode).IsChecked = $true
    $saveMode.Invoke($wizard,@("$root\prefs"))
    if ([IO.File]::ReadAllText("$root\prefs\DisplayDeck.initial-mode") -cne $mode.ToLowerInvariant()) {throw 'Mode did not persist'}
    Save-WizardPage $mode
}
Invoke-WizardButton 'Go'
if (!$w.FindName('Scopes').IsVisible -or !$w.FindName('Current').IsChecked) {throw 'Missing scope selection or default'}
Save-WizardPage 'Scopes'
Invoke-WizardButton 'Back'
if (!$w.FindName('Minimal').IsChecked -or !$w.FindName('Modes').IsVisible) {throw 'Lost selection'}
Invoke-WizardButton 'Back'
if (!$w.FindName('Welcome').IsVisible) {throw 'Back to welcome failed'}
Invoke-WizardButton 'Go'
Invoke-WizardButton 'Go'
foreach($mode in 'Current','Standard','Current','Portable'){
    $w.FindName($mode).IsChecked = $true
    Invoke-WizardButton 'Go'
    if (!$w.FindName('Options').IsVisible -or $w.FindName('Scopes').IsVisible) { throw 'Missing path page' }
    if ($w.FindName('PortableDesktop').IsVisible -ne ($mode -eq 'Portable')) { throw 'Wrong portable shortcut visibility' }
    if ($w.FindName('Desktop').IsVisible -ne ($mode -ne 'Portable')) { throw 'Wrong standard shortcut visibility' }
    if ($mode -eq 'Current' -and $testedCurrent) {
        if ($w.FindName('AppPath').Text -ne "$root\custom user" -or $w.FindName('Desktop').IsChecked) {throw 'User path or shortcut reset'}
    } else { Save-WizardPage $mode }
    if ($mode -eq 'Current') {
        $w.FindName('AppPath').Text = "$root\custom user"
        $w.FindName('Desktop').IsChecked = $false
        $testedCurrent = $true
    }
    if ($mode -eq 'Standard' -and $w.FindName('AppPath').Text -eq "$root\custom user") {throw 'Scope paths are shared'}
    if ($mode -ne 'Portable') { Invoke-WizardButton 'Back' }
}
$package = $asm.GetType('Package')
foreach($machine in $false,$true) {
    $hive = $package.GetMethod('Hive',$flags).Invoke($null,@($machine))
    $expectedHive = if ($machine) { 'HKEY_LOCAL_MACHINE' } else { 'HKEY_CURRENT_USER' }
    if ($hive.Name -ne $expectedHive) {throw 'Incorrect registry hive'}
    foreach ($desk in $false,$true) {
        $location = if ($desk) { if ($machine) {'CommonDesktopDirectory'} else {'DesktopDirectory'} } else { if ($machine) {'CommonPrograms'} else {'Programs'} }
        $path = $package.GetMethod('Link',$flags).Invoke($null,@($desk,$machine))
        if ($path -ne (Join-Path ([Environment]::GetFolderPath($location)) 'DisplayDeck.lnk')) {throw 'Incorrect shortcut path'}
    }
}
Write-Output 'PASS: welcome, navigation, current user, all users, portable, shortcut paths and registry scopes'
$complete = $wizard.GetType().GetMethod('ShowCompletion',[Reflection.BindingFlags]'Instance,NonPublic')
$complete.Invoke($wizard,@($root))
if ($w.FindName('Launch').IsVisible) {throw 'Portable completion unexpectedly offers launch'}
$w.Close()
$staged = (New-Item -ItemType Directory "$root\standard").FullName
$deploy.GetMethod('Stage',$flags).Invoke($null,@($staged,"$root\user data",$false))
foreach($name in 'DisplayDeck.exe','DisplayDeck.dll','DisplayDeck.runtimeconfig.json','DisplayDeck.deps.json','Uninstall.exe'){
    $src = if ($name -eq 'Uninstall.exe') { "artifacts/$name" } else { "artifacts/framework-dependent/$name" }
    if ((Get-FileHash $src).Hash -ne (Get-FileHash "$staged\$name").Hash) { throw "Wrong payload: $name" }
}
if ([IO.File]::ReadAllText("$staged\DisplayDeck.data-path") -ne "$root\user data") { throw 'Data path mismatch' }
$commit = $deploy.GetMethod('CommitFiles',$flags)
$stagedHash = (Get-FileHash "$staged\DisplayDeck.dll").Hash
$abort = [Action]{throw 'Simulated registration failure'}
try { $commit.Invoke($null,@($staged,'', $false,$true,$abort)); throw 'Rollback not triggered' }
catch [System.Management.Automation.MethodInvocationException] { if ($_.Exception.ToString() -notmatch 'Simulated registration failure') {throw} }
if ((Get-FileHash "$staged\DisplayDeck.dll").Hash -ne $stagedHash -or [IO.File]::ReadAllText("$staged\DisplayDeck.data-path") -ne "$root\user data") {throw 'Rollback failed'}
Write-Output 'PASS: simulated failed upgrade retained original files and data path'
$commit.Invoke($null,@($staged,'',$false,$true,[Action]{}))
if ([IO.File]::ReadAllText("$staged\DisplayDeck.data-path") -ne '') { throw 'Expected per-user default' }
$install = $deploy.GetMethod('Install',$flags)
$install.Invoke($null,@("$root\portable",'',$false,$true,$false))
if ((Get-FileHash "$root\portable\DisplayDeck.exe").Hash -ne (Get-FileHash artifacts/portable/DisplayDeck.exe).Hash) {throw 'Wrong portable image'}
$desktop = (New-Item -ItemType Directory "$root\test desktop").FullName
$shortcut = $asm.GetType('Package').GetMethod('PortableShortcut',$flags)
$shortcut.Invoke($null,@("$root\portable",$false,$desktop))
if (Get-ChildItem $desktop) { throw 'Unchecked option created shortcut' }
$shortcut.Invoke($null,@("$root\portable",$true,$desktop))
$path = "$desktop\DisplayDeck Portable.lnk"
if (!(Test-Path -LiteralPath $path)) { throw 'Missing portable shortcut' }
$shell = New-Object -ComObject WScript.Shell
$link = $shell.CreateShortcut($path)
if ($link.TargetPath -ne "$root\portable\DisplayDeck.exe" -or $link.WorkingDirectory -ne "$root\portable") {throw 'Incorrect shortcut target'}
$shortcut.Invoke($null,@("$root\portable",$true,$desktop))
if (@(Get-ChildItem $desktop).Count -ne 1) { throw 'Duplicate shortcut' }
$shortcut.Invoke($null,@("$root\standard",$true,$desktop))
if (!(Test-Path "$desktop\DisplayDeck Portable (2).lnk") -or $shell.CreateShortcut($path).TargetPath -ne "$root\portable\DisplayDeck.exe") {throw 'Replaced unrelated shortcut'}
Write-Output 'PASS: desktop shortcut opt-in, target, duplicate and collision handling'
try { $install.Invoke($null,@("$root\portable",'',$false,$true,$false)); throw 'Unexpected overwrite' }
catch [System.Management.Automation.MethodInvocationException] { if ($_.Exception.GetBaseException() -isnot [System.IO.IOException]) {throw} }
foreach ($file in @("$root\portable\DisplayDeck.exe","$staged\DisplayDeck.exe")){
    $info = New-Object Diagnostics.ProcessStartInfo $file,'--version'
    $info.UseShellExecute = $false
    $info.RedirectStandardOutput = $true
    if ($file -eq "$staged\DisplayDeck.exe" -and $env:DOTNET_ROOT) { $info.EnvironmentVariables['DOTNET_ROOT_X64']=$env:DOTNET_ROOT }
    else { $info.EnvironmentVariables['DOTNET_ROOT_X64']="$root\missing"; $info.EnvironmentVariables.Remove('DOTNET_ROOT') }
    $proc = [Diagnostics.Process]::Start($info)
    if (!$proc.WaitForExit(20000)) { throw "Startup timeout: $file" }
    $output = $proc.StandardOutput.ReadToEnd()
    if ($proc.ExitCode -or $output -notmatch '\.NET 10\.0\.') { throw "Failed startup: $file $output" }
    Write-Output $output
}
Write-Output 'PASS: wizard, embedded files, data marker, portable extraction, overwrite protection, startup'


$remove = [Reflection.Assembly]::LoadFile("$staged\Uninstall.exe")
$uninstallType = $remove.GetType('Remove')
$private = [Reflection.BindingFlags]'NonPublic,Instance'
$uninstaller = $uninstallType.GetConstructors($private)[0].Invoke(@($staged))
$dialog = $uninstallType.GetField('window',$private).GetValue($uninstaller)
$dialog.ShowActivated = $false
$dialog.ShowInTaskbar = $false
$dialog.WindowStartupLocation = 'Manual'
$dialog.Left = -16000
$dialog.Show()
$keep = $dialog.FindName('Keep')
if (!$keep.IsVisible -or $keep.IsChecked) { throw 'Wrong retention default' }
foreach ($page in 'Uninstall','Success') {
    if ($page -eq 'Success') {
        $keep.IsChecked = $true
        if (!$keep.IsChecked) { throw 'Retention not selectable' }
        $uninstallType.GetMethod('Complete',$private).Invoke($uninstaller,@($false))
        if (!$dialog.IsVisible -or !$dialog.FindName('Success').IsVisible -or $keep.IsVisible) {throw 'Completion page failed'}
    }
    $dialog.UpdateLayout()
    $panel = $dialog.Content
    $bmp = New-Object Windows.Media.Imaging.RenderTargetBitmap ([int]$panel.ActualWidth),([int]$panel.ActualHeight),96,96,([Windows.Media.PixelFormats]::Pbgra32)
    $bmp.Render($panel)
    $png = New-Object Windows.Media.Imaging.PngBitmapEncoder
    $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp))
    $file = [IO.File]::Create("$root\$page.png")
    try { $png.Save($file) } finally { $file.Dispose() }
    Write-Output "$root\$page.png"
}
$dialog.FindName('Go').RaiseEvent((New-Object Windows.RoutedEventArgs ([Windows.Controls.Button]::ClickEvent)))
if ($dialog.IsVisible) { throw 'Finish did not close the uninstaller' }
$testData = (New-Item -ItemType Directory "$root\user data").FullName
$files = 'settings.json','profiles.json','displaydeck.log','displaydeck.old.log','DisplayDeck.initial-mode','settings.corrupt-20261212-101000.json'
foreach ($name in $files) { [IO.File]::WriteAllText("$testData\$name","fixture") }
[IO.File]::WriteAllText("$testData\other.txt","preserve")
$clean = $uninstallType.GetMethod('CleanData',$flags)
$clean.Invoke($null,@($testData,$true))
if (@(Get-ChildItem $testData).Count -ne ($files.Count+1)) {throw 'Retention lost files'}
$clean.Invoke($null,@($testData,$false))
if (@(Get-ChildItem $testData).Count -ne 1 -or !(Test-Path "$testData\other.txt")) {throw 'Wrong data cleanup scope'}
Write-Output 'PASS: uninstall options, cleanup, persistent success page and Finish'
$signal = (New-Item -ItemType Directory "$root\exit check").FullName
Add-Type -TypeDefinition 'using System.Threading; using System.Diagnostics; public class ExitCheck {public static int Main() {using(var e = new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\DisplayDeck.Uninstall."+Process.GetCurrentProcess().Id)) {return e.WaitOne(15000) ? 0 : 1;}}}' -OutputAssembly "$signal\DisplayDeck.exe" -OutputType WindowsApplication
$proc = Start-Process -FilePath "$signal\DisplayDeck.exe" -WindowStyle Hidden -PassThru
$uninstallType.GetMethod('StopApp',$flags).Invoke($null,@($staged))
if ($proc.HasExited) {throw 'Wrong copy stopped'}
$uninstallType.GetMethod('StopApp',$flags).Invoke($null,@($signal))
if (!$proc.WaitForExit(5000) -or $proc.ExitCode -ne 0) {throw 'Application shutdown signal failed'}
Write-Output 'PASS: matching process exited, other copies unaffected'

[IO.File]::WriteAllText("$staged\profiles.json",'user-data')
$remove.GetType('Package').GetMethod('RemovePayload',$flags).Invoke($null,@($staged))
if ((Test-Path "$staged\DisplayDeck.exe") -or [IO.File]::ReadAllText("$staged\profiles.json") -ne 'user-data') { throw 'Uninstall scope mismatch' }
Write-Output 'PASS: uninstall file list preserved user data'

# Test cleanup on an isolated, already uninstalled copy with a locked wizard image.
$uninstallRoot = (New-Item -ItemType Directory "$root\DisplayDeck").FullName
$legacy = 'Remove-'+[guid]::NewGuid().ToString('N')+'.tmp'
[IO.File]::WriteAllText("$uninstallRoot\$legacy",'previous uninstall')
[IO.File]::WriteAllText("$uninstallRoot\temp.tmp",'temp')
$leftover = (New-Item -ItemType Directory "$uninstallRoot\.setup-$([guid]::NewGuid().ToString('N'))\previous" -Force).FullName
[IO.File]::WriteAllText("$leftover\DisplayDeck.dll",'partial upgrade')
[IO.File]::WriteAllText("$uninstallRoot\user.txt",'keep')
$uninstallType.GetMethod('CleanInstallTemps',$flags).Invoke($null,@($uninstallRoot))
if (@(Get-ChildItem -LiteralPath $uninstallRoot -Force).Count -ne 1 -or !(Test-Path "$uninstallRoot\user.txt")) {throw 'Incorrect install cleanup'}
Remove-Item -LiteralPath "$uninstallRoot\user.txt"
# Do not rename the executable while the CLR is still loading its entry point.
# Signal both boundaries so even a slow runner exercises the live-image case.
Add-Type -OutputAssembly "$uninstallRoot\Uninstall.exe" -OutputType WindowsApplication -TypeDefinition @"
using System.Threading;
public class WaitForClose {
    public static int Main(string[] args) {
        using (var ready = EventWaitHandle.OpenExisting(args[0]))
        using (var close = EventWaitHandle.OpenExisting(args[1])) {
            ready.Set();
            return close.WaitOne(60000) ? 0 : 1;
        }
    }
}
"@
$prefix = 'Local\DisplayDeck.Fixture.' + [guid]::NewGuid().ToString('N')
$ready = [Threading.EventWaitHandle]::new($false,'ManualReset',"$prefix.ready")
$close = [Threading.EventWaitHandle]::new($false,'ManualReset',"$prefix.close")
$waiting = $null
try {
    $waiting = Start-Process -FilePath "$uninstallRoot\Uninstall.exe" -ArgumentList "$prefix.ready","$prefix.close" -WorkingDirectory $root -WindowStyle Hidden -PassThru
    if (!$ready.WaitOne(30000)) { throw "Completion fixture did not start (PID $($waiting.Id), exited=$($waiting.HasExited))" }
    $detached = $uninstallType.GetMethod('DetachImage',$flags).Invoke($null,@($uninstallRoot,$root))
    if ((Test-Path -LiteralPath $uninstallRoot) -or $waiting.HasExited -or !(Test-Path -LiteralPath $detached)) {throw 'Failed to remove folder with active completion window'}
    $uninstallType.GetMethod('ReleaseImage',$flags).Invoke($null,@($detached,$waiting.Id))
    [void]$close.Set()
    if (!$waiting.WaitForExit(30000)) { throw "Completion fixture did not exit after close (PID $($waiting.Id))" }
    if ($waiting.ExitCode -ne 0) {throw "Completion fixture failed: $($waiting.ExitCode)"}
} finally {
    [void]$close.Set()
    if ($waiting) { $waiting.Dispose() }
    $close.Dispose()
    $ready.Dispose()
}
for($i=0; $i -lt 100 -and (Test-Path -LiteralPath $detached); $i++) {Start-Sleep -Milliseconds 100}
if (Test-Path -LiteralPath $detached) {throw 'Uninstaller image not deleted after closing'}
Write-Output 'PASS: legacy temp files, installation directory and active uninstaller removed without reboot'

# A disposable executable avoids taking the real app mutex or changing user settings.
$mock = (New-Item -ItemType Directory "$root\custom install").FullName
Add-Type -TypeDefinition 'public class LaunchCheck { public static void Main() { System.IO.File.WriteAllText(System.IO.Path.Combine(System.AppDomain.CurrentDomain.BaseDirectory, "started.txt"), System.Environment.CurrentDirectory); } }' -OutputAssembly "$mock\DisplayDeck.exe" -OutputType WindowsApplication
$standard = [Activator]::CreateInstance($asm.GetType('Wizard'),$true)
$view = $standard.GetType().GetField('window','Instance,NonPublic').GetValue($standard)
$view.ShowInTaskbar = $false
$view.ShowActivated = $false
$view.Opacity = 0
$view.Show()
if ($view.FindName('Launch').IsVisible) { throw 'Launch shown before installation' }
$complete.Invoke($standard,@($mock))
$view.UpdateLayout()
if (!$view.FindName('Launch').IsVisible -or !$view.FindName('Go').IsVisible) {throw 'Missing completion buttons'}
$view.FindName('Launch').RaiseEvent((New-Object Windows.RoutedEventArgs ([Windows.Controls.Button]::ClickEvent)))
for ($i=0; $i -lt 50 -and !(Test-Path "$mock\started.txt"); $i++) { Start-Sleep -Milliseconds 100 }
if ($view.IsVisible -or [IO.File]::ReadAllText("$mock\started.txt") -ne $mock) {throw 'Launch failed'}
Write-Output 'PASS: standard completion launched from selected path and closed the wizard'
