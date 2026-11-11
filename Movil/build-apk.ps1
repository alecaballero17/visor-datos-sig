param(
    [string]$ApiUrl = ""
)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

Write-Host "Restaurando dependencias Flutter..." -ForegroundColor Cyan
flutter pub get

if ($ApiUrl -ne "") {
    Write-Host "Compilando APK Release apuntando a: $ApiUrl" -ForegroundColor Green
    flutter build apk --release --dart-define=API_URL="$ApiUrl"
} else {
    Write-Host "Compilando APK Release con configuración predeterminada..." -ForegroundColor Yellow
    flutter build apk --release
}

$apkPath = "$PSScriptRoot\build\app\outputs\flutter-apk\app-release.apk"
if (Test-Path $apkPath) {
    Write-Host "APK generado exitosamente en: $apkPath" -ForegroundColor Green
}
