# Ejecutar Arquis en Windows

## 1. Requisitos de la primera instalación

Instale el **SDK de .NET 10**, no solamente el runtime, desde
https://dotnet.microsoft.com/download/dotnet/10.0.
Instale **SQL Server 2022 Express LocalDB** siguiendo
https://learn.microsoft.com/es-es/sql/database-engine/configure-windows/sql-server-express-localdb.
El arranque utiliza la instancia `MSSQLLocalDB` del usuario actual de Windows.
No necesita Visual Studio. Abra una terminal nueva después de instalar los requisitos.
La primera compilación necesita Internet para restaurar NuGet; el mapa base y
Bootstrap/Leaflet también necesitan Internet.

## 2. Capas del mapa (primera instalación)

Las capas reales se conservan fuera de GitHub. Para usar los datos del mapa,
copie los archivos autorizados siguiendo [las instrucciones de datos](03_DatosPrueba/README.md).
Mantenga juntos los archivos SHP, SHX, DBF y demás archivos complementarios.
Si no dispone de ellos, puede iniciar el sistema con el mapa sin lotes.

Para importar las capas necesita **Python 3**, con el lanzador `py`, y la biblioteca
`pyshp`. Instale Python desde https://www.python.org/downloads/windows/.
Abra PowerShell en la carpeta del proyecto y ejecute una sola vez:

```powershell
py -m pip install --no-deps --target .setup/pythonlibs pyshp
```

## 3. Levantar el proyecto

Haga doble clic en **LEVANTAR_ARQUIS.cmd**. También puede ejecutarlo desde PowerShell:

```powershell
.\LEVANTAR_ARQUIS.cmd
```

El archivo comprueba los requisitos, inicia LocalDB, crea y prepara la base
si hace falta, importa las capas disponibles en una base nueva, compila e inicia
el backend y el frontend. Conserva los usuarios y datos existentes.
La primera preparación espacial puede tardar varios minutos; espere el mensaje
`Listo`. Las siguientes ejecuciones evitan repetir esa preparación.
Si una aplicación de Arquis ya está ejecutándose, no inicia otra instancia.
La ventana muestra los errores y permanece abierta para que pueda leerlos.

Abra **http://localhost:5180**. Puede elegir **Registrar usuario** para crear
una cuenta con nombre, email y contraseña de al menos ocho caracteres.
En una base nueva, el administrador inicial es `admin` / `Admin123!`.
Los usuarios creados en otra computadora no se copian junto con el código.
La API responde en http://localhost:5080/health.

## 4. Importar capas después o aplicar actualizaciones de la base

Después de copiar las capas e instalar pyshp:

```powershell
.\LEVANTAR_ARQUIS.cmd -ImportarCapas
```

Para volver a aplicar los scripts de preparación sin convertir las capas:

```powershell
.\LEVANTAR_ARQUIS.cmd -PrepararBase
```

La importación omite las tablas que ya contienen registros; no reemplaza sus datos.
La preparación vuelve a construir índices y relaciones espaciales.

## 5. Lectura automática del medidor desde foto (App móvil + Gemini Vision)

Al cerrar una orden de corte o reconexión desde la app móvil (`Movil/`), tomar una
fotografía del medidor envía la imagen al endpoint `POST /api/ocr/lectura-medidor` del
backend, que consulta **Gemini Vision** y autocompleta el campo **Lectura / Avance Actual
del Medidor (m³)** (dejándolo editable para verificación del operario).

No es necesario configurar ninguna clave en la app móvil; la clave solo se configura en el
backend:

1. Obtenga una API Key gratuita en https://aistudio.google.com/app/apikey.
2. Elija **una** de estas dos opciones para configurarla (sin subir la clave a Git):

   - **Opción A (persistente, recomendada):** cree el archivo local
     `src/Arquis.Backend/appsettings.Local.json` (ya está excluido en `.gitignore`):

     ```json
     {
       "Gemini": {
         "ApiKey": "TU_API_KEY_DE_GEMINI",
         "Model": "gemini-3.5-flash-lite"
       }
     }
     ```

   - **Opción B (variable de entorno en la sesión de PowerShell):**

     ```powershell
     $env:GEMINI_API_KEY = "TU_API_KEY_DE_GEMINI"
     powershell -ExecutionPolicy Bypass -File .\iniciar.ps1
     ```

     *(Opcional: puede cambiar el modelo definiendo `$env:GEMINI_MODEL`; por defecto
     usa `gemini-3.5-flash-lite`.)*

