[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')][string] $Configuration = 'Release',
    [switch] $SkipBrowser,
    [switch] $Publish
)

$ErrorActionPreference = 'Stop'

function Invoke-DotnetCheck {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $args returned $LASTEXITCODE" }
}

Push-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
try {
    Invoke-DotnetCheck build ExposureClick-v2.sln -c $Configuration --nologo
    $output = "Build\$Configuration"
    if ($Publish) {
        $output = 'publish'
        Invoke-DotnetCheck publish MainClient\MainClient.csproj -c $Configuration --no-restore -o $output
    }
    $main = Get-ChildItem -LiteralPath $output -Filter '*.exe' -File | Select-Object -ExpandProperty FullName
    if (@($main).Count -ne 1) { throw 'Expected a single MainClient executable.' }
    $cef = (Resolve-Path -LiteralPath "$output\CefClient\CefClient.exe").Path
    $cefVersion = (Get-Item -LiteralPath "$output\CefClient\libcef.dll").VersionInfo.FileVersion
    $wrapperVersion = (Get-Item -LiteralPath "$output\CefClient\CefSharp.WinForms.dll").VersionInfo.FileVersion
    if ($cefVersion -notmatch '^135\.0\.22(?:\+|$)' -or $wrapperVersion -ne '135.0.220.0') {
        throw "Unexpected browser binaries. CEF $cefVersion, CefSharp $wrapperVersion"
    }
    Write-Host "CEF $cefVersion, CefSharp $wrapperVersion"
    $subprocess = (Resolve-Path -LiteralPath "$output\CefClient\CefSharp.BrowserSubprocess.exe").Path
    foreach ($path in @($main, $cef, $subprocess)) {
        $config = Get-Content -Raw -LiteralPath ([IO.Path]::ChangeExtension($path, '.runtimeconfig.json')) | ConvertFrom-Json
        if ($config.runtimeOptions.tfm -ne 'net10.0') { throw "Unexpected target runtime for $path" }
    }
    foreach ($project in 'MainClient.TaskManagement.Tests', 'MainClient.Logging.Tests', 'MainClient.ProcessManagement.Tests', 'MainClient.Wpf.Tests') {
        Invoke-DotnetCheck run --project "Tests\$project" -c $Configuration --no-build
    }
    Invoke-DotnetCheck run --project Tests\MainClient.Communication.Tests -c $Configuration --no-build -- $main
    Invoke-DotnetCheck run --project Tests\MainClient.Communication.Tests -c $Configuration --no-build -- --cache-buffer
    if (!$SkipBrowser) {
        Invoke-DotnetCheck run --project Tests\MainClient.Communication.Tests -c $Configuration --no-build -- --shared-cache $main
        Invoke-DotnetCheck run --project Tests\MainClient.Communication.Tests -c $Configuration --no-build -- --visible-exit $main
        Invoke-DotnetCheck run --project Tests\CefClient.Runtime.Tests -c $Configuration --no-build -- $cef
    }
}
finally {
    Pop-Location
}
