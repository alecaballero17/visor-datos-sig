param(
    [string]$ApiUrl = "https://apiarquis.gerlextech.com/api"
)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

Write-Host "=== Compilando APK Release de Arquis SIG ===" -ForegroundColor Cyan
Write-Host "URL Backend: $ApiUrl" -ForegroundColor Yellow

flutter pub get
flutter build apk --release --dart-define=API_URL="$ApiUrl"

$apkPath = "$PSScriptRoot\build\app\outputs\flutter-apk\app-release.apk"
if (Test-Path $apkPath) {
    Write-Host "=== APK generado con éxito ===" -ForegroundColor Green
    Write-Host "Ubicación: $apkPath" -ForegroundColor Green
}
