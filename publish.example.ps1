param(
    [Parameter(Mandatory = $true)]
    [string]$Version
)

$ErrorActionPreference = "Stop"

$Registry = "registry.your.ts.net"
$Image = "sanctum-geoip"
$Repository = "$Registry/$Image"

Write-Host "Building $Image v$Version..." -ForegroundColor Cyan

docker build --platform linux/amd64 `
    -t "${Repository}:${Version}" `
    -t "${Repository}:latest" `
    .

if ($LASTEXITCODE -ne 0) {
    throw "Docker build failed."
}

Write-Host "Publishing versioned image..." -ForegroundColor Yellow

docker push "${Repository}:${Version}"

if ($LASTEXITCODE -ne 0) {
    throw "Versioned image push failed."
}

Write-Host "Publishing latest image..." -ForegroundColor Yellow

docker push "${Repository}:latest"

if ($LASTEXITCODE -ne 0) {
    throw "Latest image push failed."
}

Write-Host "Successfully published $Image v$Version!" `
    -ForegroundColor Green