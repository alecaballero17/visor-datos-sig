import 'package:flutter/material.dart';
import 'package:flutter_map/flutter_map.dart';
import 'package:latlong2/latlong.dart';
import '../models/ruta_trabajo.dart';
import '../models/recorrido_asignado.dart';
import '../services/mapa_service.dart';
import '../services/rutas_trabajo_service.dart';
import '../../auth/models/sesion_usuario.dart';

class MapaController {
  final MapaService _mapaService = MapaService();
  final RutasTrabajoService _rutasService = RutasTrabajoService();
  
  bool isCargando = false;
  String? errorMensaje;
  
  // Capas disponibles
  List<Polygon> poligonosManzanas = [];
  bool mostrarManzanas = true;

  List<Polygon> poligonosLotes = [];
  bool mostrarLotes = true;

  List<Marker> marcadoresAgua = [];
  bool mostrarAgua = true;

  List<Polyline> lineasVias = [];
  bool mostrarVias = true;

  List<Polyline> lineasRutasAsignadas = [];
  List<Marker> marcadoresRutasAsignadas = [];
  bool mostrarRutasEnMapa = true;

  List<Map<String, dynamic>> _rawLotes = [];
  List<Map<String, dynamic>> _rawManzanas = [];
  List<Map<String, dynamic>> _rawAgua = [];

  // Centro de datos SIG urbano de San Ignacio de Velasco
  static const LatLng centroSigSanIgnacio = LatLng(-16.400, -60.960);
  static const String bboxSanIgnacioUrbano = '-60.985,-16.425,-60.935,-16.365';

  Function(Map<String, dynamic>)? onFeatureSelected;

