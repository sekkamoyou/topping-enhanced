#Requires -Version 5.1
[CmdletBinding()]
param([Alias('DryRun')][switch]$CheckOnly, [string]$DotNet, [string]$ReleaseVersion)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$name = 'ToppingEnhanced-win-x64'
$dist = Join-Path $root 'dist'
$exe = 'ToppingEnhanced.App.exe'
$project = Join-Path $root 'app\src\ToppingEnhanced.App\ToppingEnhanced.App.csproj'
$files = @('setup.cmd', 'uninstall.cmd', 'README.txt', 'LICENSE', 'scripts\setup.ps1', 'scripts\uninstall.ps1',
    'scripts\deployment.ps1', 'scripts\rollback.ps1', 'scripts\setup-strings.ps1')

$numericVersion = $null
if ($PSBoundParameters.ContainsKey('ReleaseVersion')) {
    $part = '(?:0|[1-9][0-9]*)'
    if ($ReleaseVersion -cnotmatch "\A(?<base>$part\.$part\.$part)(?:-beta\.$part)?\z") {
        throw 'ReleaseVersion must be X.Y.Z or X.Y.Z-beta.N.'
    }
    $baseVersion = $Matches['base']
    [xml]$projectXml = [IO.File]::ReadAllText($project)
    $declaredVersions = $projectXml.SelectNodes('/Project/PropertyGroup/Version')
    if ($declaredVersions.Count -ne 1 -or $declaredVersions[0].InnerText.Trim() -cne $baseVersion) {
        throw "ReleaseVersion '$ReleaseVersion' does not match the mixer project version."
    }
    $numericVersion = "$baseVersion.0"
}

function Assert-ReleaseTree([string]$Path, [string[]]$Expected, [string[]]$Optional = @()) {
    $actual = @(Get-ChildItem -LiteralPath $Path -Recurse -Force | ForEach-Object {
        if ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected reparse point: $($_.FullName)" }
        $_.FullName.Substring($Path.Length + 1).Replace('\', '/')
    })
    if (Compare-Object @($Expected | Sort-Object) @($actual | Where-Object { $_ -notin $Optional } | Sort-Object)) {
        throw "Unexpected files or directories in $Path."
    }
}

function Assert-ReleaseZip([string]$Path, [string]$Folder, [string[]]$Expected) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($Path)
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $entries = @($archive.Entries | Where-Object Name)
        $names = @($entries | ForEach-Object { $_.FullName.Replace('\', '/') })
        if (Compare-Object @($Expected | Sort-Object) @($names | Sort-Object)) { throw 'Unexpected ZIP entries.' }
        foreach ($entry in $entries) {
            $stream = $entry.Open()
            try { $zipHash = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '') }
            finally { $stream.Dispose() }
            $path = Join-Path $Folder $entry.FullName
            if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -cne $zipHash) { throw "ZIP checksum mismatch: $($entry.FullName)." }
        }
    } finally { $archive.Dispose(); $sha.Dispose() }
}

function Assert-ScriptSyntax([string]$Path) {
    $errors = $null
    $tokens = $null
    $source = [IO.File]::ReadAllText($Path)
    [System.Management.Automation.PSParser]::Tokenize($source, [ref]$errors) | Out-Null
    if ($errors.Count) { throw ($errors | Out-String) }
    [System.Management.Automation.Language.Parser]::ParseInput($source, [ref]$tokens, [ref]$errors) | Out-Null
    if ($errors.Count) { throw ($errors | Out-String) }
}

Get-ChildItem -LiteralPath $PSScriptRoot -File -Filter *.ps1 | ForEach-Object { Assert-ScriptSyntax $_.FullName }

if ($CheckOnly) {
    Write-Host 'CheckOnly - Release scripts parsed successfully.'
    return
}

if (-not $DotNet) {
    $candidates = @((Get-Command dotnet.exe -ErrorAction SilentlyContinue).Source, (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'))
    $DotNet = $candidates | Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) -and (& $_ --list-sdks) } | Select-Object -First 1
}
if (-not $DotNet) { throw 'A .NET SDK is required to build the package. Pass its dotnet.exe with -DotNet.' }
$DotNet = (Resolve-Path -LiteralPath $DotNet).ProviderPath

