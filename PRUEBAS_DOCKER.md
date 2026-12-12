# Pruebas en caliente de la App Móvil con PC Local y Docker Desktop

Esta guía explica paso a paso cómo levantar **Arquis** en una PC local con Windows usando **Docker Desktop**, compilar la **APK** sin instalar Android Studio ni Flutter, y probar la app móvil desde un celular Android físico —incluso usando **datos móviles (4G/5G)** fuera del alcance del Wi-Fi— incluyendo GPS en terreno y lectura automática de medidores con **Gemini Vision (OCR)**.

No hace falta contratar ningún servidor o Cloud Host externo para realizar esta prueba.

---

## Arquitectura de la prueba local

```text
Celular Android (4G/5G o Wi-Fi)
   │  HTTPS (túnel Cloudflare) o HTTP (Wi-Fi local)
   ▼
Docker Desktop: cloudflared (túnel público temporal hacia :5080)
   │
   ▼
PC Local Windows:
  ├─ Arquis.Backend  (:5080) ──► API Google AI Studio (Gemini Vision OCR por HTTPS)
  ├─ Arquis.Frontend (:5180)     (Visor web y Panel de Operaciones)
  └─ Docker Desktop: arquis-sql (SQL Server 2022 en 127.0.0.1:1433)
```

> **¿Hay que configurar claves o certificados en el celular?**  
> **No.** La API Key de Google AI Studio solo se configura en el backend de tu PC. La URL pública HTTPS del túnel queda embebida dentro de la APK al compilarla, y Android confía automáticamente en el certificado TLS de Cloudflare. En el teléfono únicamente se instala la APK, se otorgan permisos de GPS/cámara y se inicia sesión con el usuario operario.

---

## Requisitos previos