  Future<void> cargarCapasEnVista(
    MapCamera? camera, 
    Function(VoidCallback) actualizar,
    {Function(Map<String, dynamic>)? onFeatureTap}
  ) async {
    if (onFeatureTap != null) onFeatureSelected = onFeatureTap;

    actualizar(() {
      isCargando = true;
      errorMensaje = null;
    });

    try {
      String bbox = bboxSanIgnacioUrbano;
      if (camera != null) {
        final b = camera.visibleBounds;
        // Si la cámara está en el sector de San Ignacio (-61 a -60, -17 a -16), usar su bbox visible
        if (b.west >= -61.5 && b.east <= -60.0 && b.south >= -17.0 && b.north <= -15.8) {
          bbox = '${b.west},${b.south},${b.east},${b.north}';
        }
      }

      final List<Polygon> nuevosPoligonosMza = [];
      final List<Polygon> nuevosPoligonosLotes = [];
      final List<Marker> nuevosMarcadoresAgua = [];
      final List<Polyline> nuevasLineasVias = [];
      final List<Map<String, dynamic>> nuevosRawMza = [];
      final List<Map<String, dynamic>> nuevosRawLotes = [];
      final List<Map<String, dynamic>> nuevosRawAgua = [];

      // 1. Cargar Manzanas si están activas
      if (mostrarManzanas) {
        final responseMza = await _mapaService.obtenerGeoJsonCapa('manzanas', bbox);
        if (responseMza is Map<String, dynamic> && responseMza['features'] is List) {
          final features = responseMza['features'] as List;
          for (final f in features) {
            if (f is Map) nuevosRawMza.add(Map<String, dynamic>.from(f));
          }
          nuevosPoligonosMza.addAll(_parsearPoligonos(
            features, 
            fillColor: const Color(0xFFDC2626).withValues(alpha: 0.08),
            borderColor: const Color(0xFFDC2626).withValues(alpha: 0.7),
            borderWidth: 2.0,
          ));
        }
      }

      // 2. Cargar Lotes si están activos
      if (mostrarLotes) {
        final responseLotes = await _mapaService.obtenerGeoJsonCapa('lotes', bbox);
        if (responseLotes is Map<String, dynamic> && responseLotes['features'] is List) {
          final features = responseLotes['features'] as List;
          for (final f in features) {
            if (f is Map) nuevosRawLotes.add(Map<String, dynamic>.from(f));
          }
          nuevosPoligonosLotes.addAll(_parsearPoligonos(
            features, 
            fillColor: const Color(0xFF0284C7).withValues(alpha: 0.08),
            borderColor: const Color(0xFF0284C7).withValues(alpha: 0.6),
            borderWidth: 1.2,
          ));
        }
      }

      // 3. Cargar Vías si están activas
      if (mostrarVias) {
        final responseVias = await _mapaService.obtenerGeoJsonCapa('vias', bbox);
        if (responseVias is Map<String, dynamic> && responseVias['features'] is List) {
          final features = responseVias['features'] as List;
          nuevasLineasVias.addAll(_parsearVias(features));
        }
      }

      // 4. Cargar Códigos Fijos / Agua Potable si están activos
      if (mostrarAgua) {
        final responseAgua = await _mapaService.obtenerGeoJsonCapa('codigosfijos', bbox);
        if (responseAgua is Map<String, dynamic> && responseAgua['features'] is List) {
          final features = responseAgua['features'] as List;
          for (final f in features) {
            if (f is Map) nuevosRawAgua.add(Map<String, dynamic>.from(f));
          }
          nuevosMarcadoresAgua.addAll(_parsearMarcadoresAgua(features));
        }
      }

      // 5. Cargar Rutas Asignadas al Operario para mostrarlas sobre el mapa
      final List<Polyline> nuevasRutasLineas = [];
      final List<Marker> nuevosRutasMarcadores = [];
      if (mostrarRutasEnMapa) {
        final sesion = SesionUsuario.actual.value;
        if (sesion != null && sesion.usuario.trim().isNotEmpty) {
          try {
            final rutas = await _rutasService.obtenerRutasAsignadas(operario: sesion.usuario);
            for (final ruta in rutas.where((r) => !r.cerrada)) {
              var pts = leerRecorridoAsignado(ruta.geometriaRutaGeoJson);
              if (pts.length < 2) {
                final conCoords = ruta.puntos.where((p) => p.tieneCoordenadas).toList();
                if (conCoords.length >= 2) {
                  pts = conCoords.map((p) => LatLng(p.latitud!, p.longitud!)).toList();
                } else if (conCoords.length == 1) {
                  final p = conCoords.first;
                  pts = [
                    LatLng(p.latitud! - 0.00015, p.longitud! - 0.00015),
                    LatLng(p.latitud!, p.longitud!),
                  ];
                }
              }
              if (pts.length >= 2) {
                final esCorte = ruta.tipo.toLowerCase().contains('corte');
                nuevasRutasLineas.add(Polyline(
                  points: pts,
                  color: esCorte ? const Color(0xFFDC2626) : const Color(0xFF2563EB),
                  strokeWidth: 4.5,
                  borderColor: Colors.white,
                  borderStrokeWidth: 2.0,
                ));
              }
              for (final p in ruta.puntos.where((pt) => pt.tieneCoordenadas)) {
                nuevosRutasMarcadores.add(Marker(
                  point: LatLng(p.latitud!, p.longitud!),
                  width: 115,
                  height: 48,
                  child: GestureDetector(
                    onTap: () {
                      onFeatureSelected?.call({
                        'id': p.idCodigoFijo ?? p.idLote,
                        'layer': p.idCodigoFijo != null ? 'codigosfijos' : 'lotes',
                        'geometry': {
                          'type': 'Point',
                          'coordinates': [p.longitud, p.latitud],
                        },
                        'properties': {
                          'idCodigo': p.idCodigoFijo,
                          'idLote': p.idLote,
                          'CodF_SIG': p.codigoSuministro,
                          'CodigoSuministro': p.codigoSuministro,
                          'Titular': p.nombreTitularVisible,
                          'Nombre': p.nombreTitularVisible,
                          'Lote': p.lote,
                          'Latitud': p.latitud,
                          'Longitud': p.longitud,
                          'TieneAgua': true,
                        },
                      });
                    },
                    child: Column(
                      mainAxisSize: MainAxisSize.min,
                      children: [
                        Container(
                          padding: const EdgeInsets.symmetric(horizontal: 5, vertical: 1),
                          decoration: BoxDecoration(
                            color: Colors.white.withValues(alpha: 0.94),
                            borderRadius: BorderRadius.circular(4),
                            border: Border.all(color: Colors.black26, width: 0.5),
                          ),
                          child: Text(
                            '${p.orden}. ${p.nombreTitularVisible}',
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
                          radius: 12,
                          backgroundColor: p.atendido ? Colors.green : const Color(0xFFDC2626),
                          child: Text(
                            '${p.orden}',
                            style: const TextStyle(color: Colors.white, fontSize: 11, fontWeight: FontWeight.bold),
                          ),
                        ),
                      ],
                    ),
                  ),
                ));
              }
            }
          } catch (_) {}
        }
      }

      actualizar(() {
        isCargando = false;
        poligonosManzanas = nuevosPoligonosMza;
        poligonosLotes = nuevosPoligonosLotes;
        lineasVias = nuevasLineasVias;
        marcadoresAgua = nuevosMarcadoresAgua;
        lineasRutasAsignadas = nuevasRutasLineas;
        marcadoresRutasAsignadas = nuevosRutasMarcadores;
        _rawManzanas = nuevosRawMza;
        _rawLotes = nuevosRawLotes;
        _rawAgua = nuevosRawAgua;
      });
    } catch (e) {
      actualizar(() {
        isCargando = false;
        errorMensaje = 'Error al conectar con la cartografía: ${e.toString().replaceAll("Exception: ", "")}';
      });
    }
  }

  List<Polygon> _parsearPoligonos(
    List features, {
    required Color fillColor,
    required Color borderColor,
    required double borderWidth,
  }) {
    final List<Polygon> lista = [];

    for (var f in features) {
      if (f == null || f['geometry'] == null) continue;
      final geom = f['geometry'];
      final type = geom['type']?.toString();
      final coords = geom['coordinates'];

      if (type == 'Polygon' && coords is List && coords.isNotEmpty) {
        final ring = coords[0] as List;
        final points = ring.map((pt) => LatLng((pt[1] as num).toDouble(), (pt[0] as num).toDouble())).toList();
        if (points.isNotEmpty) {
          lista.add(Polygon(
            points: points,
            color: fillColor,
            borderColor: borderColor,
            borderStrokeWidth: borderWidth,
          ));
        }
      } else if (type == 'MultiPolygon' && coords is List) {
        for (var poly in coords) {
          if (poly is List && poly.isNotEmpty) {
            final ring = poly[0] as List;
            final points = ring.map((pt) => LatLng((pt[1] as num).toDouble(), (pt[0] as num).toDouble())).toList();
            if (points.isNotEmpty) {
              lista.add(Polygon(
                points: points,
                color: fillColor,
                borderColor: borderColor,
                borderStrokeWidth: borderWidth,
              ));
            }
          }
        }
      }
    }

    return lista;
  }

  List<Polyline> _parsearVias(List features) {
    final List<Polyline> lista = [];
    for (var f in features) {
      if (f == null || f['geometry'] == null) continue;
      final geom = f['geometry'];
      final type = geom['type']?.toString();
      final coords = geom['coordinates'];

      if (type == 'LineString' && coords is List && coords.length >= 2) {
        final pts = coords
            .map((pt) => LatLng((pt[1] as num).toDouble(), (pt[0] as num).toDouble()))
            .toList();
        lista.add(Polyline(
          points: pts,
          color: const Color(0xFF7C3AED).withValues(alpha: 0.55),
          strokeWidth: 2.0,
        ));
      } else if (type == 'MultiLineString' && coords is List) {
        for (var line in coords) {
          if (line is List && line.length >= 2) {
            final pts = line
                .map((pt) => LatLng((pt[1] as num).toDouble(), (pt[0] as num).toDouble()))
                .toList();
            lista.add(Polyline(
              points: pts,
              color: const Color(0xFF7C3AED).withValues(alpha: 0.55),
              strokeWidth: 2.0,
            ));
          }
        }
      }
    }
    return lista;
  }

  void manejarToqueMapa(LatLng tapPoint) {
    // 1. Verificar si tocó cerca de algún suministro de agua potable (< 18 metros)
    if (mostrarAgua && _rawAgua.isNotEmpty) {
      Map<String, dynamic>? mejorAgua;
      double minD = 0.00018; // ~18m
      for (final f in _rawAgua) {
        final geom = f['geometry'];
        if (geom is Map && geom['type'] == 'Point' && geom['coordinates'] is List) {
          final c = geom['coordinates'] as List;
          final lng = (c[0] as num).toDouble();
          final lat = (c[1] as num).toDouble();
          final d = (lat - tapPoint.latitude).abs() + (lng - tapPoint.longitude).abs();
          if (d < minD) {
            minD = d;
            mejorAgua = f;
          }
        }
      }
      if (mejorAgua != null) {
        final copy = Map<String, dynamic>.from(mejorAgua);
        copy['layer'] = 'codigosfijos';
        onFeatureSelected?.call(copy);
        return;
      }
    }

    // 2. Verificar si tocó dentro de un Lote
    if (mostrarLotes && _rawLotes.isNotEmpty) {
      for (final f in _rawLotes) {
        if (_contienePunto(f['geometry'], tapPoint)) {
          final copy = Map<String, dynamic>.from(f);
          copy['layer'] = 'lotes';
          onFeatureSelected?.call(copy);
          return;
        }
      }
    }

    // 3. Verificar si tocó dentro de una Manzana
    if (mostrarManzanas && _rawManzanas.isNotEmpty) {
      for (final f in _rawManzanas) {
        if (_contienePunto(f['geometry'], tapPoint)) {
          final copy = Map<String, dynamic>.from(f);
          copy['layer'] = 'manzanas';
          onFeatureSelected?.call(copy);
          return;
        }
      }
    }
  }

  bool _contienePunto(dynamic geom, LatLng pt) {
    if (geom is! Map) return false;
    final type = geom['type']?.toString();
    final coords = geom['coordinates'];
    if (type == 'Polygon' && coords is List && coords.isNotEmpty) {
      return _puntoEnAnillo(coords[0] as List, pt);
    } else if (type == 'MultiPolygon' && coords is List) {
      for (final poly in coords) {
        if (poly is List && poly.isNotEmpty && _puntoEnAnillo(poly[0] as List, pt)) {
          return true;
        }
      }
    }
    return false;
  }

  bool _puntoEnAnillo(List ring, LatLng pt) {
    bool inside = false;
    final x = pt.longitude;
    final y = pt.latitude;
    for (int i = 0, j = ring.length - 1; i < ring.length; j = i++) {
      final xi = (ring[i][0] as num).toDouble();
      final yi = (ring[i][1] as num).toDouble();
      final xj = (ring[j][0] as num).toDouble();
      final yj = (ring[j][1] as num).toDouble();
      final intersect = ((yi > y) != (yj > y)) &&
          (x < (xj - xi) * (y - yi) / ((yj - yi) == 0 ? 1e-12 : (yj - yi)) + xi);
      if (intersect) inside = !inside;
    }
    return inside;
  }

  List<Marker> _parsearMarcadoresAgua(List features) {
    final List<Marker> markers = [];

    for (var f in features) {
      if (f == null) continue;
      final geom = f['geometry'];
      final props = f['properties'] as Map<String, dynamic>? ?? {};

      double? lat, lng;
      if (geom != null && geom['type'] == 'Point' && geom['coordinates'] is List) {
        final c = geom['coordinates'] as List;
        lng = (c[0] as num).toDouble();
        lat = (c[1] as num).toDouble();
      } else {
        final rawLat = props['latitud'] ?? props['Latitud'];
        final rawLng = props['longitud'] ?? props['Longitud'];
        if (rawLat is num && rawLng is num) {
          lat = rawLat.toDouble();
          lng = rawLng.toDouble();
        }
      }

      if (lat != null && lng != null) {
        final tieneAguaVal = props['tieneAgua'] ?? props['TieneAgua'];
        final estadoVal = props['estado'] ?? props['Estado'];
        final tieneAgua = tieneAguaVal == true || estadoVal == 1 || estadoVal == 2;

        markers.add(Marker(
          point: LatLng(lat, lng),
          width: 30,
          height: 30,
          child: GestureDetector(
            onTap: () {
              final featureMap = Map<String, dynamic>.from(f as Map);
              featureMap.putIfAbsent('layer', () => 'codigosfijos');
              onFeatureSelected?.call(featureMap);
            },
            child: Container(
              decoration: BoxDecoration(
                color: tieneAgua ? const Color(0xFF1A73E8) : const Color(0xFFD93025),
                shape: BoxShape.circle,
                border: Border.all(color: Colors.white, width: 2),
                boxShadow: [
                  BoxShadow(
                    color: Colors.black.withValues(alpha: 0.3),
                    blurRadius: 4,
                    offset: const Offset(0, 2),
                  )
                ],
              ),
              child: Icon(
                tieneAgua ? Icons.water_drop : Icons.water_drop_outlined,
                color: Colors.white,
                size: 15,
              ),
            ),
          ),
        ));
      }
    }

    return markers;
  }
}
