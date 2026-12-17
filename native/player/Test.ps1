[CmdletBinding()]
param([switch]$Network,[switch]$Artists,[string]$AudioFile="build\rust-tools\long.mp3")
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
    $jobs+=Start-PlayerCheck 'ui' @('--check-ui') @{'ui'='passed'}
    if (!(Test-Path $AudioFile)){$AudioFile='tests/Fixtures/tone.mp3'}
    $jobs+=Start-PlayerCheck 'audio' @('--check','--check-media',('"'+(Resolve-Path $AudioFile).Path+'"')) @{'check'='flags=31 ready=true play=true.*speed=1.25 eq=SURROUND';'media'='Ok\(\(\)\)'}
    if($Network){
        $jobs+=Start-PlayerCheck 'online' @('--check-online') @{'online'='covers=\d+ rows=[1-9]\d* ready=true playback=true .*eq=true flags=7\b'}
        $jobs+=Start-PlayerCheck 'genius' @('--check','--genius','"умрувмае - кара.mp3"') @{'lyrics'='lines=[1-9]\d* .*source=Genius .*matched=true'} $true
    }
    if($Artists){$jobs+=Start-PlayerCheck 'artists' @('--check-artists') @{'artists'='passed'}}
    $fail=@()
    foreach($job in $jobs){
        $p=$job.Process
        if(!$p.WaitForExit(75000)){$p.Kill();$fail+=$job.Name;continue}
        if($p.ExitCode -ne 0){$fail+=$job.Name}
        foreach($key in $job.Checks.Keys){
            $log=Get-Content -Raw -Path "$($job.Dir)/$key.log" -ErrorAction SilentlyContinue
            Write-Output "$key $log"
            if(!$log -or $log -notmatch $job.Checks[$key]){$fail+=$key}
        }
        Get-Content "$($job.Dir)/error.log" -ErrorAction SilentlyContinue
    }
    if($fail){throw "Player check failed ($($fail -join ', '))"}
}finally{Pop-Location}
