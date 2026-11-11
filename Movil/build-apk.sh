#!/bin/bash
set -e

PROD_API_URL="${1:-}"

if [ -z "$PROD_API_URL" ]; then
    echo "Uso: ./build-apk.sh <URL_API_PRODUCCION>"
    echo "Ejemplo: ./build-apk.sh http://54.210.10.20/api"
    echo "Compilando con valor por defecto de .env.production..."
fi

flutter pub get

if [ -n "$PROD_API_URL" ]; then
    flutter build apk --release --dart-define=API_URL="$PROD_API_URL"
else
    flutter build apk --release
fi

echo "APK generado en: build/app/outputs/flutter-apk/app-release.apk"
