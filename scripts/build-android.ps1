<#
.SYNOPSIS
  Builds the LunaStudy Android app (Release) and prints the path of the signed APK.

.DESCRIPTION
  Needs the .NET maui-android workload, the Android SDK and a newer JDK than 11. The APK is signed with the
  build tools' standard key on this PC. No key or password is kept in the repo.

.PARAMETER JavaSdkDirectory
  The JDK to build with. Default: the one in Android Studio.

.PARAMETER AndroidSdkDirectory
  The Android SDK. Default: the current user's.
#>
[CmdletBinding()]
param(
    [string]$JavaSdkDirectory = 'C:\Program Files\Android\Android Studio\jbr',
    [string]$AndroidSdkDirectory = "$env:LOCALAPPDATA\Android\Sdk"
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo 'src\LunaStudy.Android\LunaStudy.Android.csproj'
$apk = Join-Path $repo 'src\LunaStudy.Android\bin\Release\net10.0-android36.1\se.lundqwist.lunastudy-Signed.apk'

# So that an APK from an earlier build is never taken for this one.
if (Test-Path $apk) { Remove-Item -Force $apk }

dotnet build $project -c Release --nologo "-p:JavaSdkDirectory=$JavaSdkDirectory" "-p:AndroidSdkDirectory=$AndroidSdkDirectory"
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
if (-not (Test-Path $apk)) { throw "No signed APK at $apk" }

Write-Host ''
Write-Host "Done: $apk"
Write-Host ('  {0:N1} MB' -f ((Get-Item $apk).Length / 1MB))
