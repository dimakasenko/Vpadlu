#requires -Version 7.0
param([string]$DestinationDirectory = (Join-Path $PSScriptRoot '../artifacts'))
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$output = Join-Path $root 'build/portable-publish'
$intermediate = Join-Path $root 'build/portable-obj'
$destination = [IO.Directory]::CreateDirectory([IO.Path]::GetFullPath($DestinationDirectory, $PWD.Path)).FullName
$archive = Join-Path $destination 'Vpadlu-Portable-win-x64.zip'

dotnet publish (Join-Path $root 'src/Vpadlu.csproj') -c Release -r win-x64 --self-contained true -p:VpadluPortable=true -o $output --artifacts-path $intermediate
if ($LASTEXITCODE -ne 0) { throw 'Portable build failed.' }

if (Test-Path -LiteralPath (Join-Path $output 'vpadlu_core.dll')) {
    throw 'The Rust library must be bundled in the portable executable.'
}

# Allowlist distributable files. Never package a whole directory that might
# contain Data, WebView2 cookies or a local test profile.
$entries = [ordered]@{
    'Vpadlu.exe' = Join-Path $output 'Vpadlu.exe'
    'README.txt' = Join-Path $PSScriptRoot 'README.txt'
}
foreach ($file in @('NAudio.LICENSE.txt','SoundTouch.LICENSE.txt','Lyrics.LICENSE.txt','Rust.LICENSE.txt','WebView2.LICENSE.txt','WebView2.NOTICE.txt')) {
    $entries["licenses/$file"] = Join-Path $root "src/$file"
}
foreach ($file in Get-ChildItem -LiteralPath (Join-Path $root 'src/Fonts') -File -Filter '*-OFL.txt') {
    $entries["licenses/$($file.Name)"] = $file.FullName
}
$assets = Get-Content -LiteralPath (Join-Path $intermediate 'obj/Vpadlu/project.assets.json') -Raw | ConvertFrom-Json -AsHashtable
$runtime = $assets.project.frameworks.Values.downloadDependencies
foreach ($id in @('Microsoft.NETCore.App.Runtime.win-x64','Microsoft.WindowsDesktop.App.Runtime.win-x64','System.Numerics.Tensors')) {
    $key = $assets.libraries.Keys | Where-Object { $_ -like "$id/*" } | Select-Object -First 1
    if ($key) {
        $relative = $assets.libraries[$key].path
    } else {
        $version = ($runtime | Where-Object name -eq $id).version.TrimStart('[').Split(',')[0]
        $relative = "$id/$version"
    }
    $directory = $assets.packageFolders.Keys | ForEach-Object { Join-Path $_ $relative } |
        Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -First 1
    $notices = Get-ChildItem -LiteralPath $directory -File | Where-Object { $_.Name -in @('LICENSE','LICENSE.TXT','THIRD-PARTY-NOTICES.TXT') }
    if (!$notices) { throw "Missing notices for $id" }
    foreach ($notice in $notices) { $entries["licenses/$id/$($notice.Name)"] = $notice.FullName }
}
$temporary = Join-Path $destination ("portable-" + [guid]::NewGuid() + ".tmp")
$zip = [IO.Compression.ZipFile]::Open($temporary, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($pair in $entries.GetEnumerator()) {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $pair.Value, $pair.Key, [IO.Compression.CompressionLevel]::Optimal)
    }
} finally { $zip.Dispose() }
[IO.File]::Move($temporary, $archive, $true)
Get-FileHash -LiteralPath $archive
