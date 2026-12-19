$ErrorActionPreference = 'Stop'
$base = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$target = Join-Path $base 'build\native'
$source = Join-Path $base 'build\upstream'
New-Item -ItemType Directory -Path $source,$target -Force | Out-Null
$archive = Join-Path $source 'rnnoise-0.2.tar.gz'
if (!(Test-Path -LiteralPath $archive)) {
    Invoke-WebRequest 'https://github.com/xiph/rnnoise/releases/download/v0.2/rnnoise-0.2.tar.gz' -OutFile $archive
}
if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne '90FCE4B00B9FF24C08DBFE31B82FFD43BAE383D85C5535676D28B0A2B11C0D37') {
    throw 'RNNoise source checksum mismatch'
}
tar -xf $archive -C $source
if ($LASTEXITCODE) { throw 'Unable to unpack RNNoise' }
$root = Join-Path $source 'rnnoise-0.2'
Copy-Item -LiteralPath (Join-Path $root 'COPYING') -Destination (Join-Path $base 'licenses\RNNoise.txt')
$common = @('-std=gnu99','-O3','-fno-math-errno','-fno-strict-aliasing','-DWIN32','-DRNNOISE_BUILD','-DDLL_EXPORT','-DRNN_ENABLE_X86_RTCD','-DCPU_INFO_BY_ASM',"-I$root\include","-I$root\src")
Push-Location -LiteralPath $target
try {
    $sources = 'denoise','rnn','pitch','kiss_fft','celt_lpc','nnet','nnet_default','parse_lpcnet_weights','rnnoise_data','rnnoise_tables','x86/x86_dnn_map','x86/x86cpu'
    $units = foreach ($name in $sources) { Join-Path $root "src\$name.c" }
    gcc @common -c @units
    if ($LASTEXITCODE) { throw 'RNNoise build failed' }
    gcc @common -c '-msse4.1' "$root\src\x86\nnet_sse4_1.c"
    if ($LASTEXITCODE) { throw 'SSE4.1 build failed' }
    gcc @common -c -mavx -mfma -mavx2 "$root\src\x86\nnet_avx2.c"
    if ($LASTEXITCODE) { throw 'AVX2 build failed' }
    $objects = foreach ($unit in $units) { [IO.Path]::GetFileNameWithoutExtension($unit) + '.o' }
    gcc -shared -static-libgcc -s '-Wl,--no-insert-timestamp' -o umimic-rnnoise.dll @objects nnet_sse4_1.o nnet_avx2.o
    if ($LASTEXITCODE) { throw 'RNNoise linking failed' }
    Get-Item -LiteralPath 'umimic-rnnoise.dll' | Select-Object Name,Length
} finally { Pop-Location }
