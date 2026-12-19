# Build the standalone Windows player from the same themes as the WPF reference.
[CmdletBinding()]
param([string] $Destination = 'artifacts/Native', [switch] $ReuseLayout)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../..").Path
Push-Location $root
try {
    if (Test-Path 'build/rust-tools/cargo/bin/cargo.exe') {
        $env:CARGO_HOME = "$root\build\rust-tools\cargo"
        $env:RUSTUP_HOME = "$root\build\rust-tools\rustup"
        $env:PATH = "$env:CARGO_HOME\bin;$env:PATH"
    }
    $target = (rustc -vV | Select-String '^host: ').Line.Substring(6)
    if ($target -notin 'x86_64-pc-windows-gnu','x86_64-pc-windows-msvc') {
        throw 'Use an x64 Windows Rust toolchain.'
    }
    if (!$ReuseLayout -or !(Test-Path build/native-design/Mono-1190-575.gz)) {
        dotnet run --project native/layout/Layout.csproj -c Release -- "$root\build\native-design"
        if ($LASTEXITCODE) {throw 'Could not compile XAML layout'}
    }
    $manifest = 'native/player/Cargo.toml'
    if ($target.EndsWith('-gnu')) {
        $bin = $env:VPADLU_LLVM
        if (!$bin) {
            $bin = (Get-ChildItem 'build/rust-tools/llvm-mingw-*/bin' -Directory | Select-Object -First 1).FullName
        }
        if (!$bin -or !(Test-Path "$bin/llvm-dlltool.exe")) {throw 'Set VPADLU_LLVM to the bin folder of LLVM-MinGW x64.'}
        $env:VPADLU_LLVM = $bin
        # Compile the bundled SQLite amalgamation with the same x64 toolchain.
        $env:CC_x86_64_pc_windows_gnu = "$bin\x86_64-w64-mingw32-clang.exe"
        $env:AR_x86_64_pc_windows_gnu = "$bin\llvm-ar.exe"
        $env:RUSTFLAGS = "-C dlltool=$bin\dlltool.exe"
        # Link this executable with LLD. Mixing GNU ld and llvm-dlltool
        # on this toolchain can produce a broken Windows import table.
        cargo rustc --manifest-path $manifest --release --locked -- -C linker="$bin\x86_64-w64-mingw32-clang.exe" -C link-self-contained=yes
    } else {
        cargo build --manifest-path $manifest --release --locked
    }
    if ($LASTEXITCODE) {throw 'Could not build native player'}
    $out = (New-Item -ItemType Directory -Force -Path $Destination).FullName
    [void][IO.Directory]::CreateDirectory("$out/Fonts")
    Copy-Item 'native/player/target/release/vpadlu.exe' "$out/Vpadlu.exe" -Force
    Copy-Item 'src/Fonts/*' "$out/Fonts" -Force
    Copy-Item 'src/Rust.LICENSE.txt','src/WebView2.LICENSE.txt','src/WebView2.NOTICE.txt' $out -Force
    if ($target.EndsWith('-gnu')) {
        $metadata = cargo metadata --format-version 1 --manifest-path $manifest --locked --offline --filter-platform $target | ConvertFrom-Json
        $package = $metadata.packages | Where-Object name -eq 'webview2-com-sys' | Select-Object -First 1
        $loader = Join-Path (Split-Path $package.manifest_path) 'x64/WebView2Loader.dll'
        Copy-Item -LiteralPath $loader -Destination $out -Force
    }
    Write-Output "$out\Vpadlu.exe"
} finally {Pop-Location}
