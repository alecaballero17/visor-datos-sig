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
         "Model": "gemini-2.5-flash"
       }
     }
     ```

   - **Opción B (variable de entorno en la sesión de PowerShell):**

     ```powershell
     $env:GEMINI_API_KEY = "TU_API_KEY_DE_GEMINI"
     powershell -ExecutionPolicy Bypass -File .\iniciar.ps1
     ```

     *(Opcional: puede cambiar el modelo definiendo `$env:GEMINI_MODEL`, por ejemplo
     `gemini-2.5-flash-lite`; por defecto usa `gemini-2.5-flash`.)*

3. Reinicie el backend si ya estaba en ejecución.
4. En la app móvil, al abrir el modal de cierre (**Acta Digital**) en estado **Cortado** o
   **Reconectado** y pulsar **Tomar fotografía del medidor**, el sistema leerá el número y
   completará automáticamente el campo de lectura. Si la foto está borrosa o no se configuró
   la clave, la app mostrará un aviso y permitirá ingresar el valor manualmente.

## 6. Generar la APK de la app móvil sin Android Studio

No es necesario instalar Android Studio para compilar la APK de `Movil/`. Puede hacerlo
con **Docker Desktop** (sin instalar SDK de Android ni cambiar su versión de Java) o
instalando únicamente **Android Command-Line Tools + OpenJDK 17**.

### Paso previo obligatorio (para ambas opciones)

1. Cree el archivo local `Movil/.env` (excluido de Git, pero requerido por `Movil/pubspec.yaml` como asset):

   ```powershell
   Copy-Item Movil\.env.example Movil\.env
   ```

2. Obtenga la IP local de su computadora en la misma red Wi-Fi del celular ejecutando `ipconfig`
   (busque `Dirección IPv4`, por ejemplo `192.168.1.25`). El valor por defecto `10.0.2.2`
   solo funciona en emuladores, no en teléfonos físicos.
3. Edite `Movil/.env` y reemplace `API_URL_ANDROID` con la URL del backend (o pásela con
   `--dart-define` al compilar):

   ```env
   API_URL_ANDROID=http://192.168.1.25:5080/api
   ```

---

### Opción A: Compilar la APK usando Docker Desktop (recomendada)

Con Docker Desktop en ejecución, abra PowerShell en la raíz del proyecto y ejecute:

```powershell
docker run --rm `
  -v "${PWD}\Movil:/app" `
  -w /app `
  ghcr.io/cirruslabs/flutter:stable `
  bash -c "flutter pub get && flutter build apk --release --dart-define=API_URL_ANDROID=http://192.168.1.25:5080/api"
```

- Reemplace `192.168.1.25` por la IP local de su equipo (o su dominio/IP pública).
- La primera ejecución descarga la imagen de Flutter + Android SDK + JDK 17; las siguientes
  reutilizan la caché.
- `Movil/pubspec.yaml` requiere Dart `^3.11.0`; si la imagen `stable` local quedara
  desactualizada, ejecute primero `docker pull ghcr.io/cirruslabs/flutter:stable`.

---

### Opción B: Compilar localmente solo con Android Command-Line Tools + JDK 17

Si prefiere compilar en Windows sin Docker y sin instalar el IDE de Android Studio:

1. **Instale OpenJDK 17** (Gradle del proyecto requiere Java 17; versiones como JDK 25
   suelen fallar con el plugin de Android), por ejemplo desde https://adoptium.net/.
2. **Descargue únicamente "Command line tools only" para Windows** (~150 MB) desde
   https://developer.android.com/studio#command-line-tools-only y descomprímalo respetando
   exactamente esta ruta:

   ```text
   C:\Android\cmdline-tools\latest\bin\sdkmanager.bat
   ```

3. **Configure las variables de entorno** (en PowerShell o en *Variables de entorno del sistema*):

   ```powershell
   $env:ANDROID_HOME = "C:\Android"
   $env:JAVA_HOME = "C:\Program Files\Eclipse Adoptium\jdk-17"
   $env:Path = "$env:JAVA_HOME\bin;$env:ANDROID_HOME\cmdline-tools\latest\bin;$env:ANDROID_HOME\platform-tools;$env:Path"
   ```

   *(Ajuste `JAVA_HOME` a la carpeta real donde se instaló su JDK 17.)*

4. **Instale los componentes mínimos de Android y acepte licencias** (una sola vez):

   ```powershell
   sdkmanager "platform-tools" "platforms;android-35" "build-tools;35.0.0"
   flutter config --android-sdk C:\Android
   flutter config --jdk-dir "$env:JAVA_HOME"
   flutter doctor --android-licenses
   ```

5. **Compile la APK:**

   ```powershell
   Set-Location Movil
   flutter pub get
   flutter build apk --release --dart-define=API_URL_ANDROID=http://192.168.1.25:5080/api
   ```

---

### Resultado e instalación en el teléfono

- En ambas opciones, la APK generada queda en:
  `Movil\build\app\outputs\flutter-apk\app-release.apk`
- Copie el archivo al teléfono Android e instálelo (habilite *Instalar apps desconocidas*
  si Android lo solicita).
- Si prueba contra su computadora en red Wi-Fi local, permita el tráfico entrante en el
  puerto TCP `5080` en el Firewall de Windows (perfil de red privada) y verifique desde el
  navegador del teléfono que `http://192.168.1.25:5080/health` responda `{"status":"ok",...}`.

## 7. Problemas frecuentes

- **Falta SDK o LocalDB:** complete el paso 1. El script no instala estos programas automáticamente.
- **Falta shapefile/pyshp:** complete el paso 2 y vuelva a ejecutar con `-ImportarCapas`.
- **Puerto ocupado por otra aplicación:** libere los puertos 5080 y 5180 y vuelva a ejecutar.
- **Error de compilación/restauración:** revise la conexión a Internet y el error mostrado en la ventana.
- **Aplicación no responde:** consulte `.setup/Backend.log`, `.setup/Backend.error.log`,
  `.setup/Frontend.log` y `.setup/Frontend.error.log`.
- **No autocompleta la lectura del medidor:** verifique que `src/Arquis.Backend/appsettings.Local.json`
  o la variable `GEMINI_API_KEY` tenga una clave válida, reinicie el backend y confirme que
  el equipo del backend tenga salida a Internet.
- **Error al compilar la APK (`unable to locate asset ".env"` o versión de Java):** asegúrese
  de haber copiado `Movil\.env.example` a `Movil\.env` y, si compila sin Docker, utilice
  **JDK 17** en lugar de versiones superiores (como JDK 25).

Cerrar la ventana del lanzador no detiene los servidores: se ejecutan en segundo
plano. Reiniciar Windows los detiene; después vuelva a abrir el lanzador.
Este arranque corresponde al desarrollo local; no configura un servidor público.
