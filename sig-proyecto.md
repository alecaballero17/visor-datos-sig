# **Specification de Requerimientos Funcionales (SRS)**

# **GeoIT Operaciones \- Sistema de Gestión de Cortes y Reconexiones de Agua**

# **1\. Ficha del Proyecto y Generalidades**

| Parámetro | Detalle del Proyecto |
| :---- | :---- |
| **Materia** | Sistemas de Información Geográfica (SIG 2/2026) |
| **Docente** | Ing. Ubaldo Perez |
| **Proyecto** | GeoIT Operaciones / GeoConsulta \- Visor Catastral y Operaciones Móviles |
| **Plataformas** | Plataforma Web (Administración/Monitoreo) y Aplicación Móvil (Operaciones Campo) |
| **Estado** | Implementado (~95% — Operativo E2E con ajustes mínimos pendientes) |

## **1.1. Objetivo General**

Desarrollar e implementar un sistema georreferenciado integrado (Web y Móvil) para la gestión territorial de cortes y reconexiones de agua potable. La solución optimiza la planificación de cuadrillas, automatiza la asignación de rutas mediante algoritmos de red vial y garantiza el registro auditable de evidencias en terreno con validación antifraude.

---

# **2\. Requerimientos Funcionales \- Aplicación Web (Administración y Monitoreo)**

El módulo web centraliza el análisis territorial, la planificación operativa y la supervisión del personal técnico.

## **RF-WEB-01: Autenticación y Control de Sesión**

* **Descripción**: El sistema debe proveer un mecanismo seguro de inicio y cierre de sesión para usuarios con rol de Administrador o Supervisor Operativo.  
* **Criterios de Aceptación**:  
  * Autenticación basada en credenciales cifradas (Usuario / Contraseña).  
  * Control de acceso basado en roles (RBAC) restrictivo a funciones administrativas.  
  * Cierre automático de sesión tras 15 minutos de inactividad.

## **RF-WEB-02: Dashboard General y Métricas Operativas**

* **Descripción**: Panel de control con indicadores clave de rendimiento (KPIs) sobre el estado de las conexiones.  
* **Tarjetas de Resumen**:  
  * Total de conexiones catastradas.  
  * Conexiones en estado Normal.  
  * Conexiones programadas Para Corte.  
  * Conexiones en estado Cortado.  
  * Conexiones en Baja Parcial.  
  * Conexiones en Baja Total.  
* **Componentes Gráficos**:  
  * Gráfico de Barras: Comparativa de intervenciones ejecutadas vs. pendientes por cuadrilla.  
  * Gráfico de Dona: Distribución porcentual del estado de las conexiones del municipio.

## **RF-WEB-03: Visor Geográfico Catastral 2D y 3D**

* **Descripción**: Mapeo interactivo de la infraestructura catastral con capacidad de renderizado tridimensional.  
* **Capas Vectores**:  
  * Códigos fijos (puntos de acometida) clasificados semánticamente por color según estado comercial/operativo.  
  * Manzanas y Lotes (polígonos catastrales con dimensiones).  
  * Red de vías y calles (`dbo.Vias`).  
* **Mapas Base (Basemaps)**: Alternancia dinámica entre OpenStreetMap y Google Maps (Satélite/Híbrido).  
* **Navegación espacial**:  
  * Alternancia fluida entre visualización 2D y 3D (WebGL) con controles de inclinación (pitch) y rotación (bearing).  
  * Módulo de búsqueda rápida por Código Fijo o Nombre de Cliente con centrado automático de cámara (Fly-to).

## **RF-WEB-04: Planificación Operativa y Asignación de Tareas**

* **Descripción**: Módulo para la creación de órdenes de trabajo masivas e individuales (Cortes y Reconexiones).  
* **Flujo Operativo**:  
  * Selección del tipo de trabajo: Asignación de Cortes o Asignación de Reconexiones.  
  * Seleccionar operario o cuadrilla de campo responsable.  
  * Definición del volumen de trabajo (cantidad de códigos fijos a intervenir).  
  * Cálculo automático del punto de partida óptimo sobre la red vial (con soporte opcional en API para coordenadas de partida personalizadas).

## **RF-WEB-05: Optimización de Rutas mediante Red Vial**