3. Reinicie el backend si ya estaba en ejecución.
4. En la app móvil, al abrir el modal de cierre (**Acta Digital**) en estado **Cortado** o
   **Reconectado** y pulsar **Tomar fotografía del medidor**, el sistema leerá el número y
   completará automáticamente el campo de lectura. Si la foto está borrosa o no se configuró
   la clave, la app mostrará un aviso y permitirá ingresar el valor manualmente.

## 6. Generar la APK de la app móvil con Docker Desktop (sin Android Studio)

No es necesario instalar Android Studio ni el SDK de Android para compilar la APK de
`Movil/`: basta con **Docker Desktop**.

1. Cree el archivo local `Movil/.env` (excluido de Git, pero requerido por `Movil/pubspec.yaml` como asset):

   ```powershell
   Copy-Item Movil\.env.example Movil\.env
   ```

2. Obtenga la IP local de su PC en la misma red Wi-Fi del celular ejecutando `ipconfig`
   (busque `Dirección IPv4`, por ejemplo `192.168.0.10`). El valor por defecto `10.0.2.2`
   solo funciona en emuladores, no en teléfonos físicos.
3. Edite `Movil/.env` y actualice `API_URL_ANDROID` con la IP de su PC (o la URL de su servidor):

   ```env
   API_URL_ANDROID=http://192.168.0.10:5080/api
   ```

4. Con **Docker Desktop** en ejecución, abra PowerShell en la raíz del proyecto y ejecute:

   ```powershell
   docker run --rm `
     -v "${PWD}\Movil:/app" `
     -v arquis-gradle-cache:/root/.gradle `
     -w /app `
     ghcr.io/cirruslabs/flutter:stable `
     bash -c "flutter pub get && flutter build apk --release --dart-define=API_URL_ANDROID=http://192.168.0.10:5080/api"
   ```

   - Reemplace `192.168.0.10` por la IP local de su equipo (o su dominio/IP pública).
   - La primera ejecución descarga la imagen de Flutter + Android SDK y la caché de Gradle
     (`arquis-gradle-cache`); las siguientes compilaciones son mucho más rápidas.
   - `Movil/pubspec.yaml` requiere Dart `^3.11.0`; si su imagen local quedara desactualizada,
     ejecute antes `docker pull ghcr.io/cirruslabs/flutter:stable`.

5. Al finalizar, la APK lista para instalar queda en:
   `Movil\build\app\outputs\flutter-apk\app-release.apk`

## 7. Probar la APK levantando el proyecto localmente en tu PC

Para probar la APK en un celular Android físico conectado a la **misma red Wi-Fi** que tu PC:

1. **Levanta SQL Server en Docker Desktop** (si no usas LocalDB):

   ```powershell
   docker run -d --name arquis-sql `
     -e "ACCEPT_EULA=Y" -e "MSSQL_SA_PASSWORD=ArquisLocal2026!" -e "MSSQL_PID=Express" `
     -p 127.0.0.1:1433:1433 `
     mcr.microsoft.com/mssql/server:2022-latest
   ```

   *(Si el contenedor `arquis-sql` ya existe, inícialo con `docker start arquis-sql`.)*

2. **Configura `src/Arquis.Backend/appsettings.Local.json`** (archivo local ignorado por Git)
   con la conexión al contenedor y tu API Key de Gemini:

   ```json
   {
     "ConnectionStrings": {
       "DefaultConnection": "Server=127.0.0.1,1433;Database=VisorDatosSIG;User Id=sa;Password=ArquisLocal2026!;TrustServerCertificate=True;"
     },
     "Gemini": {
       "ApiKey": "TU_API_KEY_DE_GEMINI",
       "Model": "gemini-3.5-flash-lite"
     }
   }
   ```

3. **Inicia el Backend (`:5080`) y el Frontend (`:5180`)** desde PowerShell en la raíz del proyecto:

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\iniciar.ps1
   ```

   Al arrancar, el backend crea y migra automáticamente `VisorDatosSIG`, siembra los usuarios
   iniciales (`admin` / `Admin123!`) y escucha en todas las interfaces (`http://0.0.0.0:5080`).

