# Guía Completa de Despliegue en Producción - AWS EC2

Este documento detalla la arquitectura, preparación y pasos para poner en marcha el sistema **Arquis SIG** (Backend, Base de Datos con datos completos, Frontend Web y App Móvil) en una instancia **AWS EC2**.

---

## 1. Arquitectura de Producción en EC2

El despliegue está 100% orquestado con **Docker Compose** y un proxy inverso **Nginx** de alto rendimiento:

```
                                    ┌────────────────────────────────────────────────────────┐
                                    │                     AWS EC2                            │
                                    │                                                        │
 Internet / Clientes               │  Puerto 80 / 443                                       │
────────────────────► [ Nginx ] ───┼─► /api/*         ──► [ Backend:5080 (.NET 10) ]         │
  - Navegador Web                   │  ► /hubs/* (WS)  ──► [ SignalR Tracking ]               │
  - App Móvil Flutter               │  ► /health       ──► [ Healthcheck ]                    │
                                    │  ► /_blazor (WS) ──► [ Frontend:5180 (Blazor Server) ]  │
                                    │  ► /*            ──► [ Frontend:5180 (Web UI) ]         │
                                    │                                 │                      │
                                    │                                 ▼                      │
                                    │                      [ SQL Server 2022 ]               │
                                    │                       (VisorDatosSIG)                  │
                                    │                    (6.271 conexiones,                  │
                                    │                     15.281 lotes catastrales)          │
                                    └────────────────────────────────────────────────────────┘
```

---

## 2. Requisitos de la Instancia AWS EC2

- **Tipo de Instancia Recomendado:** `t3.medium` (2 vCPU, 4 GiB RAM) o superior (`t3.large`).
  > **Nota de Memoria:** SQL Server para Linux requiere un mínimo de 2 GB de RAM dedicados para inicializarse adecuadamente.
- **Sistema Operativo:** Ubuntu Server 22.04 LTS / 24.04 LTS (o Amazon Linux 2023).
- **Almacenamiento (EBS):** 25 GB GP3 mínimo.
- **Security Group (Reglas de Entrada / Inbound Rules):**

| Tipo | Protocolo | Rango de Puertos | Origen | Descripción |
| :--- | :--- | :--- | :--- | :--- |
| **SSH** | TCP | `22` | `Mi IP` (o restringido) | Acceso administrativo seguro por consola |
| **HTTP** | TCP | `80` | `0.0.0.0/0` | Acceso a Web, API REST y WebSockets |
| **HTTPS** | TCP | `443` | `0.0.0.0/0` | Acceso seguro con certificado SSL (opcional) |
| **Custom TCP** | TCP | `5080` | `Opcional` | Acceso directo a API (generalmente no necesario gracias a Nginx) |

---

## 3. Despliegue en 1 Solo Comando (Turn-Key)

Una vez creada y conectada su instancia EC2 vía SSH:

```bash
# 1. Clonar el repositorio
git clone <URL_DE_SU_REPOSITORIO> proyecto_final
cd proyecto_final

# 2. Ejecutar el script automatizado de despliegue
sudo bash deploy-ec2.sh
```

### ¿Qué hace automáticamente `deploy-ec2.sh`?
1. Detecta si Docker y Docker Compose están instalados; si no, los instala y configura los servicios del sistema.
2. Consulta el servicio de metadatos de AWS (**IMDSv2**) para detectar automáticamente la **IP Pública** de la instancia EC2.
3. Genera contraseñas criptográficas seguras para SQL Server y configura `.env`.
4. Levanta el contenedor de base de datos **SQL Server 2022**.
5. Ejecuta el servicio `arquis-db-init` que restaura automáticamente la copia con datos reales: `02_BaseDatos/VisorDatosSIG_Produccion.bak`.
6. Compila los contenedores de producción para el **Backend (.NET 10)** y el **Frontend (Blazor)**.
7. Inicializa el proxy inverso **Nginx** en el puerto 80 con soporte para WebSockets (`_blazor` y `/hubs/tracking`).
8. Genera el archivo de configuración para la app móvil `Movil/.env.production` con la IP pública asignada.

---

## 4. Base de Datos en Producción: Datos Reales

El archivo `02_BaseDatos/VisorDatosSIG_Produccion.bak` (15.36 MB) está incorporado en el despliegue y contiene:
- **6.271 Códigos Fijos** (conexiones de agua domiciliarias con geometría geoespacial y estado).
- **15.281 Lotes Catastrales** poligonales vinculados.
- **863 Manzanas** urbanas y unidades vecinales.
- **578 Vías** de la red de calles y avenidas utilizadas por el algoritmo de ruteo **Dijkstra**.
- **Usuarios y Roles Preconfigurados** con contraseñas en hash PBKDF2:

| Usuario | Contraseña | Rol en Producción |
| :--- | :--- | :--- |
| `admin` | `Admin123!` | Administrador General (Control Total y Despacho) |
| `Pedro` | `Pedro123!` | Cortador (Operaciones de Campo) |
| `Juan` | `Juan123!` | Reconector / Lecturador |

---

## 5. Preparación de la Aplicación Móvil (Flutter)

La app móvil se comunica con el servidor en producción a través de la API REST y WebSockets para telemetría GPS.

### Opción A: Compilación en la Nube con GitHub Actions (Recomendada)
1. Vaya a la pestaña **Actions** en su repositorio de GitHub.
2. Seleccione el workflow **Build Mobile Android APK**.
3. Haga clic en **Run workflow**, ingrese la URL pública de su servidor EC2:
   ```
   http://<IP_PUBLICA_EC2>/api
   ```
4. Al finalizar la ejecución, descargue el archivo `app-release.apk` listo para instalar en los teléfonos Android de las cuadrillas.

### Opción B: Compilación Local desde su Terminal
Si dispone de Flutter y el SDK de Android localmente:
```bash
cd Movil

# En Linux / Mac / WSL:
./build-apk.sh http://<IP_PUBLICA_EC2>/api

# En Windows PowerShell:
.\build-apk.ps1 -ApiUrl "http://<IP_PUBLICA_EC2>/api"
```

El APK resultante se generará en:
`Movil/build/app/outputs/flutter-apk/app-release.apk`

---

## 6. Monitoreo y Mantenimiento en Producción

### Ver estado de los contenedores:
```bash
sudo docker compose -f docker-compose.prod.yml ps
```

### Ver logs en vivo:
```bash
# Ver logs de todos los servicios
sudo docker compose -f docker-compose.prod.yml logs -f

# Ver únicamente logs del backend
sudo docker compose -f docker-compose.prod.yml logs -f backend

# Ver logs de Nginx
sudo docker compose -f docker-compose.prod.yml logs -f nginx
```

### Reiniciar servicios:
```bash
sudo docker compose -f docker-compose.prod.yml restart
```

### Detener los servicios conservando los datos:
```bash
sudo docker compose -f docker-compose.prod.yml down
```

---

## 7. Configuración de Dominio y SSL Gratuito (Opcional)

Si asocia un nombre de dominio (ejemplo: `sig.tuempresa.com`) a la IP de su instancia EC2, puede habilitar HTTPS en 2 pasos:

1. Instalar Certbot en la instancia EC2:
   ```bash
   sudo apt-get install -y certbot python3-certbot-nginx
   ```
2. Obtener y renovar automáticamente el certificado:
   ```bash
   sudo certbot --nginx -d sig.tuempresa.com
   ```
Nginx renovará automáticamente los certificados y cifrará todo el tráfico entre la aplicación Web, la aplicación Móvil y el Backend.
