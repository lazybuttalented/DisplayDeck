param([string]$Version, [switch]$PackOnly, [string]$SdkRoot)
if ($SdkRoot) {
    $env:DOTNET_ROOT = (Resolve-Path -LiteralPath $SdkRoot -ErrorAction Stop).Path
    $env:PATH = "$env:DOTNET_ROOT;$env:PATH"
}
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)
[void]([xml](Get-Content Installer/Wizard.xaml -Raw -Encoding UTF8))
if (!$Version) { $Version = ([xml](Get-Content DisplayDeck.csproj -Raw)).Project.PropertyGroup.Version }
if ($Version -notmatch '^\d+\.\d+\.\d+([+-][a-zA-Z0-9.-]+)?$') { throw 'Invalid version' }
function Invoke-DotNet {
    & dotnet @args
    if ($LASTEXITCODE) { throw "dotnet exited with $LASTEXITCODE" }
}
$out = (New-Item -ItemType Directory -Force artifacts).FullName
if (!$PackOnly) {
    $common = @('publish','DisplayDeck.csproj','-c','Release','-r','win-x64',"-p:Version=$Version",'-p:DebugType=None','-p:DebugSymbols=false','-warnaserror')
    Invoke-DotNet @common --self-contained false -o "$out/framework-dependent"
    Invoke-DotNet @common --self-contained true '-p:PublishSingleFile=true' '-p:IncludeNativeLibrariesForSelfExtract=true' '-p:EnableCompressionInSingleFile=true' -o "$out/portable"
}
$fx = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"
$sdk = (dotnet --list-sdks | Where-Object {$_ -match '^10\.'} | Select-Object -Last 1)
if ($sdk -notmatch '^(\S+) \[(.*)\]') {throw 'Requires .NET 10 SDK (x64)'}
$csc = "$($Matches[2])\$($Matches[1])\Roslyn\bincore\csc.dll"
$opts = @($csc,'/noconfig','/nostdlib','/nologo','/target:winexe','/platform:x64','/optimize+','/utf8output','/codepage:65001','/win32icon:Assets\displaydeck.ico','/warnaserror+')
foreach ($name in 'mscorlib','System','System.Core','System.Xml','System.Xaml','System.Windows.Forms','Microsoft.CSharp','WPF\PresentationFramework','WPF\PresentationCore','WPF\WindowsBase') {
    $opts += "/reference:$fx\$name.dll"
}
$files = 'DisplayDeck.exe','DisplayDeck.dll','DisplayDeck.runtimeconfig.json','DisplayDeck.deps.json'
$runtime = Get-Content "$out/framework-dependent/DisplayDeck.runtimeconfig.json" -Raw | ConvertFrom-Json
if ($runtime.runtimeOptions.tfm -ne 'net10.0') {throw 'Expected net10.0'}
$numeric = ($Version -split '[-+]')[0]
Set-Content "$out/BuildInfo.cs" ('[assembly:System.Reflection.AssemblyVersion("'+$numeric+'")][assembly:System.Reflection.AssemblyInformationalVersion("'+$Version+'")]') -Encoding ascii
$src = @('Installer/Package.cs',"$out/BuildInfo.cs")
$shared = @('/resource:Installer/Wizard.xaml,Wizard.xaml','/resource:Assets/displaydeck.ico,Icon.ico')
Invoke-DotNet @opts @src @shared Installer/Remove.cs /win32manifest:Installer/setup.manifest "/out:$out/Uninstall.exe"
$assets = @("/resource:$out/Uninstall.exe,Uninstall.exe","/resource:$out/portable/DisplayDeck.exe,Portable.exe",'/resource:LICENSE,LICENSE.txt')
foreach ($file in $files) { $assets += "/resource:$out/framework-dependent/$file,$file" }
$candidate = "$out/DisplayDeck-Setup-$([guid]::NewGuid().ToString('N')).exe"
try {
    Invoke-DotNet @opts @src @shared @assets Installer/Wizard.cs Installer/Deployment.cs /win32manifest:Installer/setup.manifest "/out:$candidate"
    foreach ($image in @("$out/Uninstall.exe",$candidate)) {
        $check = Start-Process -FilePath $image -ArgumentList '--verify' -WindowStyle Hidden -PassThru
        if (!$check.WaitForExit(30000)) {
            $check.Kill()
            throw 'Setup verification timed out'
        }
        if ($check.ExitCode -ne 0) { throw 'Setup failed to render. Previous installer retained.' }
    }
    [IO.File]::Move($candidate, "$out/DisplayDeck-Setup.exe", $true)
} finally {
    if (Test-Path -LiteralPath $candidate) { Remove-Item -LiteralPath $candidate }
}
Get-FileHash "$out/DisplayDeck-Setup.exe" | Format-List