* **Descripción**: Motor de cálculo de trayectorias eficientes basado en la topología de la ciudad.  
* **Criterios Técnicos**:  
  * Cálculo de la ruta óptima utilizando el **Algoritmo de Dijkstra** sobre la tabla topológica de calles (`dbo.Vias`).  
  * Ordenamiento secuencial estricto de puntos de parada (1, 2, 3... N).  
  * Restricción topológica: La ruta debe circular exclusivamente sobre ejes viales, prohibiendo el cruce o cruce diagonal de manzanas catastrales.  
  * Persistencia de la secuencia asignada en la base de datos centralizada para su consumo automático por la app móvil.

## **RF-WEB-06: Monitoreo y Seguimiento de Personal en Campo**

* **Descripción**: Módulo de telemetría e inspección del recorrido de los técnicos.  
* **Funcionalidades**:  
  * Visualización en vivo o histórica del recorrido de cada operario.  
  * Renderizado del trazo GPS con marcas de tiempo (timestamps) y registro de velocidad de avance.  
  * Panel lateral con porcentaje de cumplimiento de la hoja de ruta asignada.

---

# **3\. Requerimientos Funcionales \- Aplicación Móvil (Operaciones en Campo)**

Herramienta nativa/híbrida para teléfonos inteligentes utilizada por las cuadrillas de corte y reconexión.

## **RF-MOB-01: Autenticación de Operadores en Campo**

* **Descripción**: Control de acceso para técnicos en terreno.  
* **Criterios de Aceptación**:  
  * Identificación individual con perfil asignado: **Cortador** o **Reconector**.  
  * Carga de token de sesión para trabajo en zonas de baja cobertura.

## **RF-MOB-02: Bandeja de Trabajo y Lista de Órdenes Asignadas**

* **Descripción**: Vista principal del operario con su ruta programada del día.  
* **Estructura**:  
  * Presentación cronológica y secuencial de los puntos (1, 2, 3... N) según la optimización de la web.  
  * Ficha descriptiva por punto: Nombre del cliente, Código Fijo, Dirección, Estado actual y Coordenadas geográficas.

## **RF-MOB-03: Georreferenciación y Navegación Asistida**

* **Descripción**: Guía de traslado del técnico desde su posición actual hacia el siguiente servicio.  
* **Componentes**:  
  * Captura en tiempo real del GPS del dispositivo para calcular la distancia en metros/kilómetros al objetivo.  
  * Botón **"Navegar"**: Integración mediante *Deep Links* hacia aplicaciones externas de navegación (Google Maps / Waze) para recibir instrucciones turn-by-turn.

## **RF-MOB-04: Registro Operativo y Captura de Evidencias en Terreno**

* **Descripción**: Formulario digital de cierre de orden de trabajo.  
* **Campos del Registro**:  
  * Estado final de la intervención: **Cortado** / **Reconectado** u **Observado** (Impedimento técnico/social).  
  * Lectura del medidor o nivel de avance actual.  
  * Campo de texto para observaciones estructuradas (ej. "Casa cerrada", "Medidor no visible", "Perro agresivo").  
  * Módulo de cámara: Captura de evidencia fotográfica (1 fotografía optimizada en Base64 para respaldo visual y entrada de lectura automática OCR, opcional como mecanismo de contingencia).

## **RF-MOB-05: Validación Geográfica y Temporal Antifraude**

* **Descripción**: Mecanismo de auditoría pasiva para garantizar el trabajo físico real.  
* **Funcionamiento**:  
  * En el instante exacto en que se presiona "Guardar Registro", la aplicación captura de forma automatizada e inalterable: la fecha/hora del dispositivo y las coordenadas GPS instantáneas.  
  * Estos datos se adjuntan al paquete de la orden de trabajo para corroborar que el técnico estaba a una distancia válida del código fijo.

## **RF-MOB-06: Reconocimiento Óptico de Caracteres (OCR) del Medidor (Avanzado)**

* **Descripción**: Módulo de inteligencia artificial para lectura automática del medidor de agua.  
* **Funcionamiento**: Escaneo automático de los dígitos de la carátula del medidor a partir de la fotografía tomada desde la app móvil (procesada vía API con **Gemini Vision — `gemini-3.5-flash-lite`**), rellenando automáticamente el campo "Lectura del Medidor" con indicador de confianza y permitiendo verificación/edición manual para minimizar errores humanos de digitación.

---

# **4\. Requisitos No Funcionales y Reglas de Negocio**

## **4.1. Requisitos No Funcionales (RNF)**

\+------------------------------------------------------------------------------------+

\| REQUISITOS NO FUNCIONALES DE ARQUITECTURA Y DESEMPEÑO                             \|

\+---------------------+--------------------------------------------------------------+

\| RNF-01: Precisión y \| El algoritmo de ruteo debe conectarse a la capa de red vial  \|

