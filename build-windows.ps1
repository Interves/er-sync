$ErrorActionPreference='Stop'
$name = 'ErSync'
$help = (-join [char[]](0x4f7f,0x7528,0x8bf4,0x660e))+'.txt'
$root = Join-Path $PSScriptRoot 'dist/BlueberrySync/Windows'
$out = (New-Item -ItemType Directory -Force (Join-Path $root $name)).FullName
$source = Join-Path $PSScriptRoot 'desktop/bin/Release/net48'
& dotnet build (Join-Path $PSScriptRoot 'desktop/Berry.csproj') -c Release
if($LASTEXITCODE){throw 'Windows build failed'}
$files = @("$name.exe", "$name.exe.config", 'zxing.dll', 'zxing.presentation.dll')
foreach($file in $files){
    $src=Join-Path $source $file
    $dst=Join-Path $out $file
    # Leave identical files alone: a running instance may still have the DLLs mapped.
    if((Test-Path -LiteralPath $dst -PathType Leaf) -and (Get-FileHash -LiteralPath $src).Hash -eq (Get-FileHash -LiteralPath $dst).Hash){continue}
    Copy-Item -LiteralPath $src -Destination $out -Force
}
foreach($file in @('LICENSE','ZXing.Net.txt',$help)){Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $out -Force}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'desktop/README.md') -Destination $out -Force
# Explicit inclusion list: never archive any local settings or user files placed next to the EXE.
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.IO.Compression
$zip=Join-Path $root "$name-Windows.zip"
$stream=[IO.File]::Open($zip,[IO.FileMode]::Create)
try {
    $archive=[IO.Compression.ZipArchive]::new($stream,[IO.Compression.ZipArchiveMode]::Create,$true,[Text.Encoding]::UTF8)
    try {
        foreach($file in ($files+@('LICENSE','ZXing.Net.txt',$help,'README.md'))){
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,(Join-Path $out $file),"$name/$file")
        }
    } finally {$archive.Dispose()}
} finally {$stream.Dispose()}
Get-Item $zip | Select-Object FullName,Length