1. **Docker Desktop** instalado y en ejecución (con contenedores Linux habilitados).
2. **SDK de .NET 10** instalado en Windows (`dotnet --version` debe responder `10.x`).
3. **API Key de Google AI Studio** (gratuita en <https://aistudio.google.com/app/apikey>) para el reconocimiento automático de lecturas del medidor desde fotografía.
4. **Celular Android físico** con conexión a Internet (datos móviles o Wi-Fi) y GPS.
5. **Salida a Internet en la PC** (para descargar imágenes Docker, consultar Gemini Vision y abrir el túnel de Cloudflare).

---

## Paso 1: Levantar SQL Server en Docker Desktop

Abre PowerShell en la raíz del repositorio y crea el contenedor de SQL Server 2022:

```powershell
docker run -d --name arquis-sql `
  -e "ACCEPT_EULA=Y" -e "MSSQL_SA_PASSWORD=ArquisLocal2026!" -e "MSSQL_PID=Express" `
  -p 127.0.0.1:1433:1433 `
  mcr.microsoft.com/mssql/server:2022-latest
```

Si el contenedor `arquis-sql` ya fue creado anteriormente, solo inícialo:

```powershell
docker start arquis-sql
```

Verifica que SQL Server ya esté aceptando conexiones:

```powershell
docker exec arquis-sql /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P "ArquisLocal2026!" -C -Q "SELECT 1"
```

---

## Paso 2: Configurar la conexión a BD y la API Key de Gemini

Crea el archivo local `src/Arquis.Backend/appsettings.Local.json` (ya está excluido en `.gitignore` para evitar subir credenciales a Git):

```json
{
  "ConnectionStrings": {
    "DefaultConnection": "Server=127.0.0.1,1433;Database=VisorDatosSIG;User Id=sa;Password=ArquisLocal2026!;TrustServerCertificate=True;"
  },
  "Gemini": {
    "ApiKey": "TU_API_KEY_DE_GOOGLE_AI_STUDIO",
    "Model": "gemini-3.5-flash-lite"
  }
}
```

> **Importante:** nunca hagas `git commit` de tu API Key en `appsettings.json`. Usa siempre `appsettings.Local.json` o la variable de entorno `$env:GEMINI_API_KEY`.  
> Si al probar el OCR Google AI Studio devuelve HTTP `404` (*modelo no disponible*), cambia `"Model"` a un modelo habilitado en tu clave (por ejemplo `"gemini-2.5-flash-lite"` o `"gemini-2.5-flash"`) y reinicia el backend (no es necesario recompilar la APK).

---

## Paso 3: Levantar Backend (`:5080`) y Frontend (`:5180`)

Desde la raíz del proyecto, compila e inicia ambos servicios:

```powershell
dotnet build src/Arquis.Backend --nologo
dotnet build src/Arquis.Frontend --nologo
```

Luego inícialos en dos ventanas de PowerShell (o usando `powershell -ExecutionPolicy Bypass -File .\iniciar.ps1`):

**Ventana 1 — Backend:**
```powershell
dotnet run --no-build --project src/Arquis.Backend --launch-profile http
```

**Ventana 2 — Frontend:**
```powershell
dotnet run --no-build --project src/Arquis.Frontend --launch-profile http
```

Al arrancar por primera vez, el backend crea y migra automáticamente la base `VisorDatosSIG` y siembra los roles y el administrador inicial (`admin` / `Admin123!`).

Comprueba que ambos respondan localmente:
- API: <http://localhost:5080/health> → debe responder `{"status":"ok","app":"Arquis.Backend"}`
- Visor web: <http://localhost:5180>

---

## Paso 4: Cargar puntos de prueba en tu ubicación y usuario operario

El sistema tiene dos reglas geográficas clave:
1. **Ruteo Dijkstra (`dbo.Vias`):** cada punto de suministro debe estar a **≤ 200 m** de una red vial conectada en `dbo.Vias`.
2. **Validación antifraude GPS (`RN-01`):** al cerrar una orden en la app móvil, el celular debe estar a **≤ 30 m** del punto asignado.

Como los datos originales corresponden a San Ignacio de Velasco, debes insertar una pequeña malla vial y puntos de suministro en las coordenadas reales donde caminarás durante la prueba.

El repositorio incluye una plantilla lista para Santa Cruz en [`artifacts/puntos-prueba-scz.sql`](artifacts/puntos-prueba-scz.sql) que inserta:
- 5 segmentos conectados en `dbo.Vias` cubriendo la zona de prueba.
- 5 suministros en `dbo.CodigosFijos` (`SCZ-PRUEBA-01` a `SCZ-PRUEBA-05`):
  - `Estado = 1` → suministro activo (para probar **Corte**).
  - `Estado = 0` → suministro candidato a **Reconexión**.
- El usuario operario `javier@example.com` (login: `javier`, contraseña: `Javier123!`) con los roles **Cortador** y **Reconector**.

### Si vas a probar en otras coordenadas

1. Obtén tus coordenadas `latitud, longitud` desde Google Maps (clic derecho sobre cada punto).
2. Edita una copia de `artifacts/puntos-prueba-scz.sql` recordando que el formato WKT de SQL Server `geography` es **`LONGITUD LATITUD`** (por ejemplo `POINT(-63.192472 -17.798889)`), y ajusta las `LINESTRING` de `dbo.Vias` para que rodeen y crucen la manzana de tus puntos.
3. Si deseas crear un operario propio distinto de `javier@example.com`, puedes registrarlo directamente desde la app móvil (botón **Registrarse** eligiendo rol *Cortador* o *Reconector*) o ajustar la sección de usuario en el script SQL.

### Aplicar el script SQL y recargar el grafo vial

```powershell
docker cp .\artifacts\puntos-prueba-scz.sql arquis-sql:/tmp/puntos-prueba-scz.sql
docker exec arquis-sql /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P "ArquisLocal2026!" -d VisorDatosSIG -C -i /tmp/puntos-prueba-scz.sql
```

> **Paso obligatorio:** después de insertar calles en `dbo.Vias`, **reinicia el Backend** (`Ctrl+C` y vuelve a ejecutarlo) para que `DijkstraRoutingService` recargue el grafo vial desde SQL Server (se mantiene cacheado en memoria).

---

## Paso 5: Asignar las rutas al operario

### Opción A — Desde el visor web (recomendado)

1. Abre <http://localhost:5180> e inicia sesión como `admin` / `Admin123!`.
2. Entra a **Panel de Operaciones → Cortes** (para puntos con `Estado = 1`) o **Reconexiones** (para puntos con `Estado = 0`).
3. Busca tus puntos (por ejemplo `SCZ-PRUEBA`), selecciónalos y asígnalos al operario `javier` (o al operario que hayas registrado).

### Opción B — Por API desde PowerShell

Consulta primero los `IdCodigo` de tus puntos:

```powershell
docker exec arquis-sql /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P "ArquisLocal2026!" -d VisorDatosSIG -C -Q "SELECT IdCodigo, CodF_SIG, Estado FROM dbo.CodigosFijos WHERE CodF_SIG LIKE 'SCZ-PRUEBA-%' ORDER BY CodF_SIG;"
```

Luego crea las rutas optimizadas con Dijkstra (reemplaza los IDs por los devueltos arriba):

```powershell
$corteBody = @{
  tituloGeneral = "Prueba Campo SCZ - Cortes"
  tipo = "Corte"
  prioridad = "Alta"
  operariosAsignados = @("javier")
  observaciones = "Prueba en caliente OCR + GPS"
  idsCodigosFijos = @(44, 45, 46)
} | ConvertTo-Json -Depth 4
Invoke-RestMethod -Uri "http://127.0.0.1:5080/api/rutas-trabajo/asignacion-masiva" -Method Post -ContentType "application/json" -Body $corteBody

$reconBody = @{
  tituloGeneral = "Prueba Campo SCZ - Reconexiones"
  tipo = "Reconexion"
  prioridad = "Alta"
  operariosAsignados = @("javier")
  observaciones = "Prueba en caliente OCR + GPS"
  idsCodigosFijos = @(47, 48)
} | ConvertTo-Json -Depth 4
Invoke-RestMethod -Uri "http://127.0.0.1:5080/api/rutas-trabajo/asignacion-masiva" -Method Post -ContentType "application/json" -Body $reconBody
```

---

## Paso 6: Exponer el backend para el celular

Elige la opción según cómo se conectará el celular durante la prueba:

### Opción A — Prueba en calle con datos móviles (4G/5G): Cloudflare Quick Tunnel en Docker

Abre una **tercera ventana de PowerShell** (debe quedar abierta durante toda la prueba) y ejecuta:

```powershell
docker run --rm --name arquis-tunnel cloudflare/cloudflared:latest tunnel --url http://host.docker.internal:5080
```

En unos segundos aparecerá en pantalla un recuadro con tu URL pública HTTPS temporal:

```text
https://palabras-aleatorias.trycloudflare.com
```

- **Verifica desde tu celular (con Wi-Fi apagado, solo 4G/5G)** abriendo `https://palabras-aleatorias.trycloudflare.com/health` en el navegador: debe devolver `{"status":"ok","app":"Arquis.Backend"}`.
- **Importante:** si detienes este contenedor y lo vuelves a iniciar, Cloudflare generará una URL distinta y tendrás que recompilar la APK con la nueva URL.

### Opción B — Prueba dentro de la misma red Wi-Fi (sin túnel)

1. Obtén la IPv4 local de tu PC con `ipconfig` (por ejemplo `192.168.0.10`).
2. Permite el puerto `5080` en el Firewall de Windows (PowerShell como Administrador, una sola vez):
   ```powershell
   New-NetFirewallRule -DisplayName "Arquis Backend 5080" -Direction Inbound -Protocol TCP -LocalPort 5080 -Action Allow -Profile Private
   ```
3. Tu URL base será `http://192.168.0.10:5080` (verifícala desde el celular abriendo `/health`).

---

## Paso 7: Compilar la APK usando Docker Desktop (sin Android Studio)

Reemplaza `<URL_BASE>` por tu URL del Paso 6 (por ejemplo `https://palabras-aleatorias.trycloudflare.com` o `http://192.168.0.10:5080`):

1. Asegúrate de crear/actualizar `Movil/.env` (requerido como asset por `Movil/pubspec.yaml`):
   ```powershell
   @"
   API_URL_LOCAL=http://localhost:5080/api
   API_URL_ANDROID=<URL_BASE>/api
   "@ | Set-Content -Encoding UTF8 Movil\.env
   ```

2. Compila la APK release dentro del contenedor oficial de Flutter:
   ```powershell
   docker run --rm `
     -v "${PWD}\Movil:/app" `
     -v arquis-gradle-cache:/root/.gradle `
     -w /app `
     ghcr.io/cirruslabs/flutter:stable `
     bash -c "flutter pub get && flutter build apk --release --dart-define=API_URL_ANDROID=<URL_BASE>/api"
   ```

   - La primera compilación tarda unos minutos porque descarga la imagen de Flutter/Android SDK y llena el volumen de caché `arquis-gradle-cache`. Las siguientes compilaciones son mucho más rápidas.
   - Al terminar, la APK queda en:
     `Movil\build\app\outputs\flutter-apk\app-release.apk`

---

## Paso 8: Verificación rápida del OCR antes de salir a caminar (opcional pero recomendada)

Antes de trasladarte a los puntos en calle, puedes confirmar en 5 segundos que tu túnel, login y clave de Gemini Vision funcionan juntos:

```powershell
$base = "<URL_BASE>"
$sj = New-Object Microsoft.PowerShell.Commands.WebRequestSession
Invoke-RestMethod -Uri "$base/api/autenticacion/iniciar" -Method Post -ContentType "application/json" -WebSession $sj -Body '{"usuario":"javier@example.com","password":"Javier123!","origen":"movil"}'

# Genera una imagen JPEG simple con el número 01458 y la envía al endpoint OCR
Add-Type -AssemblyName System.Drawing
$bmp = New-Object System.Drawing.Bitmap(320, 120)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.Clear([System.Drawing.Color]::White)
$font = New-Object System.Drawing.Font("Arial", 40, [System.Drawing.FontStyle]::Bold)
$g.DrawString("01458", $font, [System.Drawing.Brushes]::Black, 30, 25)
$g.Dispose(); $font.Dispose()
$ms = New-Object System.IO.MemoryStream
$bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Jpeg); $bmp.Dispose()
$b64 = [Convert]::ToBase64String($ms.ToArray()); $ms.Dispose()

