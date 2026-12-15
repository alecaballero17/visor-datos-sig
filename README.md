# Arquis · VisorDatosSIG

<p align="center">
  <img src="assets/arquis-hero.png" alt="Vista cartográfica abstracta de Arquis" width="100%">
</p>

Sistema SIG integral (**Web + Móvil**) para gestionar la cartografía catastral, el suministro de agua potable y las operaciones de campo (cortes y reconexiones) en **San Ignacio de Velasco** y entornos de prueba. Combina un visor web 2D/3D (Blazor + Leaflet + Three.js WebGL), una API REST con SignalR y OCR con IA en .NET 10, SQL Server 2022 Spatial, una aplicación móvil Android en Flutter y un migrador de escritorio WPF.

> **Estado actual: ~95% completado** — Los 12 requerimientos funcionales (6 Web y 6 Móvil) se encuentran implementados y operativos de extremo a extremo, quedando únicamente ajustes menores de endurecimiento y cierre.

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![ASP.NET Core](https://img.shields.io/badge/ASP.NET%20Core-Web%20API%20%2B%20SignalR-512BD4?logo=dotnet&logoColor=white)
![Blazor](https://img.shields.io/badge/Blazor-Visor%202D%2F3D-512BD4?logo=blazor&logoColor=white)
![Flutter](https://img.shields.io/badge/Flutter-App%20M%C3%B3vil%20Android-02569B?logo=flutter&logoColor=white)
![SQL Server](https://img.shields.io/badge/SQL%20Server-2022%20Spatial-CC2927?logo=microsoftsqlserver&logoColor=white)
![Leaflet](https://img.shields.io/badge/Leaflet%20%2B%20Three.js-Mapas%202D%2F3D-199900?logo=leaflet&logoColor=white)

```mermaid
flowchart LR
    A[Capas SHP / Scripts SQL] --> B[Migrador WPF / Carga SQL]
    B --> C[(SQL Server 2022<br/>geometrías EPSG:4326)]
    C --> D[API ASP.NET Core<br/>REST + SignalR + Dijkstra + OCR IA]
    D --> E[Visor Web Blazor<br/>Leaflet 2D + WebGL 3D]
    D --> F[App Móvil Flutter<br/>Rutas + GPS ≤30 m + Cámara OCR]
    E --> G[Administrador Web]
    F --> H[Cortador / Reconector]
```

## Qué ofrece

### Plataforma Web (Administración y Monitoreo)
- **Autenticación y roles RBAC:** Inicio/cierre de sesión con cookie `Arquis.Auth` (expiración por inactividad de 15 minutos), contraseñas PBKDF2-SHA256 y separación estricta entre cuentas administrativas (Web) y operadores de campo (Móvil).
- **Visor Geográfico 2D y 3D WebGL:** Cuatro capas vectoriales (`Manzanas`, `Lotes`, `CodigosFijos`, `Vias`), mapas base intercambiables (**OpenStreetMap** y **Google Satélite**), filtros de disponibilidad de agua, búsqueda rápida estilo Google Maps con centrado automático (*Fly-to*), ficha predial detallada y motor **3D WebGL** con inclinación (*pitch*) y rotación (*bearing*).
- **Dashboard de KPIs Operativos:** Tarjetas resumen por estado comercial/operativo (`Normal`, `Para Corte`, `Para reconexión`, `Cortado`, `Baja Parcial`, `Baja Total`), gráfico de dona porcentual y barras comparativas de intervenciones ejecutadas vs. pendientes por cuadrilla actualizadas en tiempo real vía SignalR.
- **Planificación de Cortes y Reconexiones con Dijkstra:** Gestión de cuadrillas (cambio rápido de rol *Cortador* / *Reconector*), habilitación de suministros cortados como candidatos a reconexión, creación de tickets individuales o reparto masivo equitativo y cálculo automático de rutas óptimas sobre `dbo.Vias` sin cruces diagonales.
- **Monitoreo GPS en Tiempo Real:** Seguimiento en vivo de operarios (coordenadas, velocidad, rumbo, batería), reproducción animada del historial GPS por fecha y tablero de cumplimiento de hoja de ruta.
- **Centro de Reportes Oficiales y Bitácora:** Seis informes técnicos descargables en **PDF** y **Excel/CSV** (Predial, Sector/Manzana, Operaciones/Rutas, Cuadrillas, Suministros y Ejecutivo Global) con registro en la bitácora de auditoría (`/bitacora`).

### Aplicación Móvil (Operaciones en Campo — Android)
- **Acceso y Registro de Operadores:** Inicio de sesión y registro con perfil **Cortador** o **Reconector**.
- **Bandeja de Rutas (`Mis rutas`):** Recepción de hojas de ruta asignadas con secuencia estricta (`1, 2, 3... N`), titular, código de suministro, dirección, estado y coordenadas.
- **Navegación Asistida en Secuencia:** Trazado de la ruta Dijkstra asignada, distancia en tiempo real al objetivo y *Deep Links* hacia **Google Maps** y **Waze** (más modo ensayo/simulación bloqueado para cierres reales).
- **Acta Digital con Antifraude GPS (`RN-01`) y OCR IA:** Validación de proximidad física en radio **≤ 30 metros** (cliente y servidor), registro de estado (*Cortado*, *Reconectado* u *Observado* con 8 motivos estructurados), fotografía de evidencia en Base64 y **lectura automática del medidor mediante IA (Gemini Vision)** con verificación/edición manual.
- **Mapa Catastral Móvil:** Consulta en terreno de manzanas, lotes y tomas de agua con buscador y ficha predial.

### Herramientas Complementarias
- **Migrador WPF (`src/Arquis.Migrador`):** Validador de archivos Shapefile obligatorios, proyección WGS 84, geometrías y conexión SQL Server.
- **Pruebas automatizadas (`tests/` y `Movil/test/`):** Validación de grafo vial Dijkstra, mensajería SignalR, estados de servicio SQL y pruebas unitarias/widget de la app móvil.

## Arquitectura

Arquis separa la interfaz, los servicios y los datos espaciales. Ni el navegador ni la app móvil acceden directamente a SQL Server: toda la comunicación pasa por la API ASP.NET Core, que valida sesión/reglas de negocio, emite notificaciones por SignalR y responde con JSON o GeoJSON.

```mermaid
flowchart TB
    subgraph Clientes[Clientes]
        UI[Visor Web Blazor<br/>Leaflet 2D + WebGL 3D]
        MOB[App Móvil Flutter<br/>Rutas + GPS + Cámara]
    end

    subgraph Servicios[Servicios .NET 10]
        API[Backend Web API + SignalR Hub]
        AUTH[Cookie Auth & RBAC<br/>Admin / Cortador / Reconector]
        GEO[GeoData + Dijkstra + Reportes PDF/CSV]
        OCR[OCR Medidores<br/>Gemini Vision API]
        API --> AUTH
        API --> GEO
        API --> OCR
    end

    subgraph Datos[Datos espaciales]
        SQL[(SQL Server 2022)]
        TABLES[Manzanas · Lotes · Códigos Fijos · Vías]
        OPS[RutasTrabajo · PuntosRuta · TrackingGPS · Bitácoras]
        SQL --- TABLES
        SQL --- OPS
    end

    UI -->|HTTP / SignalR| API
    MOB -->|HTTPS / JSON| API
    GEO --> SQL
    AUTH --> SQL
```

| Componente | Ubicación | Tecnología |
|---|---|---|
| Visor web | `src/Arquis.Frontend` | .NET 10, Blazor, Bootstrap 5, Leaflet, Three.js WebGL |
| API y tiempo real | `src/Arquis.Backend` | .NET 10, ASP.NET Core, EF Core + NTS, SignalR, QuestPDF, Gemini OCR |
| Aplicación móvil | `Movil` | Flutter / Dart, flutter_map, geolocator, image_picker, Dio |
| Migrador de escritorio | `src/Arquis.Migrador` | .NET 10, WPF |
| Base de datos | `02_BaseDatos` y `artifacts` | SQL Server 2022, T-SQL, índices espaciales |
| Pruebas automatizadas | `tests` y `Movil/test` | C# (`RoutingChecks`), Node (`realtime-checks`), Flutter Test, SQL |

## Inicio rápido

### Requisitos

- Windows 10/11.
- [SDK de .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0).
- SQL Server 2022 (local o en contenedor Docker) o LocalDB.
- Docker Desktop *(recomendado para SQL Server, túnel HTTPS temporal y compilación de APK sin instalar Android Studio)*.
- Python 3 *(opcional, para conversión de capas SHP)*.

```powershell
dotnet --version
git clone https://github.com/alecaballero17/visor-datos-sig.git
cd visor-datos-sig
```

### Preparar datos y ejecutar

1. **Base de datos y capas:** Consulta [COMO_EJECUTAR.md](COMO_EJECUTAR.md) para ejecución con LocalDB/SQL Server local o [PRUEBAS_DOCKER.md](PRUEBAS_DOCKER.md) para levantar SQL Server en Docker, cargar los scripts de `artifacts/` y generar el APK conectado vía túnel HTTPS.
2. **Arrancar Backend y Visor Web:**

```powershell
powershell -ExecutionPolicy Bypass -File .\iniciar.ps1
```

- Visor Web: [http://localhost:5180](http://localhost:5180)
- API Health: [http://localhost:5080/health](http://localhost:5080/health)
- Swagger: [http://localhost:5080/swagger](http://localhost:5080/swagger)

Cuenta administrativa inicial: `admin` / `Admin123!`.

### Ejecutar pruebas automatizadas

```powershell
dotnet run --project tests/Arquis.RoutingChecks
node tests/realtime-checks.cjs
```

## Documentación

- [Manual de Usuario (Word)](Manual%20de%20Usuairo.docx)
- [Especificación SRS y Matriz de Cumplimiento](sig-proyecto.md)
- [Plan de Pruebas Integradas](PLAN_PRUEBAS_INTEGRADAS.md)
- [Guía de ejecución local](COMO_EJECUTAR.md)
- [Guía de pruebas con Docker y APK](PRUEBAS_DOCKER.md)
- [Documentación técnica adicional](04_Documentacion/01_ALCANCE_ALFA.md) (`04_Documentacion/`)

## Seguridad y datos

Las capas reales, bases locales, archivos de configuración local (`appsettings.Local.json`, `Movil/.env`), artefactos compilados y registros están excluidos mediante `.gitignore`. Las contraseñas se almacenan con PBKDF2-SHA256 y la API aplica validación geográfica antifraude (`RN-01`) de 30 metros.

## Estado actual (~95%) y pendientes mínimos

El flujo completo **Web → API/Dijkstra → App Móvil (GPS + Cámara + OCR IA) → SQL Server → Reportes/KPIs** se encuentra funcionando y validado en pruebas reales. Los únicos pendientes menores para el cierre al 100% son:

1. **Visor de evidencias en Web:** Mostrar en el panel de monitoreo web la miniatura de la fotografía y la lectura del medidor ya almacenadas en BD/API.
2. **Endurecimiento de API:** Reactivar `[Authorize]` en los controladores de consulta/operación que quedaron abiertos para desarrollo y exigir obligatoriamente coordenadas GPS en el endpoint REST directo de cierre.
3. **Persistencia de sesión móvil:** Guardar la cookie/sesión del operador en almacenamiento seguro del dispositivo para reanudar sin re-login en zonas de baja cobertura.
4. **Automatización E2E en emulador y mejoras menores:** Agregar la prueba automatizada `Movil/integration_test/flujo_operativo_test.dart` como complemento a la validación en dispositivo físico y completar opciones avanzadas del Migrador WPF.

---

Proyecto académico de Sistemas de Información Geográfica. Utiliza los datos cartográficos únicamente con autorización y no los publiques en repositorios públicos.
