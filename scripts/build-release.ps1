$ErrorActionPreference = "Stop"

$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$AssetsDir = Join-Path $RepoRoot "assets"
$ServerPath = Join-Path $AssetsDir "scrcpy-server"
$ServerUrl = "https://github.com/Genymobile/scrcpy/releases/download/v5.2/scrcpy-server-v5.2"
$ExpectedServerSha256 = "24c077cb675b72adfa759e9d46a561585201a999fba172e196de85c71aae7e56"

$DistDir = Join-Path $RepoRoot "dist"
$AppPublishDir = Join-Path $DistDir "app"
$ZipPath = Join-Path $DistDir "ScrcpyClient-win-x64.zip"
$InstallerPublishDir = Join-Path $DistDir "installer"
$SetupExeDest = Join-Path $DistDir "ScrcpyCloneSetup.exe"
$SumsPath = Join-Path $DistDir "SHA256SUMS.txt"

New-Item -ItemType Directory -Force -Path $AssetsDir | Out-Null
$needDownload = $true
if (Test-Path $ServerPath) {
    $actual = (Get-FileHash -Algorithm SHA256 $ServerPath).Hash.ToLower()
    if ($actual -eq $ExpectedServerSha256) {
        $needDownload = $false
        Write-Host "[1/5] scrcpy-server v5.2 já verificado (SHA-256 OK)." -ForegroundColor Green
    }
}

if ($needDownload) {
    Write-Host "[1/5] Baixando scrcpy-server v5.2 oficial..." -ForegroundColor Cyan
    curl.exe -fsSL -o $ServerPath $ServerUrl
    $actual = (Get-FileHash -Algorithm SHA256 $ServerPath).Hash.ToLower()
    if ($actual -ne $ExpectedServerSha256) {
        throw "Falha na verificação SHA-256 do scrcpy-server! Esperado=$ExpectedServerSha256 Atual=$actual"
    }
    Write-Host "      SHA-256 verificado com sucesso." -ForegroundColor Green
}

Write-Host "[2/5] Executando testes unitários..." -ForegroundColor Cyan
Push-Location $RepoRoot
try {
    dotnet restore ScrcpyClient.sln
    dotnet test ScrcpyClient.sln -c Release --no-restore --verbosity minimal
    if ($LASTEXITCODE -ne 0) { throw "Testes unitários falharam." }

    if (Test-Path $DistDir) {
        Remove-Item -Recurse -Force $DistDir
    }
    New-Item -ItemType Directory -Force -Path $AppPublishDir, $InstallerPublishDir | Out-Null

    Write-Host "[3/5] Publicando ScrcpyClient.App (self-contained win-x64)..." -ForegroundColor Cyan
    dotnet publish "src\ScrcpyClient.App\ScrcpyClient.App.csproj" `
        -c Release `
        -r win-x64 `
        --self-contained true `
        -o $AppPublishDir
    if ($LASTEXITCODE -ne 0) { throw "Falha ao publicar ScrcpyClient.App." }

    $bundledServer = Join-Path $AppPublishDir "assets\scrcpy-server"
    New-Item -ItemType Directory -Force -Path (Split-Path $bundledServer) | Out-Null
    Copy-Item -Force $ServerPath $bundledServer

    Write-Host "      Compactando ScrcpyClient-win-x64.zip..." -ForegroundColor Cyan
    Compress-Archive -Path (Join-Path $AppPublishDir "*") -DestinationPath $ZipPath -Force

    Write-Host "[4/5] Publicando instalador ScrcpyCloneSetup.exe (single-file win-x64)..." -ForegroundColor Cyan
    dotnet publish "src\ScrcpyClient.Installer\ScrcpyClient.Installer.csproj" `
        -c Release `
        -r win-x64 `
        --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -o $InstallerPublishDir
    if ($LASTEXITCODE -ne 0) { throw "Falha ao publicar ScrcpyClient.Installer." }

    Copy-Item -Force (Join-Path $InstallerPublishDir "ScrcpyCloneSetup.exe") $SetupExeDest

    Write-Host "[5/5] Gerando SHA256SUMS.txt..." -ForegroundColor Cyan
    $zipHash = (Get-FileHash -Algorithm SHA256 $ZipPath).Hash.ToLower()
    $setupHash = (Get-FileHash -Algorithm SHA256 $SetupExeDest).Hash.ToLower()
    @(
        "$setupHash  ScrcpyCloneSetup.exe"
        "$zipHash  ScrcpyClient-win-x64.zip"
    ) | Set-Content -Path $SumsPath -Encoding ASCII

    Write-Host "`nArtefatos gerados com sucesso em $DistDir :" -ForegroundColor Green
    Get-Item $SetupExeDest, $ZipPath, $SumsPath | ForEach-Object {
        $mb = [Math]::Round($_.Length / 1MB, 2)
        Write-Host "  - $($_.Name) ($mb MB)"
    }
}
finally {
    Pop-Location
}
