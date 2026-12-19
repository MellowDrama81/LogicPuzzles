<#
  Publishes each game in Release as one self-contained .exe (no .NET install needed to run it) and builds a per-user
  .msi installer for it into Installer\out.

      powershell -ExecutionPolicy Bypass -File Installer\build-installers.ps1                   # all five, version 1.0.0
      powershell -ExecutionPolicy Bypass -File Installer\build-installers.ps1 -Version 1.1.0 -Games Nand,Nor

  Needs the .NET 8 SDK and glslc (the Vulkan SDK), as any build does. WiX comes as a NuGet package
  (WixToolset.Sdk), restored on the first build. Raise -Version for a new release, so installing it replaces the
  old one.
#>
param(
    [string]$Version = "1.0.0",
    [string[]]$Games = @("Mux", "Demux", "Nand", "Nor", "NandCubed")
)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent

# each game's name as players see it, and the upgrade code that ties its versions together (never change these)
$info = @{
    Mux       = @{ Name = "MUX";             Upgrade = "4BD1DB4A-A3D1-4CE9-B7A0-95BC48E30544" }
    Demux     = @{ Name = "DEMUX";           Upgrade = "557897B6-97B0-4426-ACA5-6B7DB891D796" }
    Nand      = @{ Name = "NAND";            Upgrade = "982B37BD-E52C-442D-B0FE-6902D12949C3" }
    Nor       = @{ Name = "NOR";             Upgrade = "730467F5-B2F5-4BF3-8BB9-CDD33B14052F" }
    NandCubed = @{ Name = "NAND$([char]0xB3)"; Upgrade = "A614F991-0947-4233-9DDF-E4CE31909A6D" }
}

# a fixed GUID made from a name: per-user components hold a registry key path, which WiX can't give automatic GUIDs
function Get-NameGuid([string]$name) {
    $md5 = [System.Security.Cryptography.MD5]::Create()
    [guid]::new($md5.ComputeHash([System.Text.Encoding]::UTF8.GetBytes("LogicPuzzles/$name"))).ToString().ToUpper()
}

foreach ($game in $Games) {
    if (-not $info.ContainsKey($game)) { throw "Unknown game '$game'. Known: $($info.Keys -join ', ')" }
    $publish = Join-Path $root "Installer\obj\$game\publish"
    Write-Host "== ${game}: publishing" -ForegroundColor Cyan
    dotnet publish (Join-Path $root "$game\$game.csproj") -c Release -r win-x64 --self-contained `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none `
        -p:Version=$Version -o $publish --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "Publishing $game failed" }

    Write-Host "== ${game}: building the installer" -ForegroundColor Cyan
    dotnet build (Join-Path $PSScriptRoot "Installer.wixproj") -c Release --nologo -v quiet `
        "-p:Game=$game" "-p:ProductName=$($info[$game].Name)" "-p:UpgradeCode=$($info[$game].Upgrade)" `
        "-p:Version=$Version" "-p:ExePath=$(Join-Path $publish "$game.exe")" `
        "-p:ExeGuid=$(Get-NameGuid "$game/exe")" "-p:ShortcutGuid=$(Get-NameGuid "$game/shortcut")"
    if ($LASTEXITCODE -ne 0) { throw "Building the $game installer failed" }
}

Write-Host ""
Get-ChildItem (Join-Path $PSScriptRoot "out\*.msi") | ForEach-Object { "{0,-32} {1,6:N1} MB" -f $_.Name, ($_.Length / 1MB) }