$ocrBody = @{ imagenBase64 = "data:image/jpeg;base64,$b64"; mimeType = "image/jpeg" } | ConvertTo-Json
Invoke-RestMethod -Uri "$base/api/ocr/lectura-medidor" -Method Post -ContentType "application/json" -WebSession $sj -Body $ocrBody
```

Respuesta esperada: `detectada: true`, `lectura: 1458`, `confianza: "alta"`.

---

## Paso 9: Instalar y probar en el celular

1. Transfiere `Movil\build\app\outputs\flutter-apk\app-release.apk` al celular (USB, WhatsApp, Drive, etc.) e instálala (habilita *Instalar apps desconocidas* si Android lo solicita).
2. Activa **datos móviles (4G/5G)** (o Wi-Fi si usaste la Opción B) y el **GPS**.
3. Inicia sesión con:
   - **Usuario / Email:** `javier@example.com` (o `javier`)
   - **Contraseña:** `Javier123!`
4. Entra a **Mis rutas**, selecciona la ruta de **Corte** o **Reconexión**, pulsa iniciar y dirígete a cada punto en el orden asignado (a ≤ 30 m).
5. Abre **Acta Digital**, deja marcada la opción **Cortado** o **Reconectado** (en *Observado* no se invoca el OCR) y pulsa **Tomar fotografía del medidor**.
6. Al capturar la foto verás *"Leyendo número del medidor desde la fotografía..."* y luego el campo **Lectura / Avance Actual del Medidor (m³)** se rellenará automáticamente (editable para verificación del operario) antes de guardar.
7. En tu PC (`http://localhost:5180`), podrás verificar la actualización del punto y el registro en tiempo real.