4. **Carga los datos SIG de prueba** en la base (por ejemplo, el respaldo de producción en
   `artifacts/capas-sig-produccion.sql` o tus propias coordenadas de la sección 8):

   ```powershell
   docker cp .\artifacts\capas-sig-produccion.sql arquis-sql:/tmp/capas.sql
   docker exec arquis-sql /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P "ArquisLocal2026!" -d VisorDatosSIG -C -i /tmp/capas.sql
   ```

5. **Permite el puerto `5080` en el Firewall de Windows** (en PowerShell como Administrador,
   una sola vez) para que el teléfono pueda alcanzar la API por Wi-Fi:

   ```powershell
   New-NetFirewallRule -DisplayName "Arquis Backend 5080" -Direction Inbound -Protocol TCP -LocalPort 5080 -Action Allow -Profile Private
   ```

   Verifica desde el navegador del teléfono que `http://192.168.0.10:5080/health` (usando la
   IP de tu PC) responda `{"status":"ok","app":"Arquis.Backend"}`.

6. **Instala y prueba la APK en el celular:**
   - Copia `Movil\build\app\outputs\flutter-apk\app-release.apk` al teléfono Android e
     instálalo (habilita *Instalar apps desconocidas* si Android lo solicita).
   - Abre la app y regístrate o inicia sesión como operario de campo (**Cortador** o **Reconector**).
   - En tu PC, abre el visor web en **http://localhost:5180**, inicia sesión como `admin` /
     `Admin123!`, abre **Panel de Operaciones → Cortes (o Reconexiones)** y crea un ticket
     asignado a tu operario (si pruebas desde tu ubicación actual, inserta antes los puntos
     de la sección 8).
   - En el teléfono, actualiza **Mis rutas**, abre la ruta asignada, pulsa el cierre (**Acta
     Digital**) estando a ≤ 30 m del punto y toma la foto del medidor para comprobar el
     autocompletado de la lectura con Gemini y la actualización en tiempo real en la web.

## 8. Insertar coordenadas de prueba en tu ubicación (SQL)

Los datos base originales corresponden a San Ignacio de Velasco y el respaldo
`artifacts/capas-sig-produccion.sql` cubre la zona UV 15 de Santa Cruz (`-17.775, -63.196`).
Para probar la APK en **cualquier otra ubicación** (por ejemplo, tu domicilio u oficina en
Santa Cruz) cumpliendo tanto el **ruteo Dijkstra (`≤ 200 m` de una calle en `dbo.Vias`)**
como la **validación antifraude GPS (`RN-01 ≤ 30 m`)**, inserta una calle corta y puntos de
prueba en tus coordenadas actuales:

1. Obtén tu `latitud, longitud` haciendo clic derecho sobre tu ubicación en Google Maps
   (ejemplo: `-17.783300, -63.182100`).
