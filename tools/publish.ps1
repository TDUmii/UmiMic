param([switch]$Standalone, [switch]$RebuildNoise, [switch]$Stage)
$ErrorActionPreference = 'Stop'
$base = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Push-Location -LiteralPath $base
try {
    if ($RebuildNoise -or !(Test-Path -LiteralPath 'build\native\umimic-rnnoise.dll')) {
        & .\tools\build-noise.ps1
    }
    if (!(Test-Path -LiteralPath 'assets\UmiMic.ico')) { & .\tools\make-icon.ps1 }
    $version = ([xml](Get-Content -Raw 'Directory.Build.props')).Project.PropertyGroup.Version
    $label = if ($Standalone) { 'standalone' } else { 'lite' }
    $release = if ($Stage) { Join-Path $base "build\stage-$version" } else { Join-Path $base 'release' }
    $bundle = Join-Path $release $label
    $weights = (Get-FileHash -LiteralPath (Join-Path $base 'assets\silero-16k.bin')).Hash
    if ($weights -ne '6FD48975423337727420A3806EDF23A29AB96DC8F109E1B996216F45E7FD08DE') { throw 'Unexpected Silero VAD weights. Run tools/prepare-vad.py to regenerate.' }
    $selfContained = $Standalone.IsPresent.ToString().ToLowerInvariant()
    $useRtk = Get-Command rtk -ErrorAction SilentlyContinue
    function Invoke-MicBuild([string[]]$Parameters) {
        if ($useRtk) { rtk dotnet @Parameters } else { dotnet @Parameters }
        if ($LASTEXITCODE) { throw "Build step failed: $($Parameters[0])" }
    }
    Invoke-MicBuild @('build','UmiMic.sln','-c','Release')
    Invoke-MicBuild @('test','tests\UmiMic.Tests','-c','Release','--no-build')
    Invoke-MicBuild @('publish','src\UmiMic.App\UmiMic.App.csproj','-c','Release','-r','win-x64','--self-contained',$selfContained,
        '-p:PublishSingleFile=true','-p:IncludeNativeLibrariesForSelfExtract=true',"-p:EnableCompressionInSingleFile=$selfContained",
        '-p:PublishReadyToRun=false','-o',$bundle)
    $exe = Join-Path $bundle 'UmiMic.exe'
    if (!(Test-Path -LiteralPath $exe)) { throw 'UmiMic.exe missing' }
    $zip = Join-Path $release "UmiMic-$version-$label-win-x64.zip"
    Copy-Item -LiteralPath 'HUONG-DAN.txt' -Destination $bundle
    Copy-Item -LiteralPath 'licenses' -Destination $bundle -Recurse -Force
    Compress-Archive -LiteralPath $exe,(Join-Path $bundle 'HUONG-DAN.txt'),(Join-Path $bundle 'licenses') -DestinationPath $zip -CompressionLevel Optimal -Force
    foreach ($f in $exe, $zip) {
        $hash = (Get-FileHash -LiteralPath $f -Algorithm SHA256).Hash
        Write-Host "$hash  $f"
    }
} finally { Pop-Location }
