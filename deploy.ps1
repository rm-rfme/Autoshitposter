$ErrorActionPreference = "Stop"

$RemoteHost = "rmrfme.ru"
$RemoteUser = "root"
$RemoteDir  = "/root/shitpostbot-dev"
$ProjectName = "Rmrfme.Autoshitposter"

$ProjectDir = Split-Path -Parent $MyInvocation.MyCommand.Path

$ArchiveName   = "shitpostbot-deploy.tar.gz"
$LocalArchive  = Join-Path $env:TEMP $ArchiveName
$RemoteArchive = "/tmp/$ArchiveName"

function Write-Step($text) {
    Write-Host ""
    Write-Host "==> $text" -ForegroundColor Cyan
}

function Assert-Exists($path) {
    if (-not (Test-Path $path)) {
        throw "Required path not found: $path"
    }
}

Write-Step "Checking local files"
Assert-Exists (Join-Path $ProjectDir "docker-compose.yml")
Assert-Exists (Join-Path $ProjectDir "global.json")
Assert-Exists (Join-Path $ProjectDir "$ProjectName.sln")
Assert-Exists (Join-Path $ProjectDir $ProjectName)

if (Test-Path $LocalArchive) {
    Remove-Item $LocalArchive -Force
}

Write-Step "Building project archive"
$TarExe = "$env:SystemRoot\System32\tar.exe"
if (-not (Test-Path $TarExe)) { $TarExe = "tar" }
& $TarExe -C $ProjectDir -czf $LocalArchive "docker-compose.yml" "global.json" "$ProjectName.sln" ".env.example" $ProjectName
if ($LASTEXITCODE -ne 0) {
    throw "tar failed with exit code $LASTEXITCODE"
}

Write-Step "Uploading archive to server"
& scp $LocalArchive "${RemoteUser}@${RemoteHost}:${RemoteArchive}"
if ($LASTEXITCODE -ne 0) {
    throw "scp failed with exit code $LASTEXITCODE"
}

Write-Step "Running remote deploy"

# Только однострочные команды, без CRLF и heredoc
$cmds = @(
    "set -e"
    "echo '[remote] ensuring target directory exists'"
    "mkdir -p '$RemoteDir'"
    "if [ -f '$RemoteDir/docker-compose.yml' ]; then echo '[remote] stopping containers'; cd '$RemoteDir'; docker compose down || true; fi"
    "echo '[remote] cleaning old files but keeping .env'"
    "find '$RemoteDir' -mindepth 1 ! -name '.env' -exec rm -rf {} +"
    "echo '[remote] extracting new files'"
    "tar -xzf '$RemoteArchive' -C '$RemoteDir'"
    "if [ ! -f '$RemoteDir/.env' ] && [ -f '$RemoteDir/.env.example' ]; then echo '[remote] .env not found, creating from .env.example'; cp '$RemoteDir/.env.example' '$RemoteDir/.env'; fi"
    "echo '[remote] migrating old .env keys to new names (idempotent)'"
    "if [ -f '$RemoteDir/.env' ]; then sed -i 's/^BOT__OWNERID=/BOT__BOOTSTRAPOWNERID=/g' '$RemoteDir/.env'; sed -i 's/^BOT__TARGETCHANNELID=/BOT__BOOTSTRAPCHANNELID=/g' '$RemoteDir/.env'; sed -i '/^BOT__POSTFOOTER=/d' '$RemoteDir/.env'; fi"
    "echo '[remote] starting containers'"
    "cd '$RemoteDir' && docker compose up -d --build --force-recreate"
    "echo '[remote] cleanup temp archive'"
    "rm -f '$RemoteArchive'"
    "echo '[remote] done'"
)

$remoteCommand = ($cmds -join "; ")

& ssh "${RemoteUser}@${RemoteHost}" $remoteCommand
if ($LASTEXITCODE -ne 0) {
    throw "ssh failed with exit code $LASTEXITCODE"
}

Write-Step "Cleaning local temp files"
if (Test-Path $LocalArchive) {
    Remove-Item $LocalArchive -Force
}

Write-Step "Deploy completed"