$package = Join-Path $dist $name
$zip = Join-Path $dist "$name.zip"
$expectedFiles = @($exe) + @($files | ForEach-Object { $_.Replace('\', '/') })
$expectedPackage = $expectedFiles + 'scripts'
$expectedDist = @($name, "$name.zip") + @($expectedPackage | ForEach-Object { "$name/$_" })
if (Test-Path -LiteralPath $dist) {
    $distItem = Get-Item -LiteralPath $dist
    if ($distItem.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'dist is a reparse point.' }
    $existing = @(Get-ChildItem -LiteralPath $dist -Force)
    if ($existing.Count) {
        $added = @("$name/LICENSE", "$name/scripts/setup-strings.ps1")
        Assert-ReleaseTree $dist @($expectedDist | Where-Object { $_ -notin $added }) $added
    }
}
[IO.Directory]::CreateDirectory($dist) | Out-Null
$work = Join-Path $dist ('.package-' + [Guid]::NewGuid().ToString('N'))
$publish = Join-Path $work 'publish'
$staged = Join-Path $work $name
$stagedZip = Join-Path $work "$name.zip"
[IO.Directory]::CreateDirectory((Join-Path $staged 'scripts')) | Out-Null

try {
    Write-Host 'Publishing a framework-dependent single file. The .NET SDK restricts bundle compression to self-contained builds (NETSDK1176).'
    $publishArgs = @('-c', 'Release', '-r', 'win-x64', '--self-contained', 'false', '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=false', '-p:DebugType=None',
        '-p:DebugSymbols=false', '-o', $publish)
    if ($ReleaseVersion) {
        $publishArgs += @("-p:Version=$ReleaseVersion", "-p:InformationalVersion=$ReleaseVersion")
    }
    & $DotNet publish $project @publishArgs
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed (exit $LASTEXITCODE)." }

    Assert-ReleaseTree $publish @($exe)
    $binary = Get-Item -LiteralPath (Join-Path $publish $exe)
    if ($binary.Length -lt 100KB -or $binary.Length -gt 15MB) { throw "Unexpected executable size: $($binary.Length) bytes." }
    if ($ReleaseVersion -and ($binary.VersionInfo.ProductVersion -cne $ReleaseVersion -or
        $binary.VersionInfo.FileVersion -cne $numericVersion)) {
        throw "Expected product version '$ReleaseVersion' and file version '$numericVersion'. Found '$($binary.VersionInfo.ProductVersion)' and '$($binary.VersionInfo.FileVersion)'."
    }
    Copy-Item -LiteralPath $binary.FullName -Destination (Join-Path $staged $exe)
    foreach ($file in $files) { Copy-Item -LiteralPath (Join-Path $root $file) -Destination (Join-Path $staged $file) }
    Assert-ReleaseTree $staged $expectedPackage

    $smokeArgs = @{ FilePath=(Join-Path $staged $exe); ArgumentList=@('--package-smoke'); WorkingDirectory=$staged }
    $smoke = Start-Process @smokeArgs -PassThru -WindowStyle Hidden
    try {
        if (-not $smoke.WaitForExit(30000)) { $smoke.Kill(); throw 'Offline smoke test timed out.' }
        if ($smoke.ExitCode -ne 0) { throw "Offline smoke test failed (exit $($smoke.ExitCode))." }
    } finally { $smoke.Dispose() }

    Compress-Archive -Path (Join-Path $staged '*') -DestinationPath $stagedZip -CompressionLevel Optimal
    Assert-ReleaseZip $stagedZip $staged $expectedFiles
    $priorPackage = Join-Path $work 'previous-package'
    $priorZip = Join-Path $work 'previous.zip'
    $newPackage = $false
    $newZip = $false
    try {
        if (Test-Path -LiteralPath $package) { Move-Item -LiteralPath $package -Destination $priorPackage }
        if (Test-Path -LiteralPath $zip) { Move-Item -LiteralPath $zip -Destination $priorZip }
        Move-Item -LiteralPath $staged -Destination $package
        $newPackage = $true
        Move-Item -LiteralPath $stagedZip -Destination $zip
        $newZip = $true
    } catch {
        if ($newZip) { Move-Item -LiteralPath $zip -Destination $stagedZip }
        if ($newPackage) { Move-Item -LiteralPath $package -Destination $staged }
        if (Test-Path -LiteralPath $priorPackage) { Move-Item -LiteralPath $priorPackage -Destination $package }
        if (Test-Path -LiteralPath $priorZip) { Move-Item -LiteralPath $priorZip -Destination $zip }
        throw
    }
    Write-Host "Offline bilingual preview passed. EXE: $($binary.Length) bytes. ZIP: $((Get-Item -LiteralPath $zip).Length) bytes."
} finally {
    $resolved = [IO.Path]::GetFullPath($work)
    if ([IO.Path]::GetDirectoryName($resolved) -eq $dist -and [IO.Path]::GetFileName($resolved) -match '^\.package-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $resolved -Force -Recurse
    }
}
Assert-ReleaseTree $dist $expectedDist
