$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$compiler = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $compiler)) {
  $compiler = "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe"
}

if (-not (Test-Path $compiler)) {
  throw "Could not find the .NET Framework C# compiler."
}

$outDir = Join-Path $root "dist"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

function Build-WinExe {
  param(
    [string]$Source,
    [string]$Output,
    [string]$Name
  )

  & $compiler `
    /nologo `
    /target:winexe `
    /platform:anycpu `
    /out:$Output `
    /reference:System.dll `
    /reference:System.Core.dll `
    /reference:System.Drawing.dll `
    /reference:System.Windows.Forms.dll `
    $Source

  if ($LASTEXITCODE -ne 0) {
    throw "$Name build failed."
  }

  Write-Host "Built $Name"
}

Build-WinExe `
  -Source "$root\helper\RemoteAssistHostHelper.cs" `
  -Output "$outDir\RemoteAssistHostHelper.exe" `
  -Name "dist\RemoteAssistHostHelper.exe"

Build-WinExe `
  -Source "$root\helper\RemoteAssistHost.cs" `
  -Output "$outDir\RemoteAssistHost.exe" `
  -Name "dist\RemoteAssistHost.exe"
