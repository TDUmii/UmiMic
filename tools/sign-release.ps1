param([switch]$Stage, [switch]$Initialize, [string]$KeyName = 'TDUmii.UmiMic.Release.v1')
$ErrorActionPreference = 'Stop'
$base = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$publicPath = Join-Path $base 'assets\update-public.txt'
$version = ([xml](Get-Content -Raw -LiteralPath (Join-Path $base 'Directory.Build.props'))).Project.PropertyGroup.Version
$output = if ($Stage) { Join-Path $base "build\stage-$version" } else { Join-Path $base 'release' }
if ($Initialize -and !(Test-Path -LiteralPath $publicPath) -and ![Security.Cryptography.CngKey]::Exists($KeyName)) {
    $options = [Security.Cryptography.CngKeyCreationParameters]::new()
    $options.KeyUsage = [Security.Cryptography.CngKeyUsages]::Signing
    $options.ExportPolicy = [Security.Cryptography.CngExportPolicies]::AllowExport
    $created = [Security.Cryptography.CngKey]::Create([Security.Cryptography.CngAlgorithm]::ECDsaP256, $KeyName, $options)
    $created.Dispose()
}
if (![Security.Cryptography.CngKey]::Exists($KeyName)) { throw 'The release signing key is unavailable on this Windows account.' }
$key = [Security.Cryptography.CngKey]::Open($KeyName)
$signer = [Security.Cryptography.ECDsaCng]::new($key)
try {
    $public = [Convert]::ToBase64String($signer.ExportSubjectPublicKeyInfo())
    if ($Initialize -and !(Test-Path -LiteralPath $publicPath)) {
        [IO.File]::WriteAllText($publicPath, $public + [Environment]::NewLine, [Text.Encoding]::ASCII)
    }
    if ((Get-Content -LiteralPath $publicPath -Raw).Trim() -cne $public) { throw 'Signing key does not match the public key in this build.' }
    if ($Initialize) { Write-Host 'Release key ready in the Windows user key store. Only the public key was written to assets.'; return }
    & (Join-Path $PSScriptRoot 'verify-release.ps1') -Stage:$Stage -PackagesOnly
    $packages = [ordered]@{}
    foreach ($flavor in 'lite','standalone') {
        $name = "UmiMic-$version-$flavor-win-x64.zip"
        $file = Get-Item -LiteralPath (Join-Path $output $name)
        $packages[$flavor] = [ordered]@{
            name = $name
            length = $file.Length
            sha256 = (Get-FileHash -LiteralPath $file.FullName).Hash
            executableSha256 = (Get-FileHash -LiteralPath (Join-Path $output "$flavor\UmiMic.exe")).Hash
        }
    }
    $payload = [ordered]@{ application = 'TDUmii/UmiMic'; version = $version; packages = $packages } | ConvertTo-Json -Depth 5 -Compress
    $bytes = [Text.Encoding]::UTF8.GetBytes($payload)
    $sig = $signer.SignData($bytes, [Security.Cryptography.HashAlgorithmName]::SHA256,
        [Security.Cryptography.DSASignatureFormat]::IeeeP1363FixedFieldConcatenation)
    $envelope = [ordered]@{ payload = [Convert]::ToBase64String($bytes); signature = [Convert]::ToBase64String($sig) }
    $path = Join-Path $output 'UmiMic-update.json'
    $envelope | ConvertTo-Json -Compress | Set-Content -LiteralPath $path -Encoding utf8NoBOM
    Write-Host "Signed manifest for Umi Mic $version"
} finally { $signer.Dispose(); $key.Dispose() }