\| Topología Vial      \| dbo.Vias (grafo bidireccional según esquema catastral) sin   \|

\|                     \| cruces diagonales fuera de los ejes viales.                  \|

\+---------------------+--------------------------------------------------------------+

\| RNF-02: Interfaz y  \| El visor WebGL debe mantener una tasa constante \>= 30 FPS   \|

\| Rendimiento WebGL   \| durante la renderización de modelos 3D y capas vectoriales. \|

\+---------------------+--------------------------------------------------------------+

\| RNF-03: Latencia y  \| Sincronización de registros móviles hacia la base de datos   \|

\| Sincronización      \| centralizada en menos de 3 segundos con conexión LTE/5G.     \|

\+---------------------+--------------------------------------------------------------+

## **4.2. Reglas de Negocio (RN)**

1. **RN-01: Obligatoriedad de Validación Geográfica Antifraude**  
   * No se aceptará ningún registro de corte, reconexión u observación si la distancia entre la coordenada del registro del móvil y la coordenada del código fijo catastrado supera el radio de tolerancia de **30 metros**. La solicitud será rechazada por el sistema impidiendo el reporte falso.  
2. **RN-02: Paquete Estándar de Entregables del Proyecto**  
   * El proyecto deberá ser entregado formalmente incluyendo:  
     * Documentación Técnica y Funcional (Manuales de Usuario y Arquitectura).  
     * Scripts de Base de Datos Espacial (Definición de tablas `dbo.Vias`, catastro, triggers e índices espaciales PostGIS/SQL Server Spatial).  
     * Código Fuente completo compilable tanto de la solución Web como de la App Móvil.  
     * Repositorio de código o enlace centralizado en la nube con empaquetado para despliegue en servidor web.

---

# **5\. Matriz de Seguimiento y Estado de Ejecución del Proyecto (~95%)**

A continuación se detalla el estado real de cumplimiento y la arquitectura implementada en la plataforma. Los **12 requerimientos funcionales** (6 Web y 6 Móvil) se encuentran implementados y validados en operación real:

### **5.1. Plataforma Web (Administración y Monitoreo) — ~98%**

| Código | Requisito Funcional | Estado | Grado | Detalles de la Implementación Técnica y Ajustes Mínimos |
| :--- | :--- | :---: | :---: | :--- |
| **RF-WEB-01** | Autenticación y Control de Sesión | **Completado*** | **95%** | Cookie segura (`Arquis.Auth`), PBKDF2-SHA256, roles RBAC (`Administrador`, `Consultor`, `Cortador`, `Reconector`), bloqueo cruzado Web/Móvil y **cierre automático tras 15 minutos de inactividad** (`ExpireTimeSpan = TimeSpan.FromMinutes(15)`). *Pendiente menor:* reactivar `[Authorize]` en controladores de consulta/operación que quedaron abiertos durante desarrollo. |
| **RF-WEB-02** | Dashboard General y Métricas Operativas | **Completado** | **100%** | Tarjetas de resumen (Total, Normal, Para Corte, Para Reconexión, Cortado, Baja Parcial, Baja Total), gráfico de dona porcentual y barras comparativas de intervenciones ejecutadas vs. pendientes por cuadrilla en `DashboardController.cs` y `DashboardKpiModal.razor` con refresco SignalR. |
| **RF-WEB-03** | Visor Geográfico Catastral 2D y 3D | **Completado** | **100%** | **Doble motor integrado**: Visor 2D (Leaflet) para gestión y catastro rápido, y **Motor WebGL Nativo 3D** (`webglEngine.js` con Three.js) con extrusión de lotes/manzanas, acometidas por estado, basemaps OSM/Google Satélite, controles de **Pitch** y **Bearing**, y búsqueda rápida con *Fly-to*. |
| **RF-WEB-04** | Planificación Operativa y Asignación | **Completado** | **100%** | Creación individual y masiva equitativa de tickets de corte y reconexión (`AsignarCortesView.razor`, `AsignarReconexionesView.razor`), filtros por UV/MZA, habilitación de candidatos a reconexión y cálculo automático de partida óptima (con soporte opcional en API para partida fija). |
| **RF-WEB-05** | Optimización de Rutas mediante Red Vial | **Completado** | **100%** | Algoritmo de Dijkstra sobre la topología vial `dbo.Vias` (`DijkstraRoutingService.cs`), ordenamiento secuencial estricto ($1, 2, 3\dots N$) sobre ejes de calle prohibiendo cruces diagonales, cálculo de distancias/tiempos, persistencia GeoJSON y suite automatizada `Arquis.RoutingChecks`. |
| **RF-WEB-06** | Monitoreo y Seguimiento de Personal | **Completado*** | **95%** | Telemetría en `MonitoreoGpsView.razor`: **modo en vivo** (GPS, velocidad, rumbo, batería vía SignalR), **modo histórico** con reproductor animado y timestamps, y **panel de cumplimiento de hoja de ruta** + Centro de Reportes PDF/CSV y Bitácora. *Pendiente menor:* renderizar en la vista web la miniatura fotográfica (`FotosEvidenciasJson`) y la lectura (`LecturaMedidor`) ya almacenadas en BD/API. |