2. Crea un archivo `puntos_prueba_scz.sql` reemplazando `@Lat` y `@Lng` por tus coordenadas
   *(el script arma automáticamente el formato WKT `LONGITUD LATITUD` que exige SQL Server)*:

   ```sql
   DECLARE @Lat FLOAT = -17.783300; -- Reemplazar por tu latitud
   DECLARE @Lng FLOAT = -63.182100; -- Reemplazar por tu longitud

   DECLARE @LatS   NVARCHAR(30) = CONVERT(NVARCHAR(30), @Lat, 2);
   DECLARE @LngS   NVARCHAR(30) = CONVERT(NVARCHAR(30), @Lng, 2);
   DECLARE @LngIni NVARCHAR(30) = CONVERT(NVARCHAR(30), @Lng - 0.0005, 2);
   DECLARE @LngFin NVARCHAR(30) = CONVERT(NVARCHAR(30), @Lng + 0.0005, 2);
   DECLARE @LngP2  NVARCHAR(30) = CONVERT(NVARCHAR(30), @Lng + 0.00012, 2);

   -- 1. Calle corta en dbo.Vias (obligatoria para el ruteo Dijkstra)
   INSERT INTO dbo.Vias (OBJECTID, Nombre, TipoVia, OSMID, Geom)
   VALUES (
       99001,
       N'Calle Prueba Local',
       N'Calle',
       N'test-local-1',
       geography::STGeomFromText('LINESTRING(' + @LngIni + ' ' + @LatS + ', ' + @LngFin + ' ' + @LatS + ')', 4326)
   );

   -- 2. Dos suministros para probar CORTE (Estado = 1) a 0 m y ~12 m de tu ubicación
   INSERT INTO dbo.CodigosFijos (CodF_SQL, CodF_SIG, CodFijo, Nombre, Estado, EstadoVerificado, FechaCambioEstado, Longitud, Latitud, Geom)
   VALUES
   (
       99001, N'SCZ-TEST-01', 99001, N'Prueba Corte Local 1', 1, 1, SYSUTCDATETIME(),
       @Lng, @Lat,
       geography::STGeomFromText('POINT(' + @LngS + ' ' + @LatS + ')', 4326)
   ),
   (
       99002, N'SCZ-TEST-02', 99002, N'Prueba Corte Local 2', 1, 1, SYSUTCDATETIME(),
       @Lng + 0.00012, @Lat,
       geography::STGeomFromText('POINT(' + @LngP2 + ' ' + @LatS + ')', 4326)
   );

   -- 3. Un suministro para probar RECONEXIÓN (Estado = 0) en tu ubicación exacta
   INSERT INTO dbo.CodigosFijos (CodF_SQL, CodF_SIG, CodFijo, Nombre, Estado, EstadoVerificado, FechaCambioEstado, Longitud, Latitud, Geom)
   VALUES (
       99003, N'SCZ-TEST-03', 99003, N'Prueba Reconexion Local', 0, 1, SYSUTCDATETIME(),
       @Lng, @Lat,
       geography::STGeomFromText('POINT(' + @LngS + ' ' + @LatS + ')', 4326)
   );
   ```

3. Ejecuta el script según tu motor de base de datos:
   - **Con SQL Server en Docker Desktop (`arquis-sql`):**
     ```powershell
     docker cp .\puntos_prueba_scz.sql arquis-sql:/tmp/puntos_prueba_scz.sql
     docker exec arquis-sql /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P "ArquisLocal2026!" -d VisorDatosSIG -C -i /tmp/puntos_prueba_scz.sql
     ```
   - **Con LocalDB en Windows:**
     ```powershell
     sqlcmd -S "(localdb)\MSSQLLocalDB" -d VisorDatosSIG -E -i .\puntos_prueba_scz.sql
     ```

4. **Reinicia el backend** para que `DijkstraRoutingService` recargue el grafo vial desde
   `dbo.Vias` (se mantiene en caché en memoria).
5. En el visor web (`http://localhost:5180`), busca `SCZ-TEST` en el buscador o en el panel
   **Operaciones → Cortes / Reconexiones** para asignar la ruta a tu operario móvil.

## 9. Problemas frecuentes

- **Falta SDK o LocalDB:** complete el paso 1. El script no instala estos programas automáticamente.
- **Falta shapefile/pyshp:** complete el paso 2 y vuelva a ejecutar con `-ImportarCapas`.
- **Puerto ocupado por otra aplicación:** libere los puertos 5080 y 5180 y vuelva a ejecutar.
- **Error de compilación/restauración:** revise la conexión a Internet y el error mostrado en la ventana.
- **Aplicación no responde:** consulte `.setup/Backend.log`, `.setup/Backend.error.log`,
  `.setup/Frontend.log` y `.setup/Frontend.error.log`.
- **No autocompleta la lectura del medidor:** verifique que `src/Arquis.Backend/appsettings.Local.json`
  o la variable `GEMINI_API_KEY` tenga una clave válida, reinicie el backend y confirme que
  el equipo del backend tenga salida a Internet.
- **Error al compilar la APK (`unable to locate asset ".env"`):** asegúrese de haber copiado
  `Movil\.env.example` a `Movil\.env` antes de ejecutar el comando de Docker.
- **La APK no logra conectarse al backend local:** confirme que el teléfono y la PC estén en
  la misma Wi-Fi, que el puerto `5080` esté permitido en el Firewall de Windows y que la APK
  se haya compilado con la IP actual de la PC (`ipconfig`).

Cerrar la ventana del lanzador no detiene los servidores: se ejecutan en segundo
plano. Reiniciar Windows los detiene; después vuelva a abrir el lanzador.
Este arranque corresponde al desarrollo local; no configura un servidor público.
