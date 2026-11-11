#!/bin/bash
set -e

echo "=========================================================="
echo "      DESPLIEGUE AUTOMÁTICO DE ARQUIS SIG EN AWS EC2      "
echo "=========================================================="

# 1. Comprobar privilegios de superusuario
if [ "$EUID" -ne 0 ]; then
    echo "[-] Por favor ejecute este script con sudo:"
    echo "    sudo bash deploy-ec2.sh"
    exit 1
fi

# 2. Instalar Docker y Docker Compose si no existen
if ! command -v docker &> /dev/null; then
    echo "[+] Docker no encontrado. Instalando Docker Engine..."
    curl -fsSL https://get.docker.com -o get-docker.sh
    sh get-docker.sh
    systemctl enable --now docker
    rm -f get-docker.sh
    echo "[✓] Docker instalado exitosamente."
fi

if ! docker compose version &> /dev/null; then
    echo "[+] Instalando plugin de Docker Compose..."
    apt-get update && apt-get install -y docker-compose-plugin || yum install -y docker-compose-plugin
fi

# 3. Detectar la IP Pública de la instancia EC2 (IMDSv2 o servicio externo)
echo "[+] Detectando IP Pública de la instancia EC2..."
TOKEN=$(curl -s -f -X PUT "http://169.254.169.254/latest/api/token" -H "X-aws-ec2-metadata-token-ttl-seconds: 60" 2>/dev/null || true)
if [ -n "$TOKEN" ]; then
    PUBLIC_IP=$(curl -s -f -H "X-aws-ec2-metadata-token: $TOKEN" http://169.254.169.254/latest/meta-data/public-ipv4 2>/dev/null || true)
fi

if [ -z "$PUBLIC_IP" ]; then
    PUBLIC_IP=$(curl -s -f https://api.ipify.org 2>/dev/null || curl -s -f https://ifconfig.me 2>/dev/null || echo "localhost")
fi
echo "[✓] IP Pública detectada: $PUBLIC_IP"

# 4. Configurar variables de entorno si no existen
if [ ! -f ".env" ]; then
    echo "[+] Creando archivo .env de producción..."
    GENERATED_PASS="ArquisProd$(openssl rand -hex 4)!2026"
    cat <<EOF > .env
DB_PASSWORD=$GENERATED_PASS
PUBLIC_IP=$PUBLIC_IP
EOF
    echo "[✓] Archivo .env configurado."
else
    echo "[✓] Archivo .env existente cargado."
fi

# 5. Generar archivo .env para la aplicación móvil
echo "[+] Generando configuración para la App Móvil Flutter..."
cat <<EOF > Movil/.env.production
API_URL=http://$PUBLIC_IP/api
API_URL_LOCAL=http://$PUBLIC_IP:5080/api
API_URL_ANDROID=http://$PUBLIC_IP/api
EOF
echo "[✓] Configuración móvil generada en Movil/.env.production."

# 6. Desplegar contenedores con Docker Compose
echo "[+] Construyendo y levantando contenedores en producción..."
docker compose -f docker-compose.prod.yml down --remove-orphans 2>/dev/null || true
docker compose -f docker-compose.prod.yml up -d --build

echo "=== Esperando inicialización de servicios y restauración de base de datos... ==="
sleep 15

# 7. Diagnóstico de salud
HEALTH_OK=false
for i in {1..30}; do
    STATUS=$(curl -s -o /dev/null -w "%{http_code}" http://localhost/health || true)
    if [ "$STATUS" = "200" ]; then
        HEALTH_OK=true
        break
    fi
    echo "Verificando disponibilidad de la API ($i/30)..."
    sleep 3
done

echo "=========================================================="
if [ "$HEALTH_OK" = true ]; then
    echo " [✓] ¡DESPLIEGUE EN PRODUCCIÓN COMPLETADO CON ÉXITO!      "
else
    echo " [!] Los contenedores están iniciando, espere unos segundos"
fi
echo "=========================================================="
echo "Acceso Web Principal:        http://$PUBLIC_IP/"
echo "API Backend / Swagger Docs:  http://$PUBLIC_IP/swagger"
echo "Healthcheck API:             http://$PUBLIC_IP/health"
echo "WebSockets Tracking:         ws://$PUBLIC_IP/hubs/tracking"
echo ""
echo "Credenciales Iniciales en Base de Datos de Producción:"
echo " - Administrador:  admin  / Admin123!"
echo " - Cortador:       Pedro  / Pedro123!"
echo " - Reconector:     Juan   / Juan123!"
echo "=========================================================="
