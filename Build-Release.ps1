param(
    [string] $Dotnet = 'dotnet',
    [string] $Destination = (Join-Path $PSScriptRoot 'release')
)

$ErrorActionPreference = 'Stop'
$destinationPath = (New-Item -ItemType Directory -Path $Destination -Force).FullName
$project = Join-Path $PSScriptRoot 'VelaVoice.csproj'
& $Dotnet publish $project -c Release -r win-x64 --self-contained true -o $destinationPath -p:DebugType=none -p:DebugSymbols=false
if ($LASTEXITCODE -ne 0) { throw 'Vela Voice could not be published.' }

Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'START-HERE.md') -Destination $destinationPath
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.md') -Destination $destinationPath
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LICENSE') -Destination $destinationPath

$packagesLine = & $Dotnet nuget locals global-packages --list | Select-Object -Last 1
$packagesPath = $packagesLine.Substring($packagesLine.IndexOf(':') + 1).Trim()
$dependencies = Get-Content -LiteralPath (Join-Path $destinationPath 'VelaVoice.deps.json') -Raw | ConvertFrom-Json
$runtimeVersion = ($dependencies.libraries.PSObject.Properties.Name |
    Where-Object { $_ -like '*Microsoft.NETCore.App.Runtime.win-x64/*' } |
    Select-Object -First 1).Split('/')[-1]
$wpfVersion = ($dependencies.libraries.PSObject.Properties.Name |
    Where-Object { $_ -like '*Microsoft.WindowsDesktop.App.Runtime.win-x64/*' } |
    Select-Object -First 1).Split('/')[-1]

Copy-Item -LiteralPath (Join-Path $packagesPath "microsoft.netcore.app.runtime.win-x64/$runtimeVersion/LICENSE.TXT") -Destination (Join-Path $destinationPath 'DOTNET-LICENSE.txt')
Copy-Item -LiteralPath (Join-Path $packagesPath "microsoft.netcore.app.runtime.win-x64/$runtimeVersion/THIRD-PARTY-NOTICES.TXT") -Destination (Join-Path $destinationPath 'DOTNET-NOTICES.txt')
Copy-Item -LiteralPath (Join-Path $packagesPath "microsoft.windowsdesktop.app.runtime.win-x64/$wpfVersion/LICENSE") -Destination (Join-Path $destinationPath 'WPF-LICENSE.txt')
$notices = @{
    (Join-Path $destinationPath 'WPF-NOTICES.txt') = "https://raw.githubusercontent.com/dotnet/wpf/v$wpfVersion/THIRD-PARTY-NOTICES.TXT"
    (Join-Path $destinationPath 'GRPC-LICENSE.txt') = 'https://raw.githubusercontent.com/grpc/grpc-dotnet/v2.85.0/LICENSE'
    (Join-Path $destinationPath 'PROTOBUF-LICENSE.txt') = 'https://raw.githubusercontent.com/protocolbuffers/protobuf/v36.2/LICENSE'
}
foreach ($notice in $notices.GetEnumerator()) {
    Invoke-WebRequest -Uri $notice.Value -OutFile $notice.Key
}
Copy-Item -LiteralPath (Join-Path $packagesPath 'naudio/2.2.1/license.txt') -Destination (Join-Path $destinationPath 'NAUDIO-LICENSE.txt')
Write-Output "Release folder: $destinationPath"
