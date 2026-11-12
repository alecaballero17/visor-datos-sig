#!/bin/bash
set -e

PROD_API_URL="${1:-https://apiarquis.gerlextech.com/api}"

echo "=== Compilando APK Release de Arquis SIG ==="
echo "URL Backend: $PROD_API_URL"

flutter pub get
flutter build apk --release --dart-define=API_URL="$PROD_API_URL"

echo "=== APK generado con éxito ==="
echo "Ubicación: build/app/outputs/flutter-apk/app-release.apk"
