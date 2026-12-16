import 'dart:async';
import 'package:flutter/material.dart';
import 'package:flutter_map/flutter_map.dart';
import 'package:geolocator/geolocator.dart';
import 'package:latlong2/latlong.dart';
import '../../../models/ruta_trabajo.dart';
import '../../../models/recorrido_asignado.dart';
import '../../../services/tracking_gps_service.dart';
import '../../../services/rutas_trabajo_service.dart';
import '../../../services/navegacion_externa_service.dart';
import '../../../../auth/models/sesion_usuario.dart';
import '../../widgets/formulario_cierre_orden_modal.dart';

class NavegacionCampoPantalla extends StatefulWidget {
  final RutaTrabajo rutaInicial;
  const NavegacionCampoPantalla({super.key, required this.rutaInicial});
  @override
  State<NavegacionCampoPantalla> createState() =>
      _NavegacionCampoPantallaState();
}

class _NavegacionCampoPantallaState extends State<NavegacionCampoPantalla>
    with WidgetsBindingObserver {
  final _tracking = TrackingGpsService();
  final _service = RutasTrabajoService();
  final _map = MapController();
  RutaTrabajo? _ruta;
  List<LatLng> _recorrido = const [];
  String? _error;
  bool _cargando = true,
      _formulario = false,
      _abriendoMapa = false,
      _gpsOcupado = false;
  Timer? _reloj, _simulacion;
  String? _usuario;
  int _consulta = 0;

  PuntoTrabajo? get _objetivo => _ruta?.siguiente;
  bool get _gpsVigente =>
      TrackingGpsService.posicionVigente(_tracking.ultimaPosicion);
  bool get _ensayo => _tracking.isSimulacionActiva;
  bool get _tienePosicion => _ensayo || _gpsVigente;
  double? get _distancia {
    final punto = _objetivo;
    if (!_tienePosicion || punto == null || !punto.tieneCoordenadas) {
      return null;
    }
    return TrackingGpsService.calcularDistanciaMetros(
      _tracking.latitud,
      _tracking.longitud,
      punto.latitud!,
      punto.longitud!,
    );
  }

  @override
  void initState() {
    super.initState();
    _usuario = SesionUsuario.actual.value?.usuario;
    WidgetsBinding.instance.addObserver(this);
    _tracking.onLocationChanged = (_, _, _, _) {
      if (mounted) setState(() {});
    };
    // Caducar también la distancia visible aunque el receptor deje de entregar lecturas.
    _reloj = Timer.periodic(const Duration(seconds: 1), (_) {
      if (mounted) setState(() {});
    });
    _cargar();
    _reintentarGps();
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    if (state != AppLifecycleState.resumed) {
      _simulacion?.cancel();
      _simulacion = null;
      _tracking.detenerTransmision();
    } else {
      if (!_ensayo) _tracking.iniciarTransmision();
      if (!_formulario) _cargar();
      if (mounted) setState(() {});
    }
  }

  @override
  void dispose() {
    WidgetsBinding.instance.removeObserver(this);
    _reloj?.cancel();
    _simulacion?.cancel();
    _tracking.onLocationChanged = null;
    _tracking.isSimulacionActiva = false;
    final real = _tracking.ultimaPosicion;
    _tracking.latitud = real?.latitude ?? -16.397;
    _tracking.longitud = real?.longitude ?? -60.960;
    _tracking.velocidad = 0;
    if (SesionUsuario.actual.value != null) {
      _tracking.iniciarTransmision();
    }
    _map.dispose();
    super.dispose();
  }

  Future<void> _cargar() async {
    if (_formulario) return;
    final consulta = ++_consulta;
    setState(() {
      _cargando = true;
      _error = null;
    });
    try {
      final ruta = await _service.obtenerDetalleRuta(widget.rutaInicial.id);
      final nombreSesion = SesionUsuario.actual.value?.nombre;
      if (_usuario == null ||
          SesionUsuario.actual.value?.usuario != _usuario ||
          !ruta.perteneceASesion(usuario: _usuario!, nombre: nombreSesion)) {
        throw Exception(
          'La ruta no pertenece a la sesión actual. Regrese a la bandeja.',
        );
      }
      if (!mounted || consulta != _consulta) return;
      _actualizarRuta(ruta);
    } catch (e) {
      if (mounted && consulta == _consulta) {
        setState(() => _error = e.toString().replaceFirst('Exception: ', ''));
      }
    } finally {
      if (mounted && consulta == _consulta) setState(() => _cargando = false);
    }
  }

  Future<void> _reintentarGps() async {
    if (_gpsOcupado) return;
    setState(() => _gpsOcupado = true);
    _simulacion?.cancel();
    _simulacion = null;
    await _tracking.volverAGpsReal();
    if (mounted) setState(() => _gpsOcupado = false);
  }

  Future<void> _navegar(AplicacionNavegacion app) async {
    final punto = _objetivo;
    if (_abriendoMapa || punto == null || !punto.tieneCoordenadas || _ensayo) {
      return;
    }
    setState(() => _abriendoMapa = true);
    try {
      await NavegacionExternaService().navegar(
        punto.latitud!,
        punto.longitud!,
        app: app,
      );
    } catch (e) {
      if (mounted) _mensaje(e.toString());
    } finally {
      if (mounted) setState(() => _abriendoMapa = false);
    }
  }

  Future<void> _atender() async {
    final punto = _objetivo;
    if (_formulario ||
        _cargando ||
        _error != null ||
        punto == null ||
        !punto.tieneCoordenadas ||
        !(_ruta?.puedeAtender ?? false)) {
      return;
    }
    setState(() => _formulario = true);
    try {
      // Releer antes de abrir: otra pantalla/sesión pudo cambiar el estado o la asignación.
      final actual = await _service.obtenerDetalleRuta(_ruta!.id);
      final nombreSesion = SesionUsuario.actual.value?.nombre;
      if (SesionUsuario.actual.value?.usuario != _usuario ||
          !actual.perteneceASesion(usuario: _usuario!, nombre: nombreSesion)) {
        throw Exception(
          'La asignación o la sesión cambió. Regrese a la bandeja.',
        );
      }
      if (!mounted) return;
      _actualizarRuta(actual);
      final siguiente = actual.siguiente;
      if (!actual.puedeAtender || siguiente?.id != punto.id) {
        _mensaje(
          'La ruta cambió. Revise el siguiente punto antes de continuar.',
        );
        return;
      }
      await FormularioCierreOrdenModal.mostrar(
        context: context,
        rutaActiva: actual.toJson(),
        objetivoActual: siguiente!.toJson(),
        onCompletadoExitoso: (_) =>
            _mensaje('Atención registrada. Actualizando la ruta…'),
      );
    } catch (e) {
      if (mounted) _mensaje(e.toString());
    } finally {
      if (mounted) {
        setState(() => _formulario = false);
        await _cargar();
      }
    }
  }

  void _mensaje(String mensaje) => ScaffoldMessenger.of(
    context,
  ).showSnackBar(SnackBar(content: Text(mensaje)));

  void _actualizarRuta(RutaTrabajo ruta) {
    var trazado = leerRecorridoAsignado(ruta.geometriaRutaGeoJson);
    if (trazado.length < 2) {
      final conCoords = ruta.puntos.where((p) => p.tieneCoordenadas).toList();
      if (conCoords.length >= 2) {
        trazado = conCoords
            .map((p) => LatLng(p.latitud!, p.longitud!))
            .toList(growable: false);
      } else if (conCoords.length == 1) {
        final p = conCoords.first;
        trazado = [
          LatLng(p.latitud! - 0.00015, p.longitud! - 0.00015),
          LatLng(p.latitud!, p.longitud!),
        ];
      }
    }
    setState(() {
      _ruta = ruta;
      _recorrido = trazado;
    });
  }

  void _verRecorrido() {
    if (_recorrido.isEmpty) return;
    final limites = LatLngBounds.fromPoints(_recorrido);
    if (limites.southWest == limites.northEast) {
      _map.move(_recorrido.first, 17);
    } else {
      _map.fitCamera(
        CameraFit.bounds(
          bounds: limites,
          padding: const EdgeInsets.all(32),
          maxZoom: 18,
        ),
      );
    }
  }

  void _centrarEnParada(PuntoTrabajo punto) {
    if (punto.tieneCoordenadas) {
      _map.move(LatLng(punto.latitud!, punto.longitud!), 18);
    }
  }

  void _mostrarResumenParada(PuntoTrabajo parada) {
    showModalBottomSheet(
      context: context,
      builder: (ctx) => SafeArea(
        child: Padding(
          padding: const EdgeInsets.all(16),
          child: Column(
            mainAxisSize: MainAxisSize.min,
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Text(
                'Parada #${parada.orden} · ${parada.nombreTitularVisible}',
                style: const TextStyle(fontWeight: FontWeight.bold, fontSize: 16),
              ),
              const SizedBox(height: 6),
              Text('Suministro: ${parada.codigoSuministro ?? "N/A"} · Estado: ${parada.estado}'),
              Text('Dirección: ${parada.direccion ?? "Sin dirección"}'),
              if (parada.montoDeuda != null && parada.montoDeuda! > 0)
                Padding(
                  padding: const EdgeInsets.only(top: 4),
                  child: Text(
                    'Deuda: Bs. ${parada.montoDeuda!.toStringAsFixed(2)}',
                    style: const TextStyle(fontWeight: FontWeight.bold, color: Colors.red),
                  ),
                ),
            ],
          ),
        ),
      ),
    );
  }

  void _mostrarListaCasas() {
    final ruta = _ruta;
    if (ruta == null) return;
    final puntos = ruta.puntos;
    showModalBottomSheet(
      context: context,
      isScrollControlled: true,
      shape: const RoundedRectangleBorder(
        borderRadius: BorderRadius.vertical(top: Radius.circular(16)),
      ),
      builder: (ctx) {
        return DraggableScrollableSheet(
          initialChildSize: 0.6,
          minChildSize: 0.3,
          maxChildSize: 0.9,
          expand: false,
          builder: (context, scrollController) {
            return Column(
              children: [
                Container(
                  margin: const EdgeInsets.symmetric(vertical: 8),
                  height: 4,
                  width: 40,
                  decoration: BoxDecoration(
                    color: Colors.grey[400],
                    borderRadius: BorderRadius.circular(2),
                  ),
                ),
                Padding(
                  padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 4),
                  child: Row(
                    mainAxisAlignment: MainAxisAlignment.spaceBetween,
                    children: [
                      Column(
                        crossAxisAlignment: CrossAxisAlignment.start,
                        children: [
                          Text(
                            'Ruta Óptima · ${ruta.codigo}',
                            style: const TextStyle(fontWeight: FontWeight.bold, fontSize: 16),
                          ),
                          Text(
                            '${ruta.atendidos}/${puntos.length} atendidos · Recorrido secuencial Dijkstra',
                            style: TextStyle(color: Colors.grey[600], fontSize: 12),
                          ),
                        ],
                      ),
                      IconButton(
                        icon: const Icon(Icons.close),
                        onPressed: () => Navigator.pop(ctx),
                      ),
                    ],
                  ),
                ),
                const Divider(height: 1),
                Expanded(
                  child: puntos.isEmpty
                      ? const Center(child: Text('No hay paradas asignadas'))
                      : ListView.separated(
                          controller: scrollController,
                          itemCount: puntos.length,
                          separatorBuilder: (_, __) => const Divider(height: 1),
                          itemBuilder: (_, index) {
                            final p = puntos[index];
                            final esObjetivo = p.id == _objetivo?.id;
                            final colorBadge = p.atendido
                                ? Colors.green
                                : esObjetivo
                                    ? Colors.red
                                    : Colors.blueGrey;
                            return ListTile(
                              leading: CircleAvatar(
                                backgroundColor: colorBadge,
                                child: Text('${p.orden}', style: const TextStyle(color: Colors.white, fontWeight: FontWeight.bold)),
                              ),
                              title: Row(
                                children: [
                                  Expanded(
                                    child: Text(
                                      '${p.orden}. ${p.nombreTitularVisible}',
                                      style: TextStyle(
                                        fontWeight: esObjetivo ? FontWeight.bold : FontWeight.w500,
                                        color: esObjetivo ? Colors.red[900] : null,
                                      ),
                                    ),
                                  ),
                                  if (p.montoDeuda != null && p.montoDeuda! > 0)
                                    Text(
                                      'Bs. ${p.montoDeuda!.toStringAsFixed(2)}',
                                      style: const TextStyle(fontWeight: FontWeight.bold, color: Colors.red, fontSize: 12),
                                    ),
                                ],
                              ),
                              subtitle: Column(
                                crossAxisAlignment: CrossAxisAlignment.start,
                                children: [
                                  Text(p.direccion ?? 'Sin dirección', style: const TextStyle(fontSize: 12)),
                                  Text(
                                    'Suministro: ${p.codigoSuministro ?? "N/A"} · Estado: ${p.estado}',
                                    style: TextStyle(fontSize: 11, color: Colors.grey[600]),
                                  ),
                                ],
                              ),
                              trailing: p.tieneCoordenadas
                                  ? IconButton(
                                      icon: const Icon(Icons.my_location, size: 20),
                                      tooltip: 'Centrar en mapa',
                                      onPressed: () {
                                        Navigator.pop(ctx);
                                        _centrarEnParada(p);
                                      },
                                    )
                                  : const Icon(Icons.location_off, color: Colors.grey, size: 20),
                              onTap: () {
                                Navigator.pop(ctx);
                                _centrarEnParada(p);
                              },
                            );
                          },
                        ),
                ),
              ],
            );
          },
        );
      },
    );
  }

  @override
  Widget build(BuildContext context) {
    final punto = _objetivo;
    final distancia = _distancia;
    final posicion = _tracking.ultimaPosicion;
    final destinoValido = punto?.tieneCoordenadas ?? false;
    final centro = _tienePosicion
        ? LatLng(_tracking.latitud, _tracking.longitud)
        : destinoValido
        ? LatLng(punto!.latitud!, punto.longitud!)
        : const LatLng(-16.397, -60.960);
    return Scaffold(
      appBar: AppBar(
        title: Text(
          _ensayo ? 'ENSAYO · sin registro operativo' : 'Atención en secuencia',
        ),
        actions: [
          IconButton(
            tooltip: 'Lista de casas en ruta',
            onPressed: _cargando || _ruta == null
                ? null
                : _mostrarListaCasas,
            icon: const Icon(Icons.format_list_numbered),
          ),
          IconButton(
            tooltip: 'Ver recorrido asignado',
            onPressed: _cargando || _error != null || _recorrido.isEmpty
                ? null
                : _verRecorrido,
            icon: const Icon(Icons.route),
          ),
          IconButton(
            tooltip: 'Actualizar ruta',
            onPressed: _cargando || _formulario ? null : _cargar,
            icon: const Icon(Icons.refresh),
          ),
        ],
      ),
      body: _cargando
          ? const Center(child: CircularProgressIndicator())
          : _error != null
          ? Center(
              child: Column(
                mainAxisSize: MainAxisSize.min,
                children: [
                  Text(_error!),
                  TextButton(
                    onPressed: _cargar,
                    child: const Text('Reintentar'),
                  ),
                  TextButton(
                    onPressed: () => Navigator.pop(context),
                    child: const Text('Volver a la bandeja'),
                  ),
                ],
              ),
            )
          : Column(
              children: [
                Padding(
                  padding: const EdgeInsets.fromLTRB(8, 8, 8, 0),
                  child: Text(
                    _recorrido.isEmpty
                        ? 'Esta asignación no incluye un recorrido válido. Se muestran sus paradas.'
                        : 'Línea azul: recorrido Dijkstra asignado por administración.',
                    style: TextStyle(
                      color: _recorrido.isEmpty ? Colors.orange : Colors.blue,
                    ),
                  ),
                ),
                Padding(
                  padding: const EdgeInsets.all(8),
                  child: Column(
                    children: [
                      Text(
                        _ensayo
                            ? 'Posición simulada. No se transmite ni permite cierres.'
                            : _tracking.ultimoError ??
                                  (!_gpsVigente
                                      ? 'GPS ausente o caducado. Reintente.'
                                      : 'GPS ±${posicion!.accuracy.toStringAsFixed(0)} m · ${posicion.timestamp.toLocal()}'),
                      ),
                      Wrap(
                        alignment: WrapAlignment.center,
                        children: [
                          TextButton(
                            onPressed: _gpsOcupado ? null : _reintentarGps,
                            child: Text(
                              _gpsOcupado
                                  ? 'Obteniendo GPS…'
                                  : _ensayo
                                  ? 'Volver a GPS real'
                                  : 'Reintentar GPS',
                            ),
                          ),
                          TextButton(
                            onPressed: () => Geolocator.openAppSettings(),
                            child: const Text('Permisos'),
                          ),
                          TextButton(
                            onPressed: () => Geolocator.openLocationSettings(),
                            child: const Text('Ajustes GPS'),
                          ),
                        ],
                      ),
                    ],
                  ),
                ),
                Expanded(
                  child: FlutterMap(
                    mapController: _map,
                    options: MapOptions(
                      initialCenter: centro,
                      initialZoom: 16,
                      onMapReady: _verRecorrido,
                    ),
                    children: [
                      TileLayer(
                        urlTemplate:
                            'https://tile.openstreetmap.org/{z}/{x}/{y}.png',
                        userAgentPackageName: 'com.arquis.alfa',
                      ),
                      if (_recorrido.isNotEmpty || (_tienePosicion && destinoValido))
                        PolylineLayer(
                          polylines: [
                            if (_recorrido.isNotEmpty)
                              Polyline(
                                points: _recorrido,
                                color: Colors.blue,
                                strokeWidth: 5,
                                borderColor: Colors.white,
                                borderStrokeWidth: 2,
                              ),
                            if (_tienePosicion && destinoValido)
                              Polyline(
                                points: [
                                  LatLng(_tracking.latitud, _tracking.longitud),
                                  LatLng(punto!.latitud!, punto.longitud!),
                                ],
                                color: Colors.deepOrange,
                                strokeWidth: 3.5,
                                borderColor: Colors.white,
                                borderStrokeWidth: 1.5,
                              ),
                          ],
                        ),
                      MarkerLayer(
                        markers: [
                          if (_tienePosicion)
                            Marker(
                              point: centro,
                              width: 40,
                              height: 40,
                              child: Icon(
                                Icons.my_location,
                                color: _ensayo ? Colors.amber : Colors.blue,
                              ),
                            ),
                          for (final parada
                              in _ruta?.puntos ?? <PuntoTrabajo>[])
                            if (parada.tieneCoordenadas)
                              Marker(
                                point: LatLng(
                                  parada.latitud!,
                                  parada.longitud!,
                                ),
                                width: 120,
                                height: 54,
                                child: GestureDetector(
                                  onTap: () => _mostrarResumenParada(parada),
                                  child: Column(
                                    mainAxisSize: MainAxisSize.min,
                                    children: [
                                      Container(
                                        padding: const EdgeInsets.symmetric(horizontal: 5, vertical: 1),
                                        decoration: BoxDecoration(
                                          color: Colors.white.withValues(alpha: 0.92),
                                          borderRadius: BorderRadius.circular(4),
                                          border: Border.all(color: Colors.black26, width: 0.5),
                                        ),
                                        child: Text(
                                          '${parada.orden}. ${parada.nombreTitularVisible}',
                                          maxLines: 1,
                                          overflow: TextOverflow.ellipsis,
                                          style: const TextStyle(
                                            fontSize: 9.5,
                                            fontWeight: FontWeight.bold,
                                            color: Colors.black87,
                                          ),
                                        ),
                                      ),
                                      const SizedBox(height: 2),
                                      CircleAvatar(
                                        radius: 14,
                                        backgroundColor: parada.atendido
                                            ? Colors.green
                                            : parada.id == punto?.id
                                            ? Colors.red
                                            : Colors.blueGrey,
                                        child: Text(
                                          '${parada.orden}',
                                          style: const TextStyle(color: Colors.white, fontSize: 12, fontWeight: FontWeight.bold),
                                        ),
                                      ),
                                    ],
                                  ),
                                ),
                              ),
                        ],
                      ),
                    ],
                  ),
                ),
                SafeArea(
                  top: false,
                  child: Padding(
                    padding: const EdgeInsets.all(12),
                    child: Column(
                      mainAxisSize: MainAxisSize.min,
                      crossAxisAlignment: CrossAxisAlignment.stretch,
                      children: [
                        Row(
                          mainAxisAlignment: MainAxisAlignment.spaceBetween,
                          children: [
                            Text(
                              '${_ruta?.codigo} · ${_ruta?.atendidos ?? 0}/${_ruta?.puntos.length ?? 0} atendidos',
                              style: const TextStyle(fontWeight: FontWeight.bold),
                            ),
                            TextButton.icon(
                              style: TextButton.styleFrom(
                                visualDensity: VisualDensity.compact,
                                padding: EdgeInsets.zero,
                              ),
                              onPressed: _ruta == null ? null : _mostrarListaCasas,
                              icon: const Icon(Icons.list_alt, size: 16),
                              label: const Text(
                                'Ver todas las casas',
                                style: TextStyle(fontSize: 12),
                              ),
                            ),
                          ],
                        ),
                        if (_ruta != null)
                          LinearProgressIndicator(
                            value: _ruta!.puntos.isEmpty
                                ? 0
                                : _ruta!.atendidos / _ruta!.puntos.length,
                          ),
                        if (punto != null &&
                            (_ruta?.puedeAtender ?? false)) ...[
                          Text(
                            '${punto.orden}. ${punto.nombreTitularVisible}',
                            style: const TextStyle(
                              fontWeight: FontWeight.bold,
                              fontSize: 15,
                            ),
                          ),
                          Text(
                            'Suministro: ${punto.codigoSuministro ?? "—"} · ${punto.direccion ?? "Sin dirección"}',
                            style: TextStyle(fontSize: 12, color: Colors.grey[700]),
                          ),
                          Text(
                            !destinoValido
                                ? 'Destino sin coordenadas válidas. Solicite corregir la asignación.'
                                : distancia == null
                                ? 'GPS pendiente · Puede registrar la atención de esta parada'
                                : 'Distancia al predio: ${TrackingGpsService.formatearDistancia(distancia)}',
                          ),
                          Row(
                            children: [
                              Expanded(
                                child: FilledButton.icon(
                                  onPressed:
                                      !destinoValido || _ensayo || _abriendoMapa
                                      ? null
                                      : () => _navegar(
                                          AplicacionNavegacion.googleMaps,
                                        ),
                                  icon: const Icon(Icons.directions),
                                  label: const Text('Navegar'),
                                ),
                              ),
                              TextButton(
                                onPressed:
                                    !destinoValido || _ensayo || _abriendoMapa
                                    ? null
                                    : () => _navegar(AplicacionNavegacion.waze),
                                child: const Text('Waze'),
                              ),
                            ],
                          ),
                          FilledButton(
                            onPressed:
                                _formulario ||
                                    !destinoValido
                                ? null
                                : _atender,
                            child: const Text('Registrar atención (Cortar / Reconectar)'),
                          ),
                        ] else
                          Text(
                            _ruta?.puntos.isEmpty ?? true
                                ? 'Ruta sin paradas'
                                : 'Ruta finalizada o cancelada',
                          ),
                      ],
                    ),
                  ),
                ),
              ],
            ),
    );
  }
}
