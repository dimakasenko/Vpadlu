[CmdletBinding()]
param([switch]$Network,[switch]$Artists,[switch]$Collection,[string]$AudioFile="build\rust-tools\long.mp3",[switch]$Likes,[switch]$Covers)
$ErrorActionPreference='Stop'
Push-Location (Resolve-Path "$PSScriptRoot/../..")
try{
    $exe=(Resolve-Path "artifacts/Native/Vpadlu.exe").Path
    $qa=(New-Item -ItemType Directory -Path "build/native-check-$([guid]::NewGuid().ToString('N').Substring(0,8))").FullName
    Write-Output $qa
    $jobs=@()
    function Start-PlayerCheck($name,$arguments,$checks,$fixture=$false){
        $dir=(New-Item -ItemType Directory -Path "$qa/$name").FullName
        if($fixture){Copy-Item 'tests/Fixtures/tone.mp3' "$dir/умрувмае - кара.mp3"}
        $process=Start-Process -FilePath $exe -ArgumentList $arguments -WindowStyle Hidden -WorkingDirectory $dir -PassThru
        [pscustomobject]@{Name=$name;Process=$process;Dir=$dir;Checks=$checks}
    }
    # Reuse a short PCM period at zero output volume to cover the WAV decoder,
    # automatic local repeat and mono-to-stereo routing independently of MP3.
    $waveFile=Join-Path $qa 'loop.wav'
    $writer=[IO.BinaryWriter]::new([IO.File]::Create($waveFile))
    try {
        $frames=44100
        $writer.Write([Text.Encoding]::ASCII.GetBytes('RIFF'))
        $writer.Write([int](36+2*$frames))
        $writer.Write([Text.Encoding]::ASCII.GetBytes('WAVEfmt '))
        $writer.Write([int]16)
        $writer.Write([int16]1)
        $writer.Write([int16]1)
        $writer.Write([int]44100)
        $writer.Write([int]88200)
        $writer.Write([int16]2)
        $writer.Write([int16]16)
        $writer.Write([Text.Encoding]::ASCII.GetBytes('data'))
        $writer.Write([int](2*$frames))
        for($i=0;$i -lt $frames;$i++){$writer.Write([int16](4800*[Math]::Sin(2*[Math]::PI*440*$i/44100)))}
    } finally {$writer.Dispose()}
    $jobs+=Start-PlayerCheck 'wav' @('--check',('"'+$waveFile+'"')) @{'check'='flags=31 ready=true play=true duration=1 .*speed=1.25 eq=SURROUND'}
    $jobs+=Start-PlayerCheck 'ui' @('--check-ui') @{'ui'='passed'}
    if (!(Test-Path $AudioFile)){$AudioFile='tests/Fixtures/tone.mp3'}
    $jobs+=Start-PlayerCheck 'audio' @('--check','--check-media',('"'+(Resolve-Path $AudioFile).Path+'"')) @{'check'='flags=31 ready=true play=true.*speed=1.25 eq=SURROUND';'media'='Ok\(\(\)\)'}
    if($Network){
        $jobs+=Start-PlayerCheck 'online' @('--check-online') @{'online'='covers=\d+ rows=[1-9]\d* ready=true playback=true .*eq=true flags=7\b'}
        $jobs+=Start-PlayerCheck 'genius' @('--check','--genius','"умрувмае - кара.mp3"') @{'lyrics'='lines=[1-9]\d* .*source=Genius .*matched=true'} $true
    }
    if($Likes -or $Covers){$jobs+=Start-PlayerCheck 'likes' @('--check-likes') @{'likes'='first=[1-9]\d* total=[1-9]\d+ found=true restored=true complete=true'}}
    if($Collection){$jobs+=Start-PlayerCheck 'collection' @('--check-collection') @{'collection'='likes=[1-9]\d* recommendations=[1-9]\d* queue=[1-9]\d* playing=true ready=true'}}
    if($Artists){$jobs+=Start-PlayerCheck 'artists' @('--check-artists') @{'artists'='passed'}}
    $fail=@()
    foreach($job in $jobs){
        $p=$job.Process
        $timeout=if($job.Name -in 'artists','likes'){180000}else{85000}
        if(!$p.WaitForExit($timeout)){$p.Kill();$fail+=$job.Name;continue}
        if($p.ExitCode -ne 0){$fail+=$job.Name}
        foreach($key in $job.Checks.Keys){
            $log=Get-Content -Raw -Path "$($job.Dir)/$key.log" -ErrorAction SilentlyContinue
            Write-Output "$key $log"
            if(!$log -or $log -notmatch $job.Checks[$key]){$fail+=$key}
        }
        Get-Content "$($job.Dir)/error.log" -ErrorAction SilentlyContinue
    }
    if($fail){throw "Player check failed ($($fail -join ', '))"}
    if($Covers){
        $dir = Join-Path $qa 'likes'
        $legacy = Join-Path $dir 'Data/Cloud/thumbnails.sqlite3'
        [IO.File]::WriteAllText($legacy, 'legacy cover cache')
        $check = Start-Process -FilePath $exe -ArgumentList '--check-ui','--check-covers' -WindowStyle Hidden -WorkingDirectory $dir -PassThru
        if(!$check.WaitForExit(70000)){$check.Kill(); throw 'Cover check timeout'}
        if($check.ExitCode -ne 0){throw 'Cover check failed'}
        if(Test-Path -LiteralPath $legacy){throw 'Cover cache persisted on disk'}
        Get-Content -LiteralPath (Join-Path $dir 'covers.log')
    }
}finally{Pop-Location}