### **5.2. Aplicación Móvil (Operaciones en Campo - Flutter) — ~95%**

| Código | Requisito Funcional | Estado | Grado | Detalles de la Implementación Técnica y Ajustes Mínimos |
| :--- | :--- | :---: | :---: | :--- |
| **RF-MOB-01** | Autenticación de Operadores | **Operativo*** | **85%** | Inicio de sesión y registro con perfil **Cortador** o **Reconector** (`auth_pantalla_inicio.dart`, `auth_service.dart`, `auth_interceptor.dart`) y validación exclusiva para móvil en API. *Pendiente menor:* persistir la cookie de sesión en almacenamiento local seguro (`shared_preferences`/`flutter_secure_storage`) para reanudar tras cerrar la app. |
| **RF-MOB-02** | Bandeja de Trabajo y Órdenes Asignadas | **Completado** | **100%** | Pantalla `BandejaRutasPantalla` (`bandeja_rutas_pantalla.dart`) con listado cronológico de rutas asignadas, progreso (`atendidos/total`), despliegue secuencial estricto ($1, 2, 3\dots N$) con titular, código fijo, dirección, estado y coordenadas, más acceso al mapa catastral móvil. |
| **RF-MOB-03** | Georreferenciación y Navegación Asistida | **Completado** | **100%** | Pantalla `NavegacionCampoPantalla` (`navegacion_campo_pantalla.dart`) con trazado azul Dijkstra, GPS en tiempo real, cálculo de distancia restante y botón **"Navegar"** con *Deep Links* (`NavegacionExternaService`) hacia **Google Maps** y **Waze**. |
| **RF-MOB-04** | Registro Operativo y Evidencias | **Completado** | **100%** | Modal completo `FormularioCierreOrdenModal` con selector (*Cortado/Reconectado* vs *Observado* con catálogo estructurado de 8 motivos), campo numérico de *Lectura del medidor*, constancia técnica y captura de fotografía en Base64 (`image_picker` con preview, repetición y eliminación). |
| **RF-MOB-05** | Validación Antifraude (Radio 30 m) | **Completado*** | **95%** | Doble anillo de validación: en móvil exige GPS real reciente (< 10 s), bloquea modo ensayo y exige distancia $\le 30\text{ m}$; en backend (`RutasTrabajoController.cs`) rechaza con HTTP 400 cualquier registro con $d > 30\text{ m}$ (`RN-01`). *Pendiente menor:* exigir obligatoriamente `LatitudMovil`/`LongitudMovil` no nulos cuando se invoca el endpoint REST directamente fuera de la app. |
| **RF-MOB-06** | OCR del Medidor con IA | **Completado** | **100%** | Implementado y probado en campo con **Gemini Vision (`gemini-3.5-flash-lite`)** mediante `OcrController.cs`, `LecturaMedidorOcrService.cs` y `lectura_ocr_service.dart`: extrae y autocompleta automáticamente el valor del medidor desde la fotografía con indicador de confianza y edición manual. |

### **5.3. Resumen Ejecutivo de Avance y Pendientes Mínimos**

* **Avance Global Consolidado:** **~95%** (Plataforma Web ~98%, App Móvil ~95%, Documentación/Manual de Usuario y Scripts BD completos).
* **Ajustes mínimos restantes para el 100%:**
  1. Reactivar `[Authorize]` en controladores API de desarrollo y hacer obligatorias las coordenadas GPS al consumir el endpoint REST directo de cierre.
  2. Mostrar en la interfaz web las fotografías (`FotosEvidenciasJson`) y lecturas (`LecturaMedidor`) ya guardadas en SQL Server.
  3. Persistir la cookie de sesión en el almacenamiento local del dispositivo móvil (`RF-MOB-01`).
  4. Incorporar prueba automatizada `Movil/integration_test/flujo_operativo_test.dart` como complemento a las pruebas unitarias/widget existentes y pruebas en dispositivo físico.