---

## Paso 10: Apagar y reanudar el entorno

### Para apagar todo al terminar (conservando tus datos en SQL Server)

1. Detén las ventanas de Backend y Frontend (`Ctrl+C`).
2. Detén los contenedores de Docker:
   ```powershell
   docker rm -f arquis-tunnel 2>$null
   docker stop arquis-sql
   ```
   *(Usar `docker stop arquis-sql` —no `docker rm`— conserva tu base `VisorDatosSIG`, los puntos, los usuarios y las rutas.)*

### Para reanudar las pruebas otro día

1. Inicia SQL Server: `docker start arquis-sql`
2. Levanta Backend y Frontend (Paso 3).
3. Abre un nuevo túnel `cloudflared` (Paso 6, Opción A).
4. **Recompila e instala la APK** con la nueva URL `https://...trycloudflare.com` (Paso 7), ya que el túnel rápido genera una dirección distinta cada vez que se inicia.

---

## Solución de problemas frecuentes

| Síntoma | Causa probable | Solución |
|---|---|---|
| La APK no conecta o da timeout | Se cerró `arquis-tunnel`, se suspendió la PC o cambió la URL del túnel | Verifica `https://<tu-tunel>/health` en el navegador del celular. Si el túnel se reinició, recompila la APK con la URL nueva. |
| Error `unable to locate asset ".env"` al compilar | Falta `Movil/.env` | Crea `Movil/.env` siguiendo el Paso 7 (o copia `Movil/.env.example`). |
| No autocompleta el número al tomar la foto | Falta API Key, modelo no disponible (`404`) o foto borrosa | Revisa `src/Arquis.Backend/appsettings.Local.json` y el log del backend. Cambia `Gemini:Model` si devuelve `404` y reinicia el backend. |
| Error al crear ruta Dijkstra (`fuera de área` / `tramo desconectado`) | Faltan calles en `dbo.Vias` cerca de los puntos o no se reinició el backend | Aplica la malla vial del Paso 4 y **reinicia el backend** para recargar el grafo en memoria. |
| Error antifraude al guardar cierre | El celular está a > 30 m del punto o el GPS aún no fijó posición | Acércate a ≤ 30 m del punto asignado y espera unos segundos a que la precisión GPS se estabilice. |